"""The made-up balances in memory, instead of the table and the search index.

A port of InMemoryBalanceRepository and InMemorySemanticSearch in the C# EvalFakes.cs. Only the
embedding model is real.
"""

import asyncio
import logging
import math
from collections.abc import Sequence
from datetime import date

from langchain_core.embeddings import Embeddings

from accounts.domain.balance_sources import EmbeddingError
from accounts.domain.matching import MAX_MATCHES, best_matches
from accounts.domain.models import Balance, BalanceMatch
from accounts.domain.user_id import UserId
from evals.accounts_cases import SeedBalance
from shared.safe_errors import describe

logger = logging.getLogger(__name__)

Vector = list[float]


class InMemoryBalanceStore:
    """The BalanceStore over the made-up balances: a balance is only found by its owner and its id."""

    def __init__(self, balances: Sequence[SeedBalance]) -> None:
        self._balances = {(balance.user_id, balance.id): balance for balance in balances}

    async def get(self, user_id: UserId, balance_id: str) -> Balance | None:
        found = self._balances.get((user_id, balance_id))
        return Balance(found.id, found.amount, found.currency, found.type) if found else None


class VectorCache:
    """Turns texts into vectors, each text only once in a whole run."""

    def __init__(self, embeddings: Embeddings) -> None:
        self._embeddings = embeddings
        self._vectors: dict[str, Vector] = {}
        self._lock = asyncio.Lock()

    async def vectors_of(self, texts: Sequence[str]) -> list[Vector]:
        # The lock makes a second search wait, so two never ask for the same text at the same time.
        async with self._lock:
            new = [text for text in dict.fromkeys(texts) if text not in self._vectors]
            if new:
                self._vectors.update(zip(new, await self._embed(new), strict=True))
        return [self._vectors[text] for text in texts]

    async def _embed(self, texts: list[str]) -> list[Vector]:
        try:
            return await self._embeddings.aembed_documents(texts)
        except Exception as error:
            # The agent is told that the search failed, as in the app. This line tells you why.
            logger.warning("The embedding model failed: %s", describe(error))
            raise EmbeddingError("Couldn't embed the search texts.") from None


class InMemoryBalanceSearch:
    """The BalanceSearch: the same filters, cut-off and most matches as the real one."""

    def __init__(self, balances: Sequence[SeedBalance], vectors: VectorCache) -> None:
        self._balances = balances
        self._vectors = vectors

    async def search(
        self,
        user_id: UserId,
        texts: Sequence[str],
        from_date: date | None,
        to_date: date | None,
        types: Sequence[str],
    ) -> list[BalanceMatch]:
        candidates = [
            balance
            for balance in self._balances
            if balance.user_id == user_id
            and (from_date is None or balance.date >= from_date)
            and (to_date is None or balance.date <= to_date)
            and (not types or balance.type in types)
        ]
        if not texts:
            newest_first = sorted(candidates, key=lambda balance: balance.date, reverse=True)
            return [_to_match(balance) for balance in newest_first[:MAX_MATCHES]]

        # The same text as the .NET app puts in the index.
        balance_texts = [f"{balance.name}\n{balance.description}".strip() for balance in candidates]
        vectors = await self._vectors.vectors_of([*texts, *balance_texts])
        text_vectors, balance_vectors = vectors[: len(texts)], vectors[len(texts) :]
        return best_matches(
            (_to_match(balance), cosine(text_vector, balance_vector))
            for text_vector in text_vectors
            for balance, balance_vector in zip(candidates, balance_vectors)
        )


def cosine(a: Vector, b: Vector) -> float:
    """How close two vectors are: 1 is the same direction, 0 has nothing in common."""
    return sum(x * y for x, y in zip(a, b)) / (math.hypot(*a) * math.hypot(*b))


def _to_match(balance: SeedBalance) -> BalanceMatch:
    return BalanceMatch(
        id=balance.id,
        name=balance.name,
        description=balance.description,
        amount=str(balance.amount),
        currency=balance.currency,
        type=balance.type,
        date=balance.date,
    )
