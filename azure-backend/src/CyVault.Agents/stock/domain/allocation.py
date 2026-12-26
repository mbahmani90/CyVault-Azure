"""The illustrative allocation: an amount spread over the top-ranked stocks by a fixed rule.

Every number is computed here, never by the AI model. It is not a recommendation.
This is a port of the C# StockAllocation and gives the same results; keep the two the same.

The rule:
1. Take the latest day's stocks with a price, best total score first (ties by ticker).
2. Pick at most 2 per sector, until `count` are chosen.
3. Weight them by score, with no stock above 25% (or 1/n when there are fewer than 4 stocks).
4. Each stock's part of the amount buys whole shares.
5. The leftovers are pooled and buy one more share at a time, best score first, within the cap.
6. A stock that got no share is dropped, the next one takes its place, and the rule runs again.

Money is Decimal, because float can't hold cents exactly. Scores and weights are float, as in C#.
"""

import math
from collections import Counter
from collections.abc import Sequence
from dataclasses import dataclass, replace
from decimal import ROUND_HALF_UP, Decimal

from stock.domain.models import StockDay

DEFAULT_COUNT = 5
MIN_COUNT = 3
MAX_COUNT = 10
MAX_PER_SECTOR = 2
MAX_WEIGHT = 0.25
MAX_AMOUNT = Decimal(10_000_000)
"""The largest amount illustrated, in any currency."""

_CENT = Decimal("0.01")


@dataclass(frozen=True)
class AllocationLine:
    """One stock of an illustration: its whole shares and what they cost in the user's currency."""

    stock: StockDay
    weight: float
    """The score weight (0 to 1) the stock's part was cut by, before whole shares."""
    price_usd: Decimal
    shares: int
    cost: Decimal
    percent: float
    """The cost's actual share of the amount, to 0.1."""


@dataclass(frozen=True)
class Allocation:
    """An illustration. The lines' percents plus leftover_percent add up to exactly 100."""

    lines: Sequence[AllocationLine]
    spent: Decimal
    leftover: Decimal
    leftover_percent: float
    dropped: Sequence[StockDay] = ()
    """Stocks that were picked but left out, because one share costs more than their part."""


def illustrate(
    latest: Sequence[StockDay], count: int, amount: Decimal, usd_per_unit: float
) -> Allocation:
    """The full rule: pick stocks, spread the amount, and replace any stock that got no share.

    usd_per_unit is how many USD one unit of the user's currency is worth. The result has no lines
    when nothing can be bought; `dropped` then lists the stocks that were tried.
    """
    dropped: list[StockDay] = []
    while True:
        picked = pick(latest, count, excluded={stock.ticker for stock in dropped})
        if not picked:
            return Allocation([], Decimal(0), amount, 100.0, dropped)
        allocation = allocate(picked, amount, usd_per_unit)
        without_shares = [line.stock for line in allocation.lines if line.shares == 0]
        if not without_shares:
            return replace(allocation, dropped=dropped)
        dropped.extend(without_shares)


def pick(
    latest: Sequence[StockDay], count: int, excluded: set[str] | frozenset[str] = frozenset()
) -> list[StockDay]:
    """The newest day's best stocks with a price, at most 2 per sector, skipping excluded tickers."""
    if not latest:
        return []
    newest = max(day.date for day in latest)
    candidates = [
        day
        for day in latest
        if day.date == newest
        and day.metrics.price is not None
        and day.metrics.price > 0
        and math.isfinite(day.score.total)
        and day.ticker not in excluded
    ]
    candidates.sort(key=lambda day: (-day.score.total, day.ticker))

    picked: list[StockDay] = []
    per_sector: Counter[str] = Counter()
    for day in candidates:
        if len(picked) == count:
            break
        if per_sector[day.sector] < MAX_PER_SECTOR:
            per_sector[day.sector] += 1
            picked.append(day)
    return picked


def weights_for(scores: Sequence[float], cap: float = MAX_WEIGHT) -> list[float]:
    """Weights in proportion to the scores, summing to 1, with none above the cap.

    A stock over the cap is held at it, and the rest is spread over the others by score. That can
    push another stock over, so it repeats until none is.
    """
    n = len(scores)
    if n == 0:
        return []
    cap = max(cap, 1.0 / n)
    raw = [score if math.isfinite(score) and score > 0 else 0.0 for score in scores]
    if sum(raw) <= 0:
        raw = [1.0] * n

    weights = [0.0] * n
    free = list(range(n))  # the stocks not held at the cap
    remaining = 1.0
    while True:
        free_sum = sum(raw[i] for i in free)
        for i in free:
            weights[i] = remaining * raw[i] / free_sum if free_sum > 0 else remaining / len(free)
        over = [i for i in free if weights[i] > cap + 1e-12]
        if not over:
            break
        for i in over:
            weights[i] = cap
            remaining -= cap
        free = [i for i in free if i not in over]

    # Divide by the total, so float error can't leave the sum off 1.
    total = sum(weights)
    return [weight / total for weight in weights]


