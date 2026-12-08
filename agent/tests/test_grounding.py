from decimal import Decimal

import pytest

from app import grounding
from tests.fakes import BREEZE, FLOW


def evidence_with(*products):
    e = grounding.Evidence()
    e.add_tool_result("search_products", {"max_price": 300}, {"ok": True, "result": {"products": list(products)}})
    return e


@pytest.mark.parametrize(
    "text, expected",
    [
        ("עולה 279.90 ₪", ["279.90"]),
        ("רק ₪279.9", ["279.9"]),
        ('במחיר 299.90 ש"ח', ["299.90"]),
        ("ב-1,299 שקלים", ["1299"]),
        ("מידה 38 שחורות", []),  # "38 שח..." is a size and a color, not a price
        ("מידה 38, צבע לבן", []),
    ],
)
def test_finds_prices_in_hebrew_text(text, expected):
    assert grounding.prices_in(text) == [Decimal(x) for x in expected]


def test_real_prices_and_product_markers_pass():
    reply = "Velox Breeze לנשים [#1] עולה 279.90 ₪, ו-Strida Flow [#2] במבצע ב-299.90 ₪ במקום 349.90 ₪ (חיסכון של 50 ₪)."
    assert grounding.check(reply, evidence_with(BREEZE, FLOW)) == []


def test_the_customers_budget_may_be_repeated():
    e = evidence_with(BREEZE)
    e.add_customer_text('נעלי ספורט במידה 38 עד 300 ש"ח')
    assert grounding.check("מצאתי נעליים עד 300 ₪: Velox Breeze [#1] ב-279.90 ₪", e) == []


def test_an_invented_price_is_caught():
    problems = grounding.check("Velox Breeze [#1] עולה 249.90 ₪", evidence_with(BREEZE))
    assert problems == ["The price 249.90 does not appear in any tool result."]


def test_a_rounded_price_is_caught():
    assert grounding.check("Velox Breeze [#1] בכ-280 ₪", evidence_with(BREEZE))


def test_an_unknown_product_marker_is_caught():
    problems = grounding.check("נסי את [#77]", evidence_with(BREEZE))
    assert problems == ["Product [#77] was not returned by any tool in this turn."]


def test_an_empty_answer_is_a_problem():
    assert grounding.check("  ", evidence_with(BREEZE)) == ["The answer is empty."]


def test_cards_follow_the_order_of_the_reply_and_skip_duplicates_and_unknown_ids():
    e = evidence_with(BREEZE, FLOW)
    cards = grounding.referenced_products("קודם [#2], אחר כך [#1], שוב [#2] ו-[#9]", e)
    assert [c["product_id"] for c in cards] == [2, 1]


def test_alternatives_and_product_details_count_as_evidence():
    e = grounding.Evidence()
    e.add_tool_result("search_products", {}, {"ok": True, "result": {"products": [], "alternatives": [{"products": [FLOW]}]}})
    e.add_tool_result("get_product_details", {"product_id": 1}, {"ok": True, "result": {"summary": BREEZE}})
    assert set(e.products) == {1, 2}


def test_failed_tool_calls_add_no_products():
    e = grounding.Evidence()
    e.add_tool_result("search_products", {}, {"ok": False, "error": "boom"})
    assert e.products == {}


def test_fallback_lists_the_last_search_with_real_prices():
    reply, products = grounding.fallback_reply(evidence_with(BREEZE, FLOW))
    assert "279.90 ₪" in reply and "299.90 ₪" in reply
    assert [p["product_id"] for p in products] == [1, 2]
    assert grounding.check(reply, evidence_with(BREEZE, FLOW)) == []


def test_fallback_without_products_apologizes():
    reply, products = grounding.fallback_reply(grounding.Evidence())
    assert products == [] and "מצטער" in reply
