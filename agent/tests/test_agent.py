import asyncio

from app.agent import ShoppingAgent
from tests.fakes import SETTINGS, FakeTools, ScriptedLlm, answer, tool_call

QUESTION = [{"role": "user", "content": 'אני מחפשת נעלי ספורט לבנות במידה 38 עד 300 ש"ח'}]


def run(llm, tools=None, history=QUESTION):
    return asyncio.run(ShoppingAgent(llm, tools or FakeTools(), SETTINGS).chat(history))


def test_calls_a_tool_then_answers_with_cards_from_tool_data():
    tools = FakeTools()
    llm = ScriptedLlm(
        tool_call("search_products", {"query": "נעלי ספורט", "color": "לבן", "size": "38", "max_price": 300}),
        answer("מצאתי: Velox Breeze לנשים [#1] ב-279.90 ₪."),
    )
    result = run(llm, tools)

    assert result.grounding == "ok"
    assert result.products[0]["sku"] == "RUN-W-101"
    assert tools.calls == [("search_products", {"query": "נעלי ספורט", "color": "לבן", "size": "38", "max_price": 300})]
    assert [t.name for t in result.tool_calls] == ["search_products"]
    # The tool result went back to the model, linked to its call id.
    tool_message = llm.requests[1][-1]
    assert tool_message["role"] == "tool" and tool_message["tool_call_id"] == "call_1"
    assert "Velox Breeze" in tool_message["content"]


def test_the_system_prompt_lists_the_categories():
    llm = ScriptedLlm(answer("שלום! במה אפשר לעזור?"))
    run(llm)
    system = llm.requests[0][0]
    assert system["role"] == "system" and "running-shoes: נעלי ריצה" in system["content"]


def test_an_invented_price_gets_one_repair_round():
    llm = ScriptedLlm(
        tool_call("search_products", {"max_price": 300}),
        answer("Velox Breeze [#1] עולה 199 ₪!"),
        answer("Velox Breeze [#1] עולה 279.90 ₪."),
    )
    result = run(llm)

    assert result.grounding == "repaired"
    assert result.reply == "Velox Breeze [#1] עולה 279.90 ₪."
    repair = llm.requests[2][-1]
    assert repair["role"] == "user" and "199" in repair["content"]


def test_a_second_failure_returns_a_safe_answer_written_by_code():
    llm = ScriptedLlm(
        tool_call("search_products", {"max_price": 300}),
        answer("Velox Breeze [#1] עולה 199 ₪!"),
        answer("סליחה, 189 ₪."),
    )
    result = run(llm)

    assert result.grounding == "fallback"
    assert "279.90 ₪" in result.reply and "199" not in result.reply
    assert [p["product_id"] for p in result.products] == [1, 2]


def test_a_price_without_any_tool_call_is_rejected():
    llm = ScriptedLlm(
        answer("יש לנו נעליים ב-150 ₪"),
        tool_call("search_products", {}),
        answer("Strida Flow [#2] במבצע: 299.90 ₪ במקום 349.90 ₪."),
    )
    result = run(llm)
    assert result.grounding == "repaired" and result.products[0]["product_id"] == 2


def test_invalid_tool_arguments_are_reported_back_to_the_model():
    tools = FakeTools()
    llm = ScriptedLlm(
        tool_call("search_products", "{not json"),
        tool_call("search_products", {"size": "38"}, call_id="call_2"),
        answer("Velox Breeze [#1]: 279.90 ₪"),
    )
    result = run(llm, tools)

    assert "not a valid JSON" in llm.requests[1][-1]["content"]
    assert len(tools.calls) == 1  # the broken call never reached the tools API
    assert [t.ok for t in result.tool_calls] == [False, True]


def test_stops_after_the_maximum_number_of_tool_rounds():
    llm = ScriptedLlm(*[tool_call("search_products", {}, call_id=f"c{i}") for i in range(SETTINGS.max_tool_rounds + 1)])
    result = run(llm)
    assert result.grounding == "fallback"
    assert len(result.tool_calls) == SETTINGS.max_tool_rounds + 1


def test_no_matches_and_no_markers_is_a_valid_answer():
    llm = ScriptedLlm(tool_call("search_products", {"category": "running-shoes", "max_price": 50}), answer("אין לנו נעלי ריצה עד 50 ₪."))
    result = run(llm, FakeTools(products=[]))
    assert result.grounding == "ok" and result.products == []