def allocate(stocks: Sequence[StockDay], amount: Decimal, usd_per_unit: float) -> Allocation:
    """Spreads the amount over exactly these stocks (from pick, best first).

    A line can end with 0 shares here; illustrate replaces those stocks.
    """
    n = len(stocks)
    if n == 0 or amount <= 0:
        return Allocation([], Decimal(0), max(Decimal(0), amount), 100.0 if amount > 0 else 0.0)

    rate = _to_decimal(usd_per_unit)
    prices = [_to_cents(_to_decimal(stock.metrics.price or 0.0)) for stock in stocks]
    weights = weights_for([stock.score.total for stock in stocks])
    amount_in_cents = int((amount * 100).to_integral_value(ROUND_HALF_UP))
    parts = [Decimal(cents) / 100 for cents in largest_remainder(weights, amount_in_cents)]

    def cost(i: int, share_count: int) -> Decimal:
        """What that many shares of stock i cost, in the user's currency."""
        return _to_cents(share_count * prices[i] / rate)

    # Each part buys whole shares.
    shares = [0] * n
    for i in range(n):
        if prices[i] <= 0:
            continue
        shares[i] = math.floor(parts[i] * rate / prices[i])
        # Rounding the cost to cents may put it just over the part: never spend more than the part.
        while shares[i] > 0 and cost(i, shares[i]) > parts[i]:
            shares[i] -= 1

    # The pooled leftover buys one more share at a time, always for the best stock it still fits.
    cap = amount * _to_decimal(MAX_WEIGHT) if n * MAX_WEIGHT >= 1 else amount / n
    pool = amount - sum(cost(i, shares[i]) for i in range(n))

    def next_to_buy() -> int | None:
        for i in range(n):
            if prices[i] <= 0:
                continue
            new_cost = cost(i, shares[i] + 1)
            if new_cost <= cap and new_cost - cost(i, shares[i]) <= pool:
                return i
        return None

    while (i := next_to_buy()) is not None:
        pool -= cost(i, shares[i] + 1) - cost(i, shares[i])
        shares[i] += 1

    # The actual percents, in tenths of a percent, so that they add up to 100 with the leftover's.
    costs = [cost(i, shares[i]) for i in range(n)]
    spent = sum(costs, Decimal(0))
    leftover = amount - spent
    tenths = largest_remainder([float(part / amount) for part in [*costs, leftover]], 1000)
    lines = [
        AllocationLine(stocks[i], weights[i], prices[i], shares[i], costs[i], tenths[i] / 10)
        for i in range(n)
    ]
    return Allocation(lines, spent, leftover, tenths[n] / 10)


def largest_remainder(weights: Sequence[float], total: int) -> list[int]:
    """Splits total into whole units by weight, so that they add up to exactly total.

    Each weight gets its share rounded down. The units left over go to the largest remainders, and
    to the first one on a tie.
    """
    exact = [weight * total for weight in weights]
    # The small extra makes 249.9999999999 count as 250: that's float noise, not a real remainder.
    units = [math.floor(value + 1e-6) for value in exact]
    units_left = max(0, total - sum(units))

    # Remainders are compared to 6 decimals, so float noise can't break a tie. sorted() keeps the
    # original order of equal items, which gives a tie to the first.
    def remainder(i: int) -> int:
        return round((exact[i] - units[i]) * 1_000_000)

    for i in sorted(range(len(units)), key=remainder, reverse=True)[:units_left]:
        units[i] += 1
    return units


def _to_decimal(value: float) -> Decimal:
    """A float as Decimal with 15 significant digits, like C#'s (decimal)value.

    For a float with more digits than that, C# may round the 15th one the other way. That is far
    too small to change a cent.
    """
    return Decimal(f"{value:.15g}")


def _to_cents(value: Decimal) -> Decimal:
    """Rounded to 2 decimals, half away from zero (Python's round() would go half to even)."""
    return value.quantize(_CENT, ROUND_HALF_UP)
