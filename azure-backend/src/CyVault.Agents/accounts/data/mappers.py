"""Turns table rows and search documents into domain classes. The .NET app writes both."""

import re
from collections.abc import Mapping
from datetime import date
from decimal import Decimal
from typing import Any

from accounts.domain.models import INCOME, PURCHASE, Balance, BalanceMatch

Row = Mapping[str, Any]
"""One table row or search document: field name to value."""


def to_balance(row: Row) -> Balance:
    """A row of the balances table.

    Old rows have no type but a signed amount: negative was a purchase, the rest income.
    """
    amount = parse_amount(row.get("Amount", "0"))
    balance_type = row.get("Type") or (PURCHASE if amount < 0 else INCOME)
    # copy_abs() drops the minus sign without rounding; abs() would round to 28 digits.
    return Balance(row["RowKey"], amount.copy_abs(), row.get("Currency", ""), balance_type)


def parse_amount(text: str) -> Decimal:
    """The amount as an exact Decimal, for the texts C#'s decimal.Parse accepts too.

    Decimal() alone would also take "NaN" and "1e5". The error doesn't quote the text: it's private.
    """
    plain = text.strip().replace(",", "")
    if not re.fullmatch(r"[+-]?([0-9]+\.?[0-9]*|\.[0-9]+)", plain):
        raise ValueError("A stored amount isn't a plain decimal number.")
    return Decimal(plain)


def to_match(document: Row) -> BalanceMatch:
    """A document of the search index, without its owner."""
    # The date is a text like 2026-10-31T09:00:00Z, or null on old balances; only the day is shown.
    day = document.get("date")
    return BalanceMatch(
        id=document["balanceId"],
        name=document["name"],
        description=document["description"],
        amount=document["amount"],
        currency=document["currency"],
        type=document["type"],
        date=date.fromisoformat(day[:10]) if day else None,
    )
