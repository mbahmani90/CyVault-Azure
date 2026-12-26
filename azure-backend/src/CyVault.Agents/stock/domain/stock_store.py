"""What the agent needs from storage. The data layer implements it; the tests use a fake."""

from collections.abc import Sequence
from datetime import date
from typing import Protocol

from stock.domain.fx_rates import FxRates
from stock.domain.models import StockDay, StockNewsItem


class StockStore(Protocol):
    """Reads the stock data. A Protocol is like a Kotlin interface, but classes don't have to name it.

    There are only read methods: the C# nightly job does all the writing.
    """

    async def list_latest(self) -> Sequence[StockDay]:
        """Every stock's most recently saved row, one per ticker."""
        ...

    async def get_latest(self, ticker: str) -> StockDay | None:
        """One stock's most recently saved row; None when the stock was never saved."""
        ...

    async def list_news(self, ticker: str, from_date: date) -> Sequence[StockNewsItem]:
        """The stock's headlines published on or after from_date."""
        ...

    async def get_fx_rates(self) -> FxRates | None:
        """The latest saved exchange rates; None when none were ever saved."""
        ...
