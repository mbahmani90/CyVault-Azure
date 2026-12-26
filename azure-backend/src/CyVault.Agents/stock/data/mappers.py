"""Turns table rows into domain classes. The C# StockEntityMapper writes these rows."""

import json
from collections.abc import Mapping
from datetime import date
from typing import Any

from stock.domain.fx_rates import FxRates
from stock.domain.models import StockDay, StockMetrics, StockNewsItem, StockScore

Row = Mapping[str, Any]
"""One table row: column name to value. A column that was null when saved is missing."""

LATEST_PARTITION = "~latest"
"""The partition with a copy of every stock's most recent row; its RowKey is the ticker."""


def to_stock_day(row: Row) -> StockDay:
    """A row of the latest partition as a StockDay."""
    return StockDay(
        ticker=row["RowKey"],
        date=date.fromisoformat(row["Date"]),
        name=row.get("Name", ""),
        sector=row.get("Sector", ""),
        metrics=StockMetrics(
            price=_float(row, "Price"),
            pe_ratio=_float(row, "PeRatio"),
            roe=_float(row, "Roe"),
            debt_to_equity=_float(row, "DebtToEquity"),
            eps_growth=_float(row, "EpsGrowth"),
            revenue_growth=_float(row, "RevenueGrowth"),
            return_13_weeks=_float(row, "Return13Weeks"),
            return_26_weeks=_float(row, "Return26Weeks"),
            return_52_weeks=_float(row, "Return52Weeks"),
            market_cap=_float(row, "MarketCap"),
        ),
        news_sentiment=_float(row, "NewsSentiment"),
        news_count=_int(row, "NewsCount"),
        score=StockScore(
            value=_float(row, "ValueScore") or 0.0,
            quality=_float(row, "QualityScore") or 0.0,
            growth=_float(row, "GrowthScore") or 0.0,
            momentum=_float(row, "MomentumScore") or 0.0,
            news=_float(row, "NewsScore") or 0.0,
            total=_float(row, "TotalScore") or 0.0,
        ),
    )


def to_news_item(row: Row) -> StockNewsItem:
    """A row of the news table as a StockNewsItem."""
    return StockNewsItem(
        ticker=row["PartitionKey"],
        id=_int(row, "NewsId"),
        headline=row.get("Headline", ""),
        source=row.get("Source", ""),
        url=row.get("Url", ""),
        published_at=row["PublishedAt"],
        label=_int(row, "Label"),
    )


def to_fx_rates(row: Row) -> FxRates:
    """The exchange rate row as FxRates; its Rates column is JSON, e.g. {"USD":1.08}."""
    return FxRates(date=date.fromisoformat(row["Date"]), per_euro=json.loads(row["Rates"]))


def _float(row: Row, column: str) -> float | None:
    value = row.get(column)
    return None if value is None else float(value)


def _int(row: Row, column: str) -> int:
    value = row.get(column, 0)
    # The Azure SDK returns a 64-bit number as EntityProperty(value, edm_type), not as an int.
    return int(getattr(value, "value", value))
