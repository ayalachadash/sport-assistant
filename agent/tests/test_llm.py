"""The LLM client against a fake HTTP server: retries, fallback to another model on 429, and errors."""

import asyncio
import dataclasses
import json

import httpx
import pytest

from app.llm import LlmError, OpenAICompatibleClient

from .fakes import SETTINGS

OK = {"choices": [{"message": {"content": "שלום", "tool_calls": None}}]}


def client_for(statuses_by_model: dict[str, list[int]], fallbacks: tuple[str, ...] = ()):
    """A client whose fake server answers each model with the given statuses in order (200 = a normal answer)."""
    seen: list[str] = []

    def handler(request: httpx.Request) -> httpx.Response:
        model = json.loads(request.content)["model"]
        seen.append(model)
        status = statuses_by_model[model].pop(0)
        return httpx.Response(status, json=OK if status == 200 else {"error": {"message": "nope"}})

    settings = dataclasses.replace(SETTINGS, llm_model="main", llm_fallback_models=fallbacks)
    http = httpx.AsyncClient(transport=httpx.MockTransport(handler))
    return OpenAICompatibleClient(settings, http, retry_delay_seconds=0), seen


def test_returns_the_message():
    client, seen = client_for({"main": [200]})
    assert (asyncio.run(client.complete([], [])))["content"] == "שלום"
    assert seen == ["main"]


def test_rate_limited_model_falls_back_to_the_next_at_once():
    client, seen = client_for({"main": [429], "backup": [200]}, fallbacks=("backup",))
    assert (asyncio.run(client.complete([], [])))["content"] == "שלום"
    assert seen == ["main", "backup"]


def test_last_model_retries_429_then_gives_up():
    client, seen = client_for({"main": [429, 429, 429]})
    with pytest.raises(LlmError, match="429"):
        asyncio.run(client.complete([], []))
    assert seen == ["main"] * 3


def test_server_error_is_retried_on_the_same_model():
    client, seen = client_for({"main": [503, 200], "backup": []}, fallbacks=("backup",))
    assert (asyncio.run(client.complete([], [])))["content"] == "שלום"
    assert seen == ["main", "main"]


def test_bad_request_is_not_retried():
    client, seen = client_for({"main": [400], "backup": []}, fallbacks=("backup",))
    with pytest.raises(LlmError, match="400"):
        asyncio.run(client.complete([], []))
    assert seen == ["main"]
