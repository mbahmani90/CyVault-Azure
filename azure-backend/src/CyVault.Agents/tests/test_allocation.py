"""The allocation rule: the C# StockAllocationTests with the same numbers."""

from datetime import timedelta
from decimal import Decimal

import pytest

from fakes import TODAY, priced
from stock.domain.allocation import (
    MAX_WEIGHT,
    Allocation,
    allocate,
    illustrate,
    largest_remainder,
    pick,
    weights_for,
)


def tickers(allocation: Allocation) -> list[str]:
    return [line.stock.ticker for line in allocation.lines]


def shares(allocation: Allocation) -> list[int]:
    return [line.shares for line in allocation.lines]


def costs(allocation: Allocation) -> list[Decimal]:
    return [line.cost for line in allocation.lines]


def percents(allocation: Allocation) -> list[float]:
    return [line.percent for line in allocation.lines]


def test_picks_the_best_scores_with_at_most_two_per_sector() -> None:
    latest = [
        priced("T1", 90, "Tech"), priced("T2", 89, "Tech"), priced("T3", 88, "Tech"),
        priced("H1", 80, "Health"), priced("H2", 70, "Health"), priced("H3", 69, "Health"),
        priced("E1", 60, "Energy"),
    ]
    assert [stock.ticker for stock in pick(latest, 5)] == ["T1", "T2", "H1", "H2", "E1"]


def test_picks_only_the_latest_day_and_stocks_with_a_price() -> None:
    latest = [
        priced("A", 90, "Tech"), priced("B", 85, "Tech"), priced("C", 80, "Tech"),
        priced("OLD", 99, "Energy", day=TODAY - timedelta(days=3)),
        priced("NOPRICE", 95, "Health", price=None),
        priced("D", 50, "Utilities"),
    ]
    assert [stock.ticker for stock in pick(latest, 10)] == ["A", "B", "D"]
    assert pick([], 5) == []


def test_equal_scores_are_ordered_by_ticker_with_upper_case_plain_order() -> None:
    latest = [priced("BRK.B", 50, "X"), priced("BRKA", 50, "Y"), priced("AB", 50, "Z")]
    assert [stock.ticker for stock in pick(latest, 3)] == ["AB", "BRK.B", "BRKA"]


def test_weights_follow_the_scores_when_no_cap_bites() -> None:
    assert weights_for([20, 20, 20, 20, 20]) == pytest.approx([0.2] * 5, abs=1e-12)


def test_the_excess_over_the_cap_goes_to_the_others_by_score() -> None:
    assert weights_for([60, 10, 10, 10, 10]) == pytest.approx([0.25] + [0.1875] * 4, abs=1e-12)


def test_the_cap_is_applied_again_when_it_pushes_another_stock_over() -> None:
    weights = weights_for([35, 24, 14, 14, 13])
    expected = [0.25, 0.25, 14 / 41 * 0.5, 14 / 41 * 0.5, 13 / 41 * 0.5]
    assert weights == pytest.approx(expected, abs=1e-12)


def test_with_fewer_than_four_stocks_the_cap_is_one_over_n() -> None:
    assert weights_for([90, 50, 10]) == pytest.approx([1 / 3] * 3, abs=1e-12)
    assert weights_for([70]) == [1.0]


def test_largest_remainder_adds_up_exactly_and_a_tie_goes_to_the_first() -> None:
    weights = weights_for([1, 1, 1])
    assert largest_remainder(weights, 1000) == [334, 333, 333]
    assert sum(largest_remainder(weights, 200_000)) == 200_000


def test_each_part_buys_whole_shares_and_no_share_goes_over_the_cap() -> None:
    stocks = [
        priced("A", 50, "Tech", 300), priced("B", 50, "Health", 99.996),
        priced("C", 50, "Energy", 1000), priced("D", 50, "Utilities", 7),
    ]
    result = allocate(stocks, Decimal(2000), 1)

    assert result.lines[1].price_usd == 100
    assert shares(result) == [1, 5, 0, 71]
    assert costs(result) == [300, 500, 0, 497]
    assert (result.spent, result.leftover) == (1297, 703)
    assert percents(result) == [15, 25, 0, 24.9]
    assert result.leftover_percent == 35.1


