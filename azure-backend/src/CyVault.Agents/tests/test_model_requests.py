"""The loop with LangChain's real OpenAI client, against a fake HTTP server: checks what is really sent."""

import json
from typing import Any

import httpx2
from langchain_openai import ChatOpenAI

from fakes import FakeStockStore, fixed_clock, make_day
from stock.agent.graph import StockAgent, TokenUsage
from stock.agent.tools import StockTools


def completion(message: dict[str, Any], finish_reason: str) -> dict[str, Any]:
    """A response of the Chat Completions API."""
    return {
        "id": "c1", "object": "chat.completion", "created": 1, "model": "gpt-test-2026-01-01",
        "choices": [{"index": 0, "finish_reason": finish_reason, "message": {"role": "assistant", **message}}],
        "usage": {
            "prompt_tokens": 1000, "completion_tokens": 100, "total_tokens": 1100,
            "prompt_tokens_details": {"cached_tokens": 600},
        },
    }


def tool_call(id: str, name: str, arguments: str) -> dict[str, Any]:
    return {"id": id, "type": "function", "function": {"name": name, "arguments": arguments}}


async def ask(*responses: dict[str, Any]) -> tuple[Any, list[dict[str, Any]]]:
    """Asks the agent; returns its reply and the requests the server got."""
    requests: list[dict[str, Any]] = []

    def respond(request: httpx2.Request) -> httpx2.Response:
        requests.append(json.loads(request.content))
        return httpx2.Response(200, json=responses[len(requests) - 1])

    store = FakeStockStore()
    store.days = [make_day("MSFT", 80)]
    async with httpx2.AsyncClient(transport=httpx2.MockTransport(respond)) as http:
        model = ChatOpenAI(model="gpt-test", api_key="not-a-real-key", http_async_client=http, use_responses_api=False)
        agent = StockAgent(model, "gpt-test", StockTools(store, fixed_clock), fixed_clock)
        return await agent.ask("Top stocks?"), requests


async def test_every_tool_call_gets_its_result_even_with_broken_arguments() -> None:
    calls = [
        tool_call("a", "get_top_stocks", '{"count": 1}'),
        tool_call("b", "get_stock", "not json"),
        tool_call("c", "get_stock", '{"ticker": "MSFT"}'),
    ]
    reply, requests = await ask(
        completion({"content": None, "tool_calls": calls}, "tool_calls"),
        completion({"content": "MSFT ranks first."}, "stop"),
    )

    assert reply.answer == "MSFT ranks first."
    assert reply.usage == TokenUsage(2000, 1200, 200)
    assert [tool["function"]["name"] for tool in requests[0]["tools"]] == [
        "get_top_stocks", "get_stock", "get_stock_news", "illustrate_allocation",
    ]
    assert "tool_choice" not in requests[0]

    _, _, assistant, *results = requests[1]["messages"]
    # LangChain moves a call with broken arguments to the end; the results follow the same order.
    assert [call["id"] for call in assistant["tool_calls"]] == ["a", "c", "b"]
    assert [result["tool_call_id"] for result in results] == ["a", "c", "b"]
    assert json.loads(results[1]["content"])["found"] is True
    assert json.loads(results[2]["content"]) == {"error": "The arguments aren't valid JSON."}


async def test_the_fifth_request_turns_tools_off() -> None:
    asks_for_a_tool = completion({"content": None, "tool_calls": [tool_call("a", "get_top_stocks", "{}")]}, "tool_calls")
    _, requests = await ask(*[asks_for_a_tool] * 4, completion({"content": "Done."}, "stop"))
    assert [request.get("tool_choice") for request in requests] == [None, None, None, None, "none"]
