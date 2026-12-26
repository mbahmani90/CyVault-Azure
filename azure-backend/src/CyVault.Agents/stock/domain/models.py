"""The stock data, as plain Python classes. The C# nightly job fills the tables these come from."""

from dataclasses import dataclass
from datetime import date, datetime
from enum import IntEnum


@dataclass(frozen=True)
class StockMetrics:
    """The measures of one stock on one day. The data source has gaps, so each may be None."""

    price: float | None = None
    pe_ratio: float | None = None
    roe: float | None = None
    debt_to_equity: float | None = None
    eps_growth: float | None = None
    revenue_growth: float | None = None
    return_13_weeks: float | None = None
    return_26_weeks: float | None = None
    return_52_weeks: float | None = None
    market_cap: float | None = None
    """In millions of USD."""


@dataclass(frozen=True)
class StockScore:
    """The five sub-scores and the total, each from 0 to 100."""

    value: float
    quality: float
    growth: float
    momentum: float
    news: float
    total: float


@dataclass(frozen=True)
class StockDay:
    """One stock's row for one day: what was fetched and how it scored."""

    ticker: str
    date: date
    name: str
    sector: str
    metrics: StockMetrics
    news_sentiment: float | None
    news_count: int
    score: StockScore


class NewsLabel(IntEnum):
    """The effect of a headline on its company."""

    NEGATIVE = -1
    NEUTRAL = 0
    POSITIVE = 1


@dataclass(frozen=True)
class StockNewsItem:
    """One labelled headline."""

    ticker: str
    id: int
    headline: str
    source: str
    url: str
    published_at: datetime
    label: int
