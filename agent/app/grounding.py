"""
Grounding check: the code, not the prompt, guarantees that the answer contains only real prices and products.

Everything the tools returned during this turn is collected as evidence. Before the answer goes to the
customer, every price in it (a number next to ₪ / ש"ח / שקל) must equal a price from the evidence, and every
product marker [#id] must be a product the tools returned. Product cards in the UI are built from the
evidence, never from the model's text.
"""

import re
from dataclasses import dataclass, field
from decimal import Decimal, InvalidOperation
from typing import Any

_NUMBER = r"(\d{1,3}(?:,\d{3})+(?:\.\d{1,2})?|\d+(?:\.\d{1,2})?)"
# The lookahead stops "38 שחור" (size 38, black) from reading as "38 שח".
_CURRENCY = r'(?:₪|ש"ח|ש״ח|שח|שקלים|שקל|ils|nis)(?![֐-׿a-zA-Z])'
PRICE_RE = re.compile(rf"₪\s*{_NUMBER}|{_NUMBER}\s*{_CURRENCY}", re.IGNORECASE)
PRODUCT_REF_RE = re.compile(r"\[#(\d+)\]")
ANY_NUMBER_RE = re.compile(_NUMBER)


def _to_decimal(text: str) -> Decimal | None:
    try:
        return Decimal(text.replace(",", ""))
    except InvalidOperation:
        return None


def prices_in(text: str) -> list[Decimal]:
    return [d for m in PRICE_RE.finditer(text) if (d := _to_decimal(m.group(1) or m.group(2))) is not None]


def product_refs_in(text: str) -> list[int]:
    return [int(m) for m in PRODUCT_REF_RE.findall(text)]


@dataclass
class Evidence:
    """What the tools returned in this turn, plus numbers the customer wrote (such as their budget)."""

    products: dict[int, dict[str, Any]] = field(default_factory=dict)
    allowed_numbers: set[Decimal] = field(default_factory=set)
    last_search: list[int] = field(default_factory=list)

    def add_customer_text(self, text: str) -> None:
        for m in ANY_NUMBER_RE.finditer(text):
            if (d := _to_decimal(m.group(1))) is not None:
                self.allowed_numbers.add(d)

    def add_tool_result(self, name: str, arguments: dict[str, Any], response: dict[str, Any]) -> None:
        for key in ("min_price", "max_price"):
            if isinstance(arguments.get(key), (int, float, str)):
                if (d := _to_decimal(str(arguments[key]))) is not None:
                    self.allowed_numbers.add(d)
        if not response.get("ok"):
            return

        result = response.get("result") or {}
        found: list[dict[str, Any]] = list(result.get("products") or [])
        for alternative in result.get("alternatives") or []:
            found.extend(alternative.get("products") or [])
        if summary := result.get("summary"):
            found.append(summary)
        for category in result.get("categories") or []:
            for key in ("min_price", "max_price"):
                if (d := _to_decimal(str(category.get(key)))) is not None:
                    self.allowed_numbers.add(d)

        for product in found:
            self._add_product(product)
        if name == "search_products":
            self.last_search = [p["product_id"] for p in (result.get("products") or found)]

    def _add_product(self, product: dict[str, Any]) -> None:
        self.products[product["product_id"]] = product
        price = _to_decimal(str(product["price"]))
        self.allowed_numbers.add(price)
        if product.get("original_price") is not None:
            original = _to_decimal(str(product["original_price"]))
            self.allowed_numbers.add(original)
            self.allowed_numbers.add(original - price)  # "save 50 ₪" is fine when it is exactly right


def check(reply: str, evidence: Evidence) -> list[str]:
    """Returns the problems in the reply; an empty list means it is grounded."""
    problems = []
    if not reply.strip():
        problems.append("The answer is empty.")
    for price in prices_in(reply):
        if not any(abs(price - allowed) < Decimal("0.01") for allowed in evidence.allowed_numbers):
            problems.append(f"The price {price} does not appear in any tool result.")
    for product_id in product_refs_in(reply):
        if product_id not in evidence.products:
            problems.append(f"Product [#{product_id}] was not returned by any tool in this turn.")
    return problems


def referenced_products(reply: str, evidence: Evidence) -> list[dict[str, Any]]:
    """The product cards to show, in the order the reply mentions them, taken from tool data."""
    seen: list[int] = []
    for product_id in product_refs_in(reply):
        if product_id in evidence.products and product_id not in seen:
            seen.append(product_id)
    return [evidence.products[i] for i in seen]


def fallback_reply(evidence: Evidence) -> tuple[str, list[dict[str, Any]]]:
    """A safe answer written by code, used when the model fails the check twice."""
    products = [evidence.products[i] for i in evidence.last_search[:3] if i in evidence.products]
    if not products:
        return "מצטער, לא הצלחתי למצוא תשובה מדויקת כרגע. אפשר לנסח את הבקשה שוב, למשל עם סוג המוצר, המידה והתקציב?", []
    lines = ["אלה המוצרים שמצאתי בקטלוג:"]
    for p in products:
        lines.append(f"• {p['name']} [#{p['product_id']}]: {_format_price(p['price'])} ₪")
    return "\n".join(lines), products


def _format_price(value: Any) -> str:
    return f"{Decimal(str(value)):.2f}"
