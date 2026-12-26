"""Exchange rates: how many USD one unit of another currency is worth."""

from collections.abc import Mapping
from dataclasses import dataclass
from datetime import date

EURO = "EUR"
DOLLAR = "USD"


@dataclass(frozen=True)
class FxRates:
    """The European Central Bank's rates of one day: units of each currency per one euro."""

    date: date
    per_euro: Mapping[str, float]

    def usd_per_unit(self, currency: str) -> float | None:
        """USD per one unit of an upper-case currency code; None when the rate isn't known."""
        if currency == DOLLAR:
            return 1.0
        usd_per_euro = self.per_euro.get(DOLLAR, 0.0)
        if not usd_per_euro > 0:
            return None
        if currency == EURO:
            return usd_per_euro
        # Other currencies go through the euro.
        units_per_euro = self.per_euro.get(currency, 0.0)
        return usd_per_euro / units_per_euro if units_per_euro > 0 else None
