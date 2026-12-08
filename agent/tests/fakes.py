"""Test doubles: a scripted LLM and an in-memory tools service with two products."""

import json
from typing import Any

from app.config import Settings

SETTINGS = Settings(
    llm_api_key="test", llm_base_url="http://llm.test", llm_model="test-model", llm_fallback_models=(),
    llm_timeout_seconds=5, tools_api_url="http://tools.test", tools_auth=False, max_tool_rounds=3, max_history_messages=12,
)

BREEZE = {"product_id": 1, "sku": "RUN-W-101", "name": "Velox Breeze לנשים", "price": 279.9, "on_sale": False}
FLOW = {"product_id": 2, "sku": "RUN-W-102", "name": "Strida Flow לנשים", "price": 299.9, "original_price": 349.9, "on_sale": True}


def tool_call(name: str, arguments: dict[str, Any] | str, call_id: str = "call_1") -> dict[str, Any]:
    args = arguments if isinstance(arguments, str) else json.dumps(arguments, ensure_ascii=False)
    return {"content": None, "tool_calls": [{"id": call_id, "type": "function", "function": {"name": name, "arguments": args}}]}


def answer(text: str) -> dict[str, Any]:
    return {"content": text, "tool_calls": None}


class ScriptedLlm:
    """Returns the scripted messages in order and records what it was sent."""

    def __init__(self, *responses: dict[str, Any]):
        self.responses = list(responses)
        self.requests: list[list[dict[str, Any]]] = []

    async def complete(self, messages, tools):
        self.requests.append([dict(m) for m in messages])
        return self.responses.pop(0)


class FakeTools:
    def __init__(self, products: list[dict[str, Any]] | None = None):
        self.products = products if products is not None else [BREEZE, FLOW]
        self.calls: list[tuple[str, dict[str, Any]]] = []

    async def definitions(self):
        return [{"type": "function", "function": {"name": "search_products", "description": "", "parameters": {"type": "object"}}}]

    async def categories(self):
        return [{"slug": "running-shoes", "name": "נעלי ריצה"}]

    async def call(self, name, arguments):
        self.calls.append((name, arguments))
        if name != "search_products":
            return {"ok": False, "error": f"There is no tool named '{name}'."}
        return {"ok": True, "result": {"total_matches": len(self.products), "products": self.products}}
