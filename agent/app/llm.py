"""
A thin client for any OpenAI-compatible chat API (Groq, OpenRouter, Gemini's OpenAI endpoint, a local model).

Written with httpx instead of a vendor SDK: it is about 60 lines, and switching provider is a change to
LLM_BASE_URL and LLM_MODEL only.

Free tiers limit requests per model, so the client falls back to the next model in LLM_FALLBACK_MODELS when a
model answers 429 (rate limited). This is done here, not by the provider, so it works with every provider.
"""

import asyncio
import logging
from typing import Any, Protocol

import httpx

from .config import Settings

log = logging.getLogger(__name__)

RETRY_STATUSES = {500, 502, 503, 504}
RATE_LIMITED = 429
ATTEMPTS_PER_MODEL = 3


class LlmError(Exception):
    """The model could not be reached or returned an error."""


class LlmClient(Protocol):
    async def complete(self, messages: list[dict[str, Any]], tools: list[dict[str, Any]]) -> dict[str, Any]:
        """Returns the assistant message: {"content": str | None, "tool_calls": [...] | None}."""
        ...


class OpenAICompatibleClient:
    def __init__(self, settings: Settings, http: httpx.AsyncClient, retry_delay_seconds: float = 1.5):
        self._settings = settings
        self._http = http
        self._retry_delay = retry_delay_seconds

    async def complete(self, messages: list[dict[str, Any]], tools: list[dict[str, Any]]) -> dict[str, Any]:
        s = self._settings
        if not s.llm_api_key:
            raise LlmError("LLM_API_KEY is not set")

        models = [s.llm_model, *s.llm_fallback_models]
        for i, model in enumerate(models):
            try:
                return await self._complete_with(model, messages, tools, last_model=i == len(models) - 1)
            except _RateLimited:
                log.warning("Model %s is rate limited, trying %s", model, models[i + 1])
        raise LlmError("LLM did not answer")  # unreachable: the last model raises LlmError itself

    async def _complete_with(
        self, model: str, messages: list[dict[str, Any]], tools: list[dict[str, Any]], last_model: bool
    ) -> dict[str, Any]:
        s = self._settings
        body: dict[str, Any] = {"model": model, "messages": messages, "temperature": 0.2}
        if tools:
            body["tools"] = tools
            body["tool_choice"] = "auto"
        headers = {"Authorization": f"Bearer {s.llm_api_key}", "X-Title": "Sport Store Assistant POC"}

        for attempt in range(ATTEMPTS_PER_MODEL):
            retry = attempt < ATTEMPTS_PER_MODEL - 1
            try:
                response = await self._http.post(
                    f"{s.llm_base_url}/chat/completions", json=body, headers=headers, timeout=s.llm_timeout_seconds
                )
            except httpx.HTTPError as e:
                if retry:
                    await self._wait(attempt)
                    continue
                raise LlmError(f"Could not reach the LLM: {type(e).__name__}") from e

            if response.status_code == RATE_LIMITED:
                # Another model has its own quota: move on at once instead of waiting.
                if not last_model:
                    raise _RateLimited()
                if retry:
                    log.warning("LLM returned 429, retrying")
                    await self._wait(attempt)
                    continue
            elif response.status_code in RETRY_STATUSES and retry:
                log.warning("LLM returned %s, retrying", response.status_code)
                await self._wait(attempt)
                continue
            if response.status_code >= 400:
                raise LlmError(f"LLM returned {response.status_code}: {response.text[:300]}")

            data = response.json()
            # Some gateways answer 200 with an error object when the upstream provider failed.
            if "error" in data or not data.get("choices"):
                message = data.get("error", {}).get("message", "no choices returned")
                if retry:
                    log.warning("LLM error in body: %s, retrying", message)
                    await self._wait(attempt)
                    continue
                raise LlmError(f"LLM error: {message}")
            return data["choices"][0]["message"]

        raise LlmError("LLM did not answer")

    async def _wait(self, attempt: int) -> None:
        await asyncio.sleep(self._retry_delay * 2**attempt)


class _RateLimited(Exception):
    """Internal: this model is rate limited and there is another model to try."""
