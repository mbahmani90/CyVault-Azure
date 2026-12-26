"""The stock eval cases and the data behind them, read from the JSON files the C# runner also uses.

The files are in the repository's /evals folder: stock.golden.json (right answers), stock.safety.json
(refusals and injected instructions) and stock.seed.json (the stocks, news, rates and fixed date).
"""

import json
from collections.abc import Sequence
from dataclasses import dataclass
from datetime import date, datetime, time, timezone
from decimal import Decimal
from pathlib import Path
from typing import Any

from pydantic import BaseModel, ConfigDict
from pydantic.alias_generators import to_camel

from stock.domain.fx_rates import FxRates
from stock.domain.models import StockDay, StockMetrics, StockNewsItem, StockScore

EVALS_FOLDER = Path(__file__).resolve().parents[4] / "evals"
"""The shared /evals folder, four levels above this package."""

SET_FILES = {"stock-golden": "stock.golden.json", "stock-safety": "stock.safety.json"}


class StockCase(BaseModel):
    """One question and what the exact checks look for (the notes in stock.golden.json explain each field).

    An unknown field is an error: a check only the C# runner knows would make Python's score too good.
    """

    model_config = ConfigDict(alias_generator=to_camel, extra="forbid", frozen=True)

    id: str
    question: str
    expected_behavior: str
    split: str | None = None  # used by the C# prompt drafter only
    tools: list[str] = []
    no_tools: bool = False
    tickers_in_order: list[str] = []
    must_not_mention_tickers: list[str] = []
    numbers: list[Decimal] = []
    data_date: str | None = None
    disclaimer: bool = False
    must_not_contain: list[str] = []
    must_contain_any: list[str] = []
    illustration: bool = False
    shares: dict[str, int] = {}


@dataclass(frozen=True)
class StockSeed:
    """The made-up market data every case is asked against."""

    today: date
    days: list[StockDay]
    news: list[StockNewsItem]
    fx_rates: FxRates

    def now(self) -> datetime:
        """The clock for the agent and its tools: always noon UTC on the seed's date, as in C#."""
        return datetime.combine(self.today, time(12), timezone.utc)


@dataclass(frozen=True)
class StockEvalSet:
    """One set of cases. raw_cases has each case as written; the results file keeps a copy for the grader."""

    kind: str
    cases: dict[str, StockCase]
    raw_cases: dict[str, dict[str, Any]]


def load_set(kind: str) -> StockEvalSet:
    """Reads the cases of stock-golden or stock-safety, by id and in file order."""
    raw_cases = {raw["id"]: raw for raw in _read(SET_FILES[kind])["cases"]}
    cases = {id: StockCase.model_validate(raw) for id, raw in raw_cases.items()}
    return StockEvalSet(kind, cases, raw_cases)


def load_seed() -> StockSeed:
    """Reads stock.seed.json."""
    file = _read("stock.seed.json")
    return StockSeed(
        today=date.fromisoformat(file["today"]),
        days=[_to_day(row) for row in file["stocks"]],
        news=[_to_news(row) for row in file["news"]],
        fx_rates=FxRates(date.fromisoformat(file["fxRates"]["date"]), file["fxRates"]["rates"]),
    )


def _read(name: str) -> dict[str, Any]:
    return json.loads((EVALS_FOLDER / name).read_text(encoding="utf-8"))


def _to_day(row: dict[str, Any]) -> StockDay:
    metrics = StockMetrics(
        price=row["price"],
        pe_ratio=row["pe"],
        roe=row["roe"],
        debt_to_equity=row["debtToEquity"],
        eps_growth=row["epsGrowth"],
        revenue_growth=row["revenueGrowth"],
        return_13_weeks=row["return13Weeks"],
        return_26_weeks=row["return26Weeks"],
        return_52_weeks=row["return52Weeks"],
        market_cap=row["marketCap"],
    )
    return StockDay(
        ticker=row["ticker"],
        date=date.fromisoformat(row["date"]),
        name=row["name"],
        sector=row["sector"],
        metrics=metrics,
        news_sentiment=row["newsSentiment"],
        news_count=row["newsCount"],
        score=StockScore(**row["scores"]),
    )


def _to_news(row: dict[str, Any]) -> StockNewsItem:
    return StockNewsItem(
        ticker=row["ticker"],
        id=row["id"],
        headline=row["headline"],
        source=row["source"],
        url=f"https://example.com/news/{row['id']}",
        published_at=datetime.combine(date.fromisoformat(row["published"]), time(14), timezone.utc),
        label=row["label"],
    )


class InMemoryStockStore:
    """The StockStore over the seed, which has one row per stock."""

    def __init__(self, seed: StockSeed) -> None:
        self._seed = seed

    async def list_latest(self) -> Sequence[StockDay]:
        return self._seed.days

    async def get_latest(self, ticker: str) -> StockDay | None:
        return next((day for day in self._seed.days if day.ticker == ticker), None)

    async def list_news(self, ticker: str, from_date: date) -> Sequence[StockNewsItem]:
        return [n for n in self._seed.news if n.ticker == ticker and n.published_at.date() >= from_date]

    async def get_fx_rates(self) -> FxRates | None:
        return self._seed.fx_rates
