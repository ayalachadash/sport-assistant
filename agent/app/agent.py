"""
The agent loop: the model asks for tools, the .NET API runs them, and the loop repeats until the model answers.
The answer then passes the grounding check (see grounding.py): one chance to fix it, otherwise a safe
answer written by code.
"""

import json
import logging
import time
from dataclasses import dataclass, field
from typing import Any, Literal

from . import grounding
from .config import Settings
from .llm import LlmClient
from .prompts import REPAIR_PROMPT, system_prompt
from .tools_client import ToolsClient

log = logging.getLogger(__name__)

GroundingStatus = Literal["ok", "repaired", "fallback"]


@dataclass
class ToolCallTrace:
    name: str
    arguments: dict[str, Any]
    ok: bool
    error: str | None = None


@dataclass
class ChatResult:
    reply: str
    products: list[dict[str, Any]]
    tool_calls: list[ToolCallTrace] = field(default_factory=list)
    grounding: GroundingStatus = "ok"


class ShoppingAgent:
    def __init__(self, llm: LlmClient, tools: ToolsClient, settings: Settings):
        self._llm = llm
        self._tools = tools
        self._settings = settings

    async def chat(self, history: list[dict[str, str]]) -> ChatResult:
        started = time.monotonic()
        tool_definitions = await self._tools.definitions()
        messages: list[dict[str, Any]] = [
            {"role": "system", "content": system_prompt(await self._tools.categories())},
            *history,
        ]

        evidence = grounding.Evidence()
        for message in history:
            if message["role"] == "user":
                evidence.add_customer_text(message["content"])

        trace: list[ToolCallTrace] = []
        repair_attempted = False
        result: ChatResult | None = None

        for _ in range(self._settings.max_tool_rounds + 1):
            message = await self._llm.complete(messages, tool_definitions)
            tool_calls = message.get("tool_calls") or []

            if tool_calls:
                messages.append({"role": "assistant", "content": message.get("content"), "tool_calls": tool_calls})
                for call in tool_calls:
                    messages.append(await self._run_tool(call, evidence, trace))
                continue

            reply = (message.get("content") or "").strip()
            problems = grounding.check(reply, evidence)
            if not problems:
                status: GroundingStatus = "repaired" if repair_attempted else "ok"
                result = ChatResult(reply, grounding.referenced_products(reply, evidence), trace, status)
                break
            log.warning("Answer failed the grounding check: %s", problems)
            if repair_attempted:
                break
            repair_attempted = True
            messages.append({"role": "assistant", "content": reply})
            messages.append({"role": "user", "content": REPAIR_PROMPT.format(problems="\n".join(f"- {p}" for p in problems))})

        if result is None:
            reply, products = grounding.fallback_reply(evidence)
            result = ChatResult(reply, products, trace, "fallback")

        log.info(
            "chat done in %.1fs: tools=%s grounding=%s products=%s",
            time.monotonic() - started, [t.name for t in trace], result.grounding,
            [p["product_id"] for p in result.products],
        )
        return result

    async def _run_tool(self, call: dict[str, Any], evidence: grounding.Evidence, trace: list[ToolCallTrace]) -> dict[str, Any]:
        function = call.get("function") or {}
        name = function.get("name", "")
        raw = function.get("arguments") or "{}"
        try:
            arguments = json.loads(raw) if isinstance(raw, str) else raw
            if not isinstance(arguments, dict):
                raise ValueError("arguments must be a JSON object")
        except ValueError:
            arguments = {}
            response: dict[str, Any] = {"ok": False, "error": "The arguments were not a valid JSON object."}
        else:
            response = await self._tools.call(name, arguments)

        evidence.add_tool_result(name, arguments, response)
        trace.append(ToolCallTrace(name, arguments, bool(response.get("ok")), response.get("error")))
        return {
            "role": "tool",
            "tool_call_id": call.get("id", ""),
            "content": json.dumps(response, ensure_ascii=False, separators=(",", ":")),
        }
