"""The LangGraph loop with a scripted model."""

import asyncio
import json
from typing import Any

import pytest
from langchain_core.messages import AIMessage

from fakes import FakeChatModel, FakeStockStore, fixed_clock, make_day, reply, tool_results
from stock.agent.graph import MAX_ROUNDS, StockAgent, TokenUsage
from stock.agent.tools import StockTools

ANSWER = "MSFT ranks first as of 2026-12-14.\nRanked by criteria, not investment advice."


def make_agent(*script: AIMessage, tools: StockTools | None = None) -> tuple[StockAgent, FakeChatModel]:
    store = FakeStockStore()
    store.days = [make_day("AAPL", 70), make_day("MSFT", 80)]
    model = FakeChatModel(script=list(script))
    return StockAgent(model, "gpt-test", tools or StockTools(store, fixed_clock), fixed_clock), model


async def test_a_direct_answer_takes_one_model_call() -> None:
    agent, model = make_agent(reply(f"  {ANSWER}\n"))
    result = await agent.ask("Top 2 stocks?")

    assert result.answer == ANSWER
    assert (result.prompt_version, result.model) == ("stock-v3", "gpt-test")
    system, question = model.calls[0]
    assert "Today is 2026-12-14." in system.text
    assert question.text == "Top 2 stocks?"
    assert model.tool_choices == [None]


async def test_a_tool_result_goes_back_to_the_model() -> None:
    agent, model = make_agent(reply("", ("get_stock", {"ticker": "MSFT"})), reply(ANSWER))
    result = await agent.ask("How does MSFT rank?")

    assert result.answer == ANSWER
    assert [message.type for message in model.calls[1]] == ["system", "human", "ai", "tool"]
    assert tool_results(model.calls[1])[0]["found"] is True


async def test_the_tools_of_one_round_run_together_and_keep_their_order() -> None:
    class SlowFirstTools(StockTools):
        """The first tool only finishes after the second one, so running them one by one would hang."""

        def __init__(self) -> None:
            super().__init__(FakeStockStore(), fixed_clock)
            self.second_is_done = asyncio.Event()

        async def run(self, name: str, arguments: dict[str, Any]) -> str:
            if name == "get_top_stocks":
                await self.second_is_done.wait()
            else:
                self.second_is_done.set()
            return json.dumps({"tool": name})

    agent, model = make_agent(
        reply("", ("get_top_stocks", {}), ("get_stock", {"ticker": "MSFT"})), reply(ANSWER), tools=SlowFirstTools()
    )
    await asyncio.wait_for(agent.ask("?"), timeout=5)

    first, second = model.calls[1][-2:]
    assert (first.tool_call_id, json.loads(first.text)["tool"]) == ("call-0-get_top_stocks", "get_top_stocks")
    assert (second.tool_call_id, json.loads(second.text)["tool"]) == ("call-1-get_stock", "get_stock")


async def test_the_model_can_correct_a_wrong_input() -> None:
    agent, model = make_agent(
        reply("", ("get_top_stocks", {"count": 50})), reply("", ("get_top_stocks", {"count": 2})), reply(ANSWER)
    )
    result = await agent.ask("Top 50?")

    wrong, corrected = tool_results(model.calls[2])
    assert wrong == {"error": "count: Input should be less than or equal to 25."}
    assert corrected["count"] == 2
    assert result.answer == ANSWER


async def test_arguments_that_are_not_json_get_an_error_with_their_id() -> None:
    broken = reply()
    broken.invalid_tool_calls = [
        {"type": "invalid_tool_call", "name": "get_stock", "args": "not json", "id": "call-x", "error": None}
    ]
    agent, model = make_agent(broken, reply(ANSWER))
    await agent.ask("?")

    assert model.calls[1][-1].tool_call_id == "call-x"
    assert tool_results(model.calls[1]) == [{"error": "The arguments aren't valid JSON."}]


async def test_the_last_round_may_not_use_tools() -> None:
    # A model that always asks for a tool, even when it isn't allowed to: the loop still ends.
    agent, model = make_agent(*[reply("", ("get_top_stocks", {})) for _ in range(MAX_ROUNDS + 1)])
    await agent.ask("?")

    assert model.tool_choices == [None, None, None, None, "none"]


async def test_usage_is_summed_over_all_model_calls() -> None:
    agent, _ = make_agent(reply("", ("get_top_stocks", {})), reply(ANSWER, cached=800))
    assert (await agent.ask("?")).usage == TokenUsage(2000, 800, 200)


async def test_a_storage_failure_fails_the_request() -> None:
    store = FakeStockStore()
    store.failure = ConnectionError("storage is down")
    agent, model = make_agent(reply("", ("get_top_stocks", {})), reply(ANSWER), tools=StockTools(store, fixed_clock))
    with pytest.raises(ConnectionError):
        await agent.ask("?")
    assert len(model.calls) == 1
