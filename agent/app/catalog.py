"""
What the store sells, for the "what's in the store" panel: every category with its products, straight from the
tools API. No LLM is involved, so browsing the catalog costs no model quota and can never show an invented item.
"""

import asyncio
from typing import Any

from .tools_client import ToolsClient, ToolsUnavailable

# The search tool returns at most 10 products a call, and the largest category has 8.
PRODUCTS_PER_CATEGORY = 10


async def store_catalog(tools: ToolsClient) -> list[dict[str, Any]]:
    listed = await tools.call("list_categories", {})
    if not listed.get("ok"):
        raise ToolsUnavailable(listed.get("error", "list_categories failed"))
    categories = listed["result"]["categories"]

    searches = await asyncio.gather(*(
        tools.call("search_products", {"category": c["slug"], "sort_by": "price_asc", "limit": PRODUCTS_PER_CATEGORY})
        for c in categories
    ))
    return [
        {**c, "products": s["result"]["products"] if s.get("ok") else []}
        for c, s in zip(categories, searches)
    ]
