"""What the agent needs from storage and search. The data layer implements it; the tests use fakes.

A Protocol is like a Kotlin interface, but classes don't have to name it. There are only read methods,
and each one takes the user first: there is no way to read balances without saying whose.
"""

from collections.abc import Sequence
from datetime import date
from typing import Protocol

from accounts.domain.models import Balance, BalanceMatch
from accounts.domain.user_id import UserId


class WrongOwnerError(Exception):
    """Storage returned something that isn't this user's. The whole question fails: better no answer."""


class EmbeddingError(Exception):
    """The search texts couldn't be turned into vectors."""


class BalanceStore(Protocol):
    """The balances table, the source of truth for amounts."""

    async def get(self, user_id: UserId, balance_id: str) -> Balance | None:
        """One of the user's balances; None when this user has none with that id."""
        ...


class BalanceSearch(Protocol):
    """The search index: finds balances by meaning."""

    async def search(
        self,
        user_id: UserId,
        texts: Sequence[str],
        from_date: date | None,
        to_date: date | None,
        types: Sequence[str],
    ) -> Sequence[BalanceMatch]:
        """The user's balances closest in meaning to any of the texts, best first, at most 100.

        Without texts, the newest balances first. Both dates are included; no types means every type.
        """
        ...
