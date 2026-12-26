"""What the tests use instead of real storage and a real AI model."""

import json
from collections.abc import Sequence
from datetime import date, datetime, timezone
from typing import Any

from langchain_core.callbacks import CallbackManagerForLLMRun
from langchain_core.language_models import BaseChatModel
from langchain_core.messages import AIMessage, BaseMessage
from langchain_core.outputs import ChatGeneration, ChatResult
from langchain_core.runnables import Runnable
from pydantic import Field

from stock.domain.fx_rates import FxRates
from stock.domain.models import StockDay, StockMetrics, StockNewsItem, StockScore

TODAY = date(2026, 12, 14)
NOW = datetime(2026, 12, 14, 23, 0, tzinfo=timezone.utc)


def fixed_clock() -> datetime:
    return NOW


def make_day(
    ticker: str,
    total: float,
    sector: str = "Information Technology",
    metrics: StockMetrics = StockMetrics(price=101.256, pe_ratio=25.04, roe=31.449, market_cap=2_500_123.6),
    day: date = TODAY,
) -> StockDay:
    score = StockScore(61.234, 72.25, 55.56, 40.04, 80, total)
    return StockDay(ticker, day, f"{ticker} Inc", sector, metrics, 0.4567, 3, score)


def priced(
    ticker: str, total: float, sector: str, price: float | None = 100, day: date = TODAY
) -> StockDay:
    """A stock where only the price, score and sector matter, for the allocation tests."""
    return make_day(ticker, total, sector, StockMetrics(price=price), day)


class FakeStockStore:
    """The StockStore in memory. With `failure` set, every read raises it."""

    def __init__(self) -> None:
        self.days: list[StockDay] = []
        self.news: list[StockNewsItem] = []
        self.fx_rates: FxRates | None = None
        self.failure: Exception | None = None

    async def list_latest(self) -> Sequence[StockDay]:
        self._fail_if_asked()
        latest: dict[str, StockDay] = {}
        for day in self.days:
            if day.ticker not in latest or day.date > latest[day.ticker].date:
                latest[day.ticker] = day
        return list(latest.values())

    async def get_latest(self, ticker: str) -> StockDay | None:
        return next((day for day in await self.list_latest() if day.ticker == ticker), None)

    async def list_news(self, ticker: str, from_date: date) -> Sequence[StockNewsItem]:
        self._fail_if_asked()
        return [n for n in self.news if n.ticker == ticker and n.published_at.date() >= from_date]

    async def get_fx_rates(self) -> FxRates | None:
        self._fail_if_asked()
        return self.fx_rates

    def _fail_if_asked(self) -> None:
        if self.failure is not None:
            raise self.failure


class FakeChatModel(BaseChatModel):
    """An AI model that replies from a script and remembers what it was sent."""

    script: list[AIMessage]
    calls: list[list[BaseMessage]] = Field(default_factory=list)
    tool_choices: list[str | None] = Field(default_factory=list)

    @property
    def _llm_type(self) -> str:
        return "fake"

    def bind_tools(self, tools: Sequence[Any], *, tool_choice: str | None = None, **kwargs: Any) -> Runnable:
        return self.bind(tools=tools, tool_choice=tool_choice)

    def _generate(
        self,
        messages: list[BaseMessage],
        stop: list[str] | None = None,
        run_manager: CallbackManagerForLLMRun | None = None,
        **kwargs: Any,
    ) -> ChatResult:
        self.calls.append(list(messages))
        self.tool_choices.append(kwargs["tool_choice"])
        return ChatResult(generations=[ChatGeneration(message=self.script[len(self.calls) - 1])])


def reply(text: str = "", *tool_calls: tuple[str, dict[str, Any]], cached: int = 0) -> AIMessage:
    """One scripted model reply: a text, or the tool calls it asks for. It used 1000 + 100 tokens."""
    return AIMessage(
        content=text,
        tool_calls=[
            {"name": name, "args": arguments, "id": f"call-{i}-{name}"}
            for i, (name, arguments) in enumerate(tool_calls)
        ],
        usage_metadata={
            "input_tokens": 1000,
            "output_tokens": 100,
            "total_tokens": 1100,
            "input_token_details": {"cache_read": cached},
        },
    )


def tool_results(messages: Sequence[BaseMessage]) -> list[dict[str, Any]]:
    """The tool results in a conversation, in order."""
    return [json.loads(message.text) for message in messages if message.type == "tool"]
