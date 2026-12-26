"""The stock agent's four tools: what the AI model is told about them, and the code that runs them.

They only read market data, the same for every user, so no tool takes or needs a user. A result is
compact JSON with rounded numbers. A measure the data source didn't have is left out, never sent as 0.
The names, descriptions and results are the same as in the C# StockAgentTools (stock-v3).
"""

import json
import math
import re
from collections.abc import Callable
from datetime import date, datetime, timedelta, timezone
from decimal import Decimal
from typing import Any

from pydantic import ValidationError

from stock.agent.tool_inputs import (
    AllocationInput,
    StockInput,
    StockNewsInput,
    ToolInput,
    TopStocksInput,
    error_text,
)
from stock.domain import allocation
from stock.domain.fx_rates import DOLLAR, FxRates
from stock.domain.models import NewsLabel, StockDay
from stock.domain.stock_store import StockStore

MAX_HEADLINES = 20
STALE_AFTER_DAYS = 2
"""Stock data older than this is flagged stale (the scoring runs every night)."""
FX_STALE_AFTER_DAYS = 5
"""The same for exchange rates (the central bank skips weekends and holidays)."""

NO_DATA = {"note": "No stock data has been saved yet."}

ALLOCATION_RULE = (
    "The top {0} stocks by CyVault total score on the latest scored day, at most 2 per sector, weighted by score, "
    "at most 25% each (the excess spread over the others by score), weights summing to 100%. Each part buys whole "
    "shares at the latest saved USD price; the leftovers are pooled and buy more whole shares, best score first, "
    "while no stock goes over the cap; a stock whose share costs more than its part is dropped and the next "
    "eligible stock takes its place. What no whole share fits is the leftover."
)

Result = dict[str, Any]
Clock = Callable[[], datetime]


def _definition(name: str, description: str, input_type: type[ToolInput]) -> Result:
    """One tool in the format the OpenAI API expects."""
    return {
        "type": "function",
        "function": {
            "name": name,
            "description": description,
            "parameters": input_type.schema_for_model(),
        },
    }


TOOL_DEFINITIONS: list[Result] = [
    _definition(
        "get_top_stocks",
        "The S&P 500 stocks with the highest total score on the latest scored day, best first, with the "
        "date, the five sub-scores (value, quality, growth, momentum, news; each 0-100), price and P/E. "
        "Optionally only one GICS sector.",
        TopStocksInput,
    ),
    _definition(
        "get_stock",
        "One stock's latest saved row: its date, name, sector, price, P/E, ROE, debt to equity, EPS and "
        "revenue growth, 13/26/52-week returns, market cap, news sentiment, the five sub-scores and the total.",
        StockInput,
    ),
    _definition(
        "get_stock_news",
        "One stock's saved headlines from the last days, newest first (at most 20), each labelled "
        "positive, neutral or negative for the company.",
        StockNewsInput,
    ),
    _definition(
        "illustrate_allocation",
        "An illustration, not a recommendation: the amount spread over CyVault's top-ranked stocks by a fixed "
        "rule, in whole shares (the top stocks by total score, at most 2 per sector, weighted by score, at most "
        "25% each). Each stock's part buys whole shares at the latest USD price; the leftovers are pooled and "
        "buy more whole shares, best score first, without any stock going over the cap; a stock whose share "
        "costs more than its part is dropped and the next eligible stock takes its place. Returns per stock "
        "the whole shares, the price in USD, the cost (shares x price) in the user's currency and its actual "
        "percent of the amount, plus the total spent, the total leftover, any dropped stocks, the data date, "
        "the rule and the exchange rate used. Every number is computed; present them as returned.",
        AllocationInput,
    ),
]


def utc_now() -> datetime:
    """The real clock; the tests pass a fixed one instead."""
    return datetime.now(timezone.utc)


