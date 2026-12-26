"""Adds up balances per currency. Every total is computed here, never by the AI model."""

from collections.abc import Iterable
from dataclasses import dataclass
from decimal import Decimal, localcontext

from accounts.domain.models import Balance

ENOUGH_DIGITS = 100
"""Python rounds a Decimal sum to 28 digits by default. With this many, a sum is always exact."""


@dataclass(repr=False)
class CurrencyTotal:
    """The money that went out and came in, in one currency."""

    currency: str
    spent: Decimal = Decimal(0)
    received: Decimal = Decimal(0)
    net: Decimal = Decimal(0)
    count: int = 0


def total_per_currency(balances: Iterable[Balance]) -> list[CurrencyTotal]:
    """One total per currency, in the order the currencies first appear."""
    totals: dict[str, CurrencyTotal] = {}
    with localcontext(prec=ENOUGH_DIGITS):
        for balance in balances:
            total = totals.setdefault(balance.currency, CurrencyTotal(balance.currency))
            total.count += 1
            if balance.is_outgoing:
                total.spent += balance.amount
            else:
                total.received += balance.amount
        for total in totals.values():
            total.net = total.received - total.spent
    return list(totals.values())
