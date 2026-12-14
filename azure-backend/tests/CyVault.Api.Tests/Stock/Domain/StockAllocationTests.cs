using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Tests.Stock.Domain;

/// <summary>The illustrative allocation's rule: picking, score weights with the 25% cap, rounding, shares.</summary>
public sealed class StockAllocationTests
{
    private static readonly DateOnly Today = new(2026, 12, 14);

    private static StockDay Day(string ticker, double total, string sector, double? price = 100, DateOnly? date = null) =>
        new(ticker, date ?? Today, ticker + " Inc", sector, StockMetrics.None with { Price = price }, null, 0,
            new StockScore(50, 50, 50, 50, 50, total));

    [Fact]
    public void Picks_the_best_scores_with_at_most_two_per_sector()
    {
        StockDay[] latest =
        [
            Day("T1", 90, "Tech"), Day("T2", 89, "Tech"), Day("T3", 88, "Tech"),
            Day("H1", 80, "Health"), Day("H2", 70, "Health"), Day("H3", 69, "Health"),
            Day("E1", 60, "Energy"),
        ];

        var picked = StockAllocation.Pick(latest, 5);

        Assert.Equal(["T1", "T2", "H1", "H2", "E1"], picked.Select(p => p.Ticker));
    }

    [Fact]
    public void Picks_only_the_latest_day_and_stocks_with_a_price_and_fewer_when_the_rule_runs_out()
    {
        StockDay[] latest =
        [
            Day("A", 90, "Tech"), Day("B", 85, "Tech"), Day("C", 80, "Tech"),
            Day("OLD", 99, "Energy", date: Today.AddDays(-3)),
            Day("NOPRICE", 95, "Health", price: null),
            Day("D", 50, "Utilities"),
        ];

        var picked = StockAllocation.Pick(latest, 10);

        Assert.Equal(["A", "B", "D"], picked.Select(p => p.Ticker));
        Assert.Empty(StockAllocation.Pick([], 5));
    }

    [Fact]
    public void Weights_follow_the_scores_and_sum_to_one_when_no_cap_bites()
    {
        var weights = StockAllocation.Weights([20, 20, 20, 20, 20]);

        Assert.All(weights, w => Assert.Equal(0.2, w, 12));
        Assert.Equal(1, weights.Sum(), 12);
    }

    [Fact]
    public void A_weight_over_the_cap_is_held_at_25_percent_and_the_excess_goes_to_the_others_by_score()
    {
        // Raw: 60/100 = 0.6, then 10, 10, 10, 10 each 0.1.
        var weights = StockAllocation.Weights([60, 10, 10, 10, 10]);

        Assert.Equal(0.25, weights[0], 12);
        Assert.All(weights.Skip(1), w => Assert.Equal(0.1875, w, 12));
        Assert.Equal(1, weights.Sum(), 12);
    }

    [Fact]
    public void Redistribution_repeats_when_it_pushes_another_stock_over_the_cap()
    {
        // Raw 0.35, 0.24, 0.14, 0.14, 0.13: capping the first puts the second at 24/65 * 0.75 = 0.277, so it's capped next.
        var weights = StockAllocation.Weights([35, 24, 14, 14, 13]);

        Assert.Equal(0.25, weights[0], 12);
        Assert.Equal(0.25, weights[1], 12);
        Assert.Equal(14.0 / 41 * 0.5, weights[2], 12);
        Assert.Equal(13.0 / 41 * 0.5, weights[4], 12);
        Assert.Equal(1, weights.Sum(), 12);
    }

    [Fact]
    public void With_fewer_than_four_stocks_the_cap_is_one_over_n()
    {
        var three = StockAllocation.Weights([90, 50, 10]);

        Assert.All(three, w => Assert.Equal(1.0 / 3, w, 12));
        Assert.Equal([1.0], StockAllocation.Weights([70]));
    }

    [Fact]
    public void Percents_and_parts_add_up_exactly()
    {
        var weights = StockAllocation.Weights([1, 1, 1]);

        Assert.Equal(1000, StockAllocation.LargestRemainder(weights, 1000).Sum());
        Assert.Equal([334, 333, 333], StockAllocation.LargestRemainder(weights, 1000));
        Assert.Equal(200_000, StockAllocation.LargestRemainder(weights, 200_000).Sum());
    }

    [Fact]
    public void Each_part_buys_whole_shares_and_the_rest_is_leftover()
    {
        StockDay[] stocks = [Day("A", 50, "Tech", 300), Day("B", 50, "Health", 99.996), Day("C", 50, "Energy", 1000), Day("D", 50, "Utilities", 7)];

        var lines = StockAllocation.Allocate(stocks, 2000m, 1);

        Assert.All(lines, l => Assert.Equal(25, l.WeightPercent));
        Assert.All(lines, l => Assert.Equal(500m, l.Amount));
        // 500 / 300 = 1 share, 200 left; the price is rounded to cents first, 100.00: 5 shares, 0 left.
        Assert.Equal((1, 200m), (lines[0].Shares, lines[0].Leftover));
        Assert.Equal(100, lines[1].PriceUsd);
        Assert.Equal((5, 0m), (lines[1].Shares, lines[1].Leftover));
        Assert.Equal((0, 500m), (lines[2].Shares, lines[2].Leftover));
        Assert.Equal((71, 3m), (lines[3].Shares, lines[3].Leftover));
        Assert.Equal(2000m, lines.Sum(l => l.Amount));
        Assert.Equal(100, lines.Sum(l => l.WeightPercent), 9);
    }

    [Fact]
    public void Another_currency_converts_to_usd_for_the_shares_and_back_for_the_leftover()
    {
        // 1 EUR = 1.10 USD: 1000 EUR = 1100 USD = 11 shares at 100 USD, nothing left.
        var lines = StockAllocation.Allocate([Day("A", 50, "Tech", 100), Day("B", 50, "Health", 150)], 2000m, 1.1);

        Assert.Equal((11, 0m), (lines[0].Shares, lines[0].Leftover));
        // 1100 USD / 150 = 7 shares = 1050 USD = 954.545... EUR, so 45.45 EUR left.
        Assert.Equal((7, 45.45m), (lines[1].Shares, lines[1].Leftover));
    }

    [Fact]
    public void Odd_amounts_split_to_the_cent()
    {
        var lines = StockAllocation.Allocate([Day("A", 1, "Tech"), Day("B", 1, "Health"), Day("C", 1, "Energy")], 100m, 1);

        Assert.Equal([33.34m, 33.33m, 33.33m], lines.Select(l => l.Amount));
        Assert.Equal([33.4, 33.3, 33.3], lines.Select(l => l.WeightPercent));
    }
}
