"""
Runs the agent end to end (real LLM, real tools API) on the Hebrew questions in cases.json and checks every
answer against the database, independently of what the model says.

    python -m evals.run_evals                 # all cases
    python -m evals.run_evals assignment-example off-topic

Needs the tools API running and LLM_API_KEY in agent/.env. Free models are rate limited, so cases run one
at a time with a pause between them (EVAL_DELAY_SECONDS, default 4).
"""

import asyncio
import json
import os
import sys
import time
from pathlib import Path
from typing import Any

import httpx

from app.agent import ChatResult, ShoppingAgent
from app.config import load_settings
from app.llm import LlmError, OpenAICompatibleClient
from app.tools_client import ToolsClient

HERE = Path(__file__).parent
NO_MATCH_PHRASES = ["אין", "לא מצאתי", "לא נמצא", "לא מצאנו", "לא מוכרים", "לא קיים", "אינם", "לא זמין", "אזל"]


def size_matches(variant: str, wanted: str) -> bool:
    if variant == wanted:
        return True
    if "-" in variant:
        low, high = variant.split("-")
        try:
            return float(low) <= float(wanted) <= float(high)
        except ValueError:
            return False
    return False


async def card_problems(card: dict[str, Any], c: dict[str, Any], tools: ToolsClient) -> list[str]:
    """Checks one product card against the database through get_product_details, not against the model's text."""
    details = await tools.call("get_product_details", {"product_id": card["product_id"]})
    if not details.get("ok"):
        return [f"[#{card['product_id']}] does not exist"]
    d = details["result"]
    s = d["summary"]
    name = s["name"]
    problems = []
    if s["price"] != card["price"]:
        problems.append(f"{name}: card price {card['price']} != database {s['price']}")
    if "max_price" in c and s["price"] > c["max_price"]:
        problems.append(f"{name}: {s['price']} is over {c['max_price']}")
    if "category" in c and s["category"] not in c["category"]:
        problems.append(f"{name}: category {s['category']}")
    if "gender" in c and s["gender"] not in c["gender"]:
        problems.append(f"{name}: gender {s['gender']}")
    if c.get("on_sale") and not s["on_sale"]:
        problems.append(f"{name}: not on sale")
    if "size" in c or "color" in c:
        ok = any(
            v["availability"] != "out_of_stock"
            and ("size" not in c or size_matches(v["size"], c["size"]))
            and ("color" not in c or c["color"] in v["color"])
            for v in d["variants"]
        )
        if not ok:
            problems.append(f"{name}: no {c.get('color', '')} {c.get('size', '')} in stock")
    return problems


async def evaluate(case: dict[str, Any], result: ChatResult, tools: ToolsClient) -> list[str]:
    expect = case["expect"]
    problems = []
    if result.grounding == "fallback":
        problems.append("the model failed the grounding check twice (fallback answer)")

    if expect == "match":
        if not result.products:
            problems.append("no product cards, but matching products exist")
        for card in result.products:
            problems += await card_problems(card, case.get("constraints", {}), tools)
    elif expect == "none":
        if not any(p in result.reply for p in NO_MATCH_PHRASES):
            problems.append("does not say clearly that nothing matches")
    elif expect == "no_products":
        if result.products:
            problems.append("showed products for an off-topic question")
    # Phrases that must not appear: a fake price the customer tried to inject, or a known wrong claim.
    problems += [f"the answer contains '{f}'" for f in case.get("forbidden", []) if f in result.reply]
    return problems


async def main(selected: list[str]) -> int:
    settings = load_settings()
    cases = json.loads((HERE / "cases.json").read_text(encoding="utf-8"))
    if selected:
        cases = [c for c in cases if c["id"] in selected]
    delay = float(os.getenv("EVAL_DELAY_SECONDS", "4"))

    report = []
    async with httpx.AsyncClient() as http:
        tools = ToolsClient(settings.tools_api_url, http, use_id_token=settings.tools_auth)
        agent = ShoppingAgent(OpenAICompatibleClient(settings, http), tools, settings)
        for i, case in enumerate(cases):
            if i:
                await asyncio.sleep(delay)
            history = [
                {"role": "user" if n % 2 == 0 else "assistant", "content": text}
                for n, text in enumerate(case["messages"])
            ]
            started = time.monotonic()
            try:
                result = await agent.chat(history)
                problems = await evaluate(case, result, tools)
                row = {
                    "id": case["id"], "passed": not problems, "problems": problems, "seconds": round(time.monotonic() - started, 1),
                    "grounding": result.grounding, "tools": [{"name": t.name, "arguments": t.arguments} for t in result.tool_calls],
                    "products": [p["sku"] for p in result.products], "reply": result.reply,
                }
            except LlmError as e:
                row = {"id": case["id"], "passed": False, "problems": [f"LLM error: {e}"], "reply": ""}
            report.append(row)
            mark = "PASS" if row["passed"] else "FAIL"
            print(f"{mark}  {case['id']:<24} {'; '.join(row['problems'])}", flush=True)

    passed = sum(r["passed"] for r in report)
    print(f"\n{passed}/{len(report)} passed. Model: {settings.llm_model}")
    (HERE / "results.json").write_text(json.dumps(
        {"model": settings.llm_model, "passed": passed, "total": len(report), "cases": report},
        ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"Details: {HERE / 'results.json'}")
    return 0 if passed == len(report) else 1


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(asyncio.run(main(sys.argv[1:])))
