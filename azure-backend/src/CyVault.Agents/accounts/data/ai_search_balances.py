"""Finds balances by meaning in the Azure AI Search index the .NET app fills.

An embedding model turns a text into a vector, a long list of numbers. Texts that mean the same have
vectors close to each other, so "fruit" finds "banana". The index has the vector of every balance.
"""

import logging
from collections.abc import Sequence
from datetime import date
from typing import Any

from azure.search.documents.aio import SearchClient
from azure.search.documents.models import VectorizedQuery
from langchain_core.embeddings import Embeddings

from accounts.data.mappers import to_match
from accounts.domain.balance_sources import EmbeddingError, WrongOwnerError
from accounts.domain.matching import MAX_MATCHES, best_matches
from accounts.domain.models import BalanceMatch
from accounts.domain.user_id import UserId
from shared.safe_errors import describe

logger = logging.getLogger(__name__)

FIELDS = ["oid", "balanceId", "name", "description", "amount", "currency", "type", "date"]
"""The oid is only for the check in _run; it never leaves this file."""


class AiSearchBalances:
    """The BalanceSearch over the balances index. It only reads: the .NET app makes and fills the index."""

    def __init__(self, client: SearchClient, embeddings: Embeddings) -> None:
        self._client = client
        self._embeddings = embeddings

    async def search(
        self,
        user_id: UserId,
        texts: Sequence[str],
        from_date: date | None,
        to_date: date | None,
        types: Sequence[str],
    ) -> list[BalanceMatch]:
        query_filter = build_filter(user_id, from_date, to_date, types)
        if not texts:
            documents = await self._run(user_id, filter=query_filter, order_by=["date desc"])
            return [to_match(document) for document in documents]

        scored: list[tuple[BalanceMatch, float]] = []
        # One query per text, so one word never blurs another. One after the other, because the Free
        # tier of AI Search refuses parallel queries.
        for vector in await self._embed(texts):
            query = VectorizedQuery(vector=vector, k_nearest_neighbors=MAX_MATCHES, fields="vector")
            # preFilter: the filter runs first, so only this user's balances are compared at all.
            documents = await self._run(
                user_id, filter=query_filter, vector_queries=[query], vector_filter_mode="preFilter"
            )
            for document in documents:
                score = document["@search.score"]
                if score:
                    scored.append((to_match(document), similarity_of(score)))
        return best_matches(scored)

    async def _run(self, user_id: UserId, **query: Any) -> list[dict[str, Any]]:
        """Runs one query and checks that every result is this user's."""
        results = await self._client.search(search_text=None, select=FIELDS, top=MAX_MATCHES, **query)
        documents = [document async for document in results]
        # The filter already takes care of this. If it ever fails, there is no answer at all.
        if any(document.get("oid") != user_id.value for document in documents):
            raise WrongOwnerError("The search returned a balance that isn't this user's.")
        return documents

    async def _embed(self, texts: Sequence[str]) -> list[list[float]]:
        """One vector per text, from a single call to the embedding model."""
        try:
            return await self._embeddings.aembed_documents(list(texts))
        except Exception as error:
            logger.warning("Couldn't embed %d texts: %s", len(texts), describe(error))
            raise EmbeddingError("Couldn't embed the search texts.") from None


def build_filter(
    user_id: UserId, from_date: date | None, to_date: date | None, types: Sequence[str]
) -> str:
    """The OData filter, a kind of WHERE clause. It always starts with the user."""
    parts = [f"oid eq {quote(user_id.value)}"]
    if from_date:
        parts.append(f"date ge {from_date.isoformat()}T00:00:00.0000000+00:00")
    if to_date:
        # The last moment of the day that C# knows, so the whole day is included.
        parts.append(f"date le {to_date.isoformat()}T23:59:59.9999999+00:00")
    if types:
        parts.append("(" + " or ".join(f"type eq {quote(name)}" for name in types) + ")")
    return " and ".join(parts)


def quote(text: str) -> str:
    """A text in an OData filter. A quote inside it is doubled, so it can't end the text early."""
    return "'" + text.replace("'", "''") + "'"


def similarity_of(score: float) -> float:
    """AI Search scores a vector match as 1 / (1 + distance), where distance is 1 - similarity."""
    return 2 - 1 / score
