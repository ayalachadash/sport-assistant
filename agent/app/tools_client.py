"""
Calls the .NET tools API. The agent does not hard-code any tool: it fetches the definitions from
GET /tools, so a tool added in .NET is available to the model without a change here.
"""

import logging
import time
from typing import Any

import httpx

log = logging.getLogger(__name__)

CACHE_SECONDS = 300


class ToolsUnavailable(Exception):
    """The tools API could not be reached when the agent needed its definitions."""


METADATA_IDENTITY_URL = "http://metadata.google.internal/computeMetadata/v1/instance/service-accounts/default/identity"
TOKEN_SECONDS = 45 * 60  # Google ID tokens last an hour


class ToolsClient:
    def __init__(self, base_url: str, http: httpx.AsyncClient, use_id_token: bool = False):
        self._base_url = base_url
        self._http = http
        self._use_id_token = use_id_token
        self._token: tuple[str, float] | None = None
        self._definitions: list[dict[str, Any]] | None = None
        self._categories: list[dict[str, Any]] | None = None
        self._loaded_at = 0.0

    async def _headers(self) -> dict[str, str]:
        """On Cloud Run the tools API is private: prove this service's identity with a Google ID token."""
        if not self._use_id_token:
            return {}
        if self._token is None or time.monotonic() - self._token[1] > TOKEN_SECONDS:
            response = await self._http.get(
                METADATA_IDENTITY_URL, params={"audience": self._base_url}, headers={"Metadata-Flavor": "Google"}, timeout=5
            )
            response.raise_for_status()
            self._token = (response.text, time.monotonic())
        return {"Authorization": f"Bearer {self._token[0]}"}

    async def definitions(self) -> list[dict[str, Any]]:
        """The tools in the format the chat completions API expects."""
        await self._refresh()
        return self._definitions or []

    async def categories(self) -> list[dict[str, Any]]:
        """Category slugs and names, so the system prompt can map Hebrew words to categories."""
        await self._refresh()
        return self._categories or []

    async def _refresh(self) -> None:
        if self._definitions is not None and time.monotonic() - self._loaded_at < CACHE_SECONDS:
            return
        try:
            response = await self._http.get(f"{self._base_url}/tools", headers=await self._headers(), timeout=10)
            response.raise_for_status()
            self._definitions = [
                {
                    "type": "function",
                    "function": {"name": t["name"], "description": t["description"], "parameters": t["parameters"]},
                }
                for t in response.json()
            ]
            categories = await self.call("list_categories", {})
            self._categories = categories.get("result", {}).get("categories", []) if categories.get("ok") else []
            self._loaded_at = time.monotonic()
        except (httpx.HTTPError, ValueError, KeyError) as e:
            if self._definitions is None:
                raise ToolsUnavailable(f"Tools API at {self._base_url} is not reachable") from e
            log.warning("Could not refresh tool definitions, keeping the cached ones: %s", e)

    async def call(self, name: str, arguments: dict[str, Any]) -> dict[str, Any]:
        """Runs a tool. Always returns {"ok": bool, "result" | "error"}, so the model sees every failure."""
        try:
            response = await self._http.post(
                f"{self._base_url}/tools/{name}", json=arguments, headers=await self._headers(), timeout=15
            )
            if response.status_code == 404:
                return {"ok": False, "error": f"There is no tool named '{name}'."}
            response.raise_for_status()
            return response.json()
        except (httpx.HTTPError, ValueError) as e:
            log.error("Tool %s failed: %s", name, e)
            return {"ok": False, "error": "The store's product service is not available right now."}
