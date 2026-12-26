"""Merges the results of several searches. The same rule as C#'s AiSearchBalanceIndex.BestMatches."""

from collections.abc import Iterable

from accounts.domain.models import BalanceMatch

MAX_MATCHES = 100
"""Most matches one search returns."""

MIN_SIMILARITY = 0.30
"""Below this, a balance isn't a match. The AI model still checks every match itself."""


def best_matches(scored: Iterable[tuple[BalanceMatch, float]]) -> list[BalanceMatch]:
    """Each balance once with its best similarity, without the weak ones, best first."""
    best: dict[str, tuple[BalanceMatch, float]] = {}
    for match, similarity in scored:
        if similarity < MIN_SIMILARITY:
            continue
        if match.id not in best or similarity > best[match.id][1]:
            best[match.id] = (match, similarity)
    # sorted() keeps the order of equal items, as C# does.
    ranked = sorted(best.values(), key=lambda item: -item[1])
    return [match for match, _ in ranked[:MAX_MATCHES]]