class StockTools:
    """Runs the tool calls the AI model asks for."""

    def __init__(self, store: StockStore, clock: Clock = utc_now) -> None:
        self._store = store
        self._clock = clock

    async def run(self, name: str, arguments: dict[str, Any]) -> str:
        """Runs one tool call and returns its result as JSON for the model.

        The model's own mistakes come back as {"error"}, so it can correct them. Any other failure,
        such as storage being down, is raised and fails the whole request.
        """
        try:
            match name:
                case "get_top_stocks":
                    result = await self._top_stocks(TopStocksInput.model_validate(arguments))
                case "get_stock":
                    result = await self._stock(StockInput.model_validate(arguments))
                case "get_stock_news":
                    result = await self._news(StockNewsInput.model_validate(arguments))
                case "illustrate_allocation":
                    result = await self._allocation(AllocationInput.model_validate(arguments))
                case _:
                    result = {"error": f"There's no tool called {name}."}
        except ValidationError as error:
            result = {"error": error_text(error)}
        return to_json(result)

    async def _top_stocks(self, tool_input: TopStocksInput) -> Result:
        latest = await self._store.list_latest()
        if not latest:
            return NO_DATA

        # One day's ranking: a stock skipped in the last run keeps an older row, which isn't comparable.
        newest = max(day.date for day in latest)
        days = [day for day in latest if day.date == newest]
        sector = None
        if tool_input.sector is not None:
            sectors = sorted({day.sector for day in days if day.sector})
            sector = next((s for s in sectors if s.lower() == tool_input.sector.lower()), None)
            if sector is None:
                return {"error": f'No sector called "{tool_input.sector}".', "sectors": sectors}
            days = [day for day in days if day.sector == sector]

        days.sort(key=lambda day: (-day.score.total, day.ticker))
        top = days[: tool_input.count]
        return {
            "date": newest.isoformat(),
            "stale": self._stale(newest),
            "sector": sector,
            "count": len(top),
            "stocks": [
                {
                    "rank": rank,
                    "ticker": day.ticker,
                    "name": day.name,
                    "sector": day.sector if sector is None else None,
                    **_scores(day),
                    "price": round_number(day.metrics.price, 2),
                    "pe": round_number(day.metrics.pe_ratio, 1),
                }
                for rank, day in enumerate(top, start=1)
            ],
        }

    async def _stock(self, tool_input: StockInput) -> Result:
        day = await self._find_stock(tool_input.ticker)
        if day is None:
            return _not_found(tool_input.ticker)
        metrics = day.metrics
        return {
            "ticker": day.ticker,
            "found": True,
            "date": day.date.isoformat(),
            "stale": self._stale(day.date),
            "name": day.name,
            "sector": day.sector,
            "price": round_number(metrics.price, 2),
            "pe": round_number(metrics.pe_ratio, 1),
            "roePercent": round_number(metrics.roe, 1),
            "debtToEquity": round_number(metrics.debt_to_equity, 2),
            "epsGrowthPercent": round_number(metrics.eps_growth, 1),
            "revenueGrowthPercent": round_number(metrics.revenue_growth, 1),
            "return13WeeksPercent": round_number(metrics.return_13_weeks, 1),
            "return26WeeksPercent": round_number(metrics.return_26_weeks, 1),
            "return52WeeksPercent": round_number(metrics.return_52_weeks, 1),
            "marketCapMillionsUsd": round_number(metrics.market_cap, 0),
            "newsSentiment": round_number(day.news_sentiment, 2),
            "newsCount": day.news_count,
            "scores": _scores(day),
        }

    async def _news(self, tool_input: StockNewsInput) -> Result:
        # Only stocks in the saved data: a ticker the scoring never saw has no news either.
        if await self._find_stock(tool_input.ticker) is None:
            return _not_found(tool_input.ticker)

        from_date = self._today() - timedelta(days=tool_input.days)
        news = sorted(
            await self._store.list_news(tool_input.ticker, from_date),
            key=lambda item: (item.published_at, item.id),
            reverse=True,
        )
        labels = {NewsLabel.POSITIVE: "positive", NewsLabel.NEGATIVE: "negative"}
        return {
            "ticker": tool_input.ticker,
            "from": from_date.isoformat(),
            "count": min(len(news), MAX_HEADLINES),
            "more": len(news) - MAX_HEADLINES if len(news) > MAX_HEADLINES else None,
            "headlines": [
                {
                    "date": item.published_at.astimezone(timezone.utc).date().isoformat(),
                    "headline": item.headline,
                    "source": item.source,
                    "label": labels.get(item.label, "neutral"),
                }
                for item in news[:MAX_HEADLINES]
            ],
        }

    async def _allocation(self, tool_input: AllocationInput) -> Result:
        amount, currency = tool_input.amount, tool_input.currency

        # Currency first: no point ranking for an amount we can't convert.
        rates: FxRates | None = None
        usd_per_unit: float | None = 1.0
        if currency != DOLLAR:
            rates = await self._store.get_fx_rates()
            if rates is None:
                return {
                    "error": "No exchange rates are saved yet, so only USD amounts can be illustrated. "
                    "Ask the user for the amount in USD.",
                    "currency": currency,
                }
            usd_per_unit = rates.usd_per_unit(currency)
            if usd_per_unit is None:
                return {
                    "error": f"There's no exchange rate for {currency}. Ask the user for the amount in EUR or USD.",
                    "currency": currency,
                }

        latest = await self._store.list_latest()
        if not allocation.pick(latest, tool_input.count):
            return NO_DATA

        illustration = allocation.illustrate(latest, tool_input.count, amount, usd_per_unit)
        lines = illustration.lines
        newest = max(day.date for day in latest)
        note = None
        if not lines:
            note = (
                f"{amount:.2f} {currency} is too small to buy one whole share "
                "of the top-ranked stocks under the rule, so there is nothing to illustrate."
            )
        elif len(lines) < tool_input.count:
            note = (
                f"Only {len(lines)} stocks fit the rule "
                "(at most 2 per sector, with a price, at least one whole share)."
            )
        stocks = [
            {
                "rank": rank,
                "ticker": line.stock.ticker,
                "name": line.stock.name,
                "sector": line.stock.sector,
                "score": round_number(line.stock.score.total, 1),
                "shares": line.shares,
                "priceUsd": line.price_usd,
                "cost": line.cost,
                "percent": line.percent,
            }
            for rank, line in enumerate(lines, start=1)
        ]
        dropped = [
            {"ticker": day.ticker, "name": day.name, "priceUsd": round_number(day.metrics.price, 2)}
            for day in illustration.dropped
        ]
        # With no lines, the fields about them are None, so they're left out.
        return {
            "illustration": True,
            "date": newest.isoformat(),
            "stale": self._stale(newest),
            "currency": currency,
            "amount": amount,
            "requestedCount": tool_input.count if lines and len(lines) < tool_input.count else None,
            "count": len(lines),
            "note": note,
            "rule": ALLOCATION_RULE.format(len(lines)) if lines else None,
            "exchangeRate": self._exchange_rate(currency, usd_per_unit, rates),
            "stocks": stocks or None,
            "totalSpent": illustration.spent if lines else None,
            "totalLeftover": illustration.leftover if lines else None,
            "leftoverPercent": illustration.leftover_percent if lines else None,
            "dropped": dropped or None,
        }

    def _exchange_rate(self, currency: str, usd_per_unit: float, rates: FxRates | None) -> Result | None:
        if rates is None:
            return None
        return {
            "text": f"1 {currency} = {to_json(round_number(usd_per_unit, 4))} USD",
            "usdPerUnit": round_number(usd_per_unit, 6),
            "date": rates.date.isoformat(),
            "stale": True if (self._today() - rates.date).days > FX_STALE_AFTER_DAYS else None,
            "source": "ECB euro reference rates",
        }

    async def _find_stock(self, ticker: str) -> StockDay | None:
        # Text that can't be a ticker isn't looked up; it's simply not found.
        if not re.fullmatch(r"[A-Z0-9]{1,6}(\.[A-Z]{1,2})?", ticker):
            return None
        return await self._store.get_latest(ticker)

    def _today(self) -> date:
        return self._clock().astimezone(timezone.utc).date()

    def _stale(self, day: date) -> bool | None:
        """True for old data, else None, which leaves the field out."""
        return True if (self._today() - day).days > STALE_AFTER_DAYS else None