def test_leftovers_are_spent_best_score_first_within_the_cap() -> None:
    stocks = [
        priced("A", 50, "Tech", 300), priced("B", 50, "Health", 150), priced("C", 50, "Energy", 120),
        priced("D", 50, "Utilities", 90), priced("E", 50, "Materials", 70),
    ]
    result = allocate(stocks, Decimal(2000), 1)

    assert shares(result) == [1, 3, 4, 4, 5]
    assert costs(result) == [300, 450, 480, 360, 350]
    assert (result.spent, result.leftover) == (1940, 60)
    assert percents(result) == [15, 22.5, 24, 18, 17.5]
    assert result.leftover_percent == 3


def test_a_stock_priced_above_its_part_is_replaced_by_the_next_one() -> None:
    latest = [
        priced("A", 90, "Tech", 800), priced("B", 80, "Health", 150), priced("C", 70, "Energy", 120),
        priced("D", 60, "Utilities", 60), priced("E", 50, "Materials", 45), priced("F", 40, "Industrials", 30),
    ]
    result = illustrate(latest, 5, Decimal(2000), 1)

    assert [stock.ticker for stock in result.dropped] == ["A"]
    assert tickers(result) == ["B", "C", "D", "E", "F"]
    assert shares(result) == [3, 4, 8, 7, 9]
    assert costs(result) == [450, 480, 480, 315, 270]
    assert (result.spent, result.leftover) == (1995, 5)
    assert percents(result) == [22.5, 24, 24, 15.8, 13.5]
    assert result.leftover_percent == 0.2


def test_a_replacement_follows_the_per_sector_rule() -> None:
    latest = [
        priced("T1", 90, "Tech", 5000), priced("T2", 85, "Tech", 10), priced("T3", 80, "Tech", 10),
        priced("H1", 70, "Health", 10), priced("E1", 60, "Energy", 10), priced("E2", 55, "Energy", 10),
        priced("U1", 50, "Utilities", 10),
    ]
    result = illustrate(latest, 5, Decimal(1000), 1)

    assert [stock.ticker for stock in result.dropped] == ["T1"]
    assert tickers(result) == ["T2", "T3", "H1", "E1", "E2"]
    assert min(shares(result)) >= 1


def test_an_amount_below_every_price_buys_nothing() -> None:
    latest = [priced("A", 90, "Tech", 120), priced("B", 80, "Health", 150), priced("C", 70, "Energy", 101)]
    result = illustrate(latest, 5, Decimal(100), 1)

    assert result.lines == []
    assert [stock.ticker for stock in result.dropped] == ["A", "B", "C"]
    assert (result.spent, result.leftover, result.leftover_percent) == (0, 100, 100)
    assert illustrate([], 5, Decimal(100), 1).lines == []


def test_another_currency_converts_to_usd_for_the_shares_and_back_for_the_costs() -> None:
    result = allocate([priced("A", 50, "Tech", 100), priced("B", 50, "Health", 150)], Decimal(2000), 1.1)

    assert shares(result) == [11, 7]
    assert costs(result) == [1000, Decimal("954.55")]
    assert (result.spent, result.leftover) == (Decimal("1954.55"), Decimal("45.45"))
    assert percents(result) == [50, 47.7]
    assert result.leftover_percent == 2.3


@pytest.mark.parametrize(
    ("amount", "usd_per_unit"),
    [("100", 1.0), ("1234.56", 1.0812), ("2000", 1.5625), ("99999.99", 0.0067)],
)
def test_costs_and_percents_add_up(amount: str, usd_per_unit: float) -> None:
    latest = [
        priced("A", 90, "Tech", 181.75), priced("B", 80, "Health", 905.6), priced("C", 70, "Energy", 117.8),
        priced("D", 60, "Utilities", 70.2), priced("E", 50, "Materials", 33.33), priced("F", 40, "Industrials", 12.5),
    ]
    total = Decimal(amount)
    result = illustrate(latest, 5, total, usd_per_unit)

    assert result.spent + result.leftover == total
    assert result.spent == sum(costs(result))
    assert result.leftover >= 0
    assert all(count >= 1 for count in shares(result))
    if result.lines:
        cap = total * Decimal(max(MAX_WEIGHT, 1 / len(result.lines)))
        assert all(cost <= cap for cost in costs(result))
    assert sum(percents(result)) + result.leftover_percent == pytest.approx(100, abs=1e-9)
