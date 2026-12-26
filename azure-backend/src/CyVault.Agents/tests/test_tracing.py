"""Conversations must never go to LangSmith, whatever the environment says."""

from collections.abc import Iterator
from typing import Any

import pytest
from langchain_core.callbacks import BaseCallbackHandler
from langchain_core.tracers import langchain as langchain_tracing
from langsmith.utils import get_env_var

from accounts.agent.graph import AccountsAgent
from accounts.domain.user_id import UserId
from accounts_fakes import ANNA
from fakes import FakeChatModel, FakeStockStore, fixed_clock, reply
from stock.agent.graph import StockAgent
from stock.agent.tools import StockTools


@pytest.fixture(params=["LANGSMITH_TRACING", "LANGSMITH_TRACING_V2", "LANGCHAIN_TRACING_V2"])
def tracers(request: pytest.FixtureRequest, monkeypatch: pytest.MonkeyPatch) -> Iterator[list[Any]]:
    """Tracing is switched on by mistake. Gives the tracers LangChain made; a fake one that sends nothing."""
    made: list[Any] = []

    class FakeTracer(BaseCallbackHandler):
        def __init__(self, **kwargs: Any) -> None:
            made.append(self)
            raise RuntimeError("no real tracer in the tests")  # LangChain then goes on without one

    monkeypatch.setattr(langchain_tracing, "LangChainTracer", FakeTracer)
    monkeypatch.setenv(request.param, "true")
    get_env_var.cache_clear()  # LangSmith remembers the environment
    yield made
    monkeypatch.undo()
    get_env_var.cache_clear()


async def test_no_agent_is_traced(tracers: list[Any]) -> None:
    script = [reply("", ("get_top_stocks", {})), reply("Done.")]
    await StockAgent(FakeChatModel(script=script), "m", StockTools(FakeStockStore(), fixed_clock), fixed_clock).ask("Top?")
    # A made-up tool, so the accounts agent needs no balances here.
    script = [reply("", ("no_such_tool", {})), reply("Done.")]
    await AccountsAgent(FakeChatModel(script=script), "m", None, None).ask("Rent?", UserId(ANNA))
    assert tracers == []

    # The same model outside the agents is traced, so the check above does prove something.
    await FakeChatModel(script=[reply("Hi.")]).bind(tool_choice=None).ainvoke("Hello")
    assert tracers