def _scores(day: StockDay) -> Result:
    score = day.score
    return {
        "total": round_number(score.total, 1),
        "value": round_number(score.value, 1),
        "quality": round_number(score.quality, 1),
        "growth": round_number(score.growth, 1),
        "momentum": round_number(score.momentum, 1),
        "news": round_number(score.news, 1),
    }


def _not_found(ticker: str) -> Result:
    return {
        "ticker": ticker,
        "found": False,
        "note": f"{ticker} isn't in the saved stock data (the S&P 500 as scored each night).",
    }


def round_number(value: float | None, digits: int) -> float | None:
    """Rounds half away from zero, with the same float steps as C#'s Math.Round.

    Python's own round() goes half to even: round(72.25, 1) is 72.2, where the answer must be 72.3.
    """
    if value is None or not math.isfinite(value):
        return None
    scale = 10.0**digits
    # 0.49999999999999994 is the largest float below 0.5; C# adds it so 0.49999999999999994 stays 0.
    scaled = value * scale
    return math.trunc(scaled + math.copysign(0.49999999999999994, scaled)) / scale


def to_json(value: Any) -> str:
    """Compact JSON. Fields that are None are left out and whole numbers have no ".0", as in C#."""
    return json.dumps(_clean(value), ensure_ascii=False, separators=(",", ":"))


def _clean(value: Any) -> Any:
    if isinstance(value, dict):
        return {key: _clean(item) for key, item in value.items() if item is not None}
    if isinstance(value, list):
        return [_clean(item) for item in value]
    if isinstance(value, (float, Decimal)):
        return int(value) if value == int(value) else float(value)
    return value
