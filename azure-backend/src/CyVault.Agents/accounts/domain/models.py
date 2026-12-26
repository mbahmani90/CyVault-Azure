"""The balances, as plain Python classes.

repr=False: Python then writes <Balance object at 0x...> in an error text, not the private values.
"""

from dataclasses import dataclass
from datetime import date
from decimal import Decimal

PURCHASE = "Purchase"
TRANSFER = "Transfer"
INCOME = "Income"
RECEIVE = "Receive"


@dataclass(frozen=True, repr=False)
class Balance:
    """What a total needs of one row of the balances table.

    The amount is never negative; the type says whether the money came in or went out.
    """

    id: str
    amount: Decimal
    currency: str
    type: str

    @property
    def is_outgoing(self) -> bool:
        return self.type in (PURCHASE, TRANSFER)


@dataclass(frozen=True, repr=False)
class BalanceMatch:
    """One balance the search found, as the AI model sees it: without its owner."""

    id: str
    name: str
    description: str
    amount: str
    """A decimal number as text, exactly as stored."""
    currency: str
    type: str
    date: date | None
