using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Tests.Stock.Domain;

/// <summary>The illustrative allocation's rule: picking, score weights with the 25% cap, whole shares, re-spent leftovers, replacements.</summary>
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
    public void Each_part_buys_whole_shares_and_no_share_goes_over_the_cap()
    {
        StockDay[] stocks = [Day("A", 50, "Tech", 300), Day("B", 50, "Health", 99.996), Day("C", 50, "Energy", 1000), Day("D", 50, "Utilities", 7)];

        var allocation = StockAllocation.Allocate(stocks, 2000m, 1);
        var lines = allocation.Lines;

        // Parts of 500 (the cap): A 1 share, B 5 at 100.00 (the price is rounded to cents first), C none, D 71.
        // The 703 pooled leftover buys nothing more: one more share of any would go over 500.
        Assert.Equal(100, lines[1].PriceUsd);
        Assert.Equal([1, 5, 0, 71], lines.Select(l => l.Shares));
        Assert.Equal([300m, 500m, 0m, 497m], lines.Select(l => l.Cost));
        Assert.Equal((1297m, 703m), (allocation.Spent, allocation.Leftover));
        Assert.Equal([15, 25, 0, 24.9], lines.Select(l => l.Percent));
        Assert.Equal(35.1, allocation.LeftoverPercent);
    }

    [Fact]
    public void Leftovers_are_pooled_and_respent_best_score_first_within_the_cap()
    {
        // Equal scores, so parts of 400 and the order as given; the cap is 25% = 500.
        StockDay[] stocks =
        [
            Day("A", 50, "Tech", 300), Day("B", 50, "Health", 150), Day("C", 50, "Energy", 120),
            Day("D", 50, "Utilities", 90), Day("E", 50, "Materials", 70),
        ];

        var allocation = StockAllocation.Allocate(stocks, 2000m, 1);

        // Floors: 1, 2, 3, 4, 5 shares = 1670, 330 pooled. A's 2nd share (600) is over the cap; B's 3rd (450)
        // fits, then C's 4th (480); D's 5th (90) and E's 6th (70) don't fit the 60 left.
        Assert.Equal([1, 3, 4, 4, 5], allocation.Lines.Select(l => l.Shares));
        Assert.Equal([300m, 450m, 480m, 360m, 350m], allocation.Lines.Select(l => l.Cost));
        Assert.All(allocation.Lines, l => Assert.True(l.Cost <= 500m));
        Assert.Equal((1940m, 60m), (allocation.Spent, allocation.Leftover));
        Assert.Equal([15, 22.5, 24, 18, 17.5], allocation.Lines.Select(l => l.Percent));
        Assert.Equal(3, allocation.LeftoverPercent);
    }

    [Fact]
    public void A_stock_priced_above_its_part_is_dropped_and_the_next_eligible_stock_takes_its_place()
    {
        // 2000 USD: A's part is 500 (the cap) but one share costs 800, so A is replaced by F.
        StockDay[] latest =
        [
            Day("A", 90, "Tech", 800), Day("B", 80, "Health", 150), Day("C", 70, "Energy", 120),
            Day("D", 60, "Utilities", 60), Day("E", 50, "Materials", 45), Day("F", 40, "Industrials", 30),
        ];

        var allocation = StockAllocation.Illustrate(latest, 5, 2000m, 1);

        Assert.Equal(["A"], allocation.Dropped.Select(d => d.Ticker));
        Assert.Equal(["B", "C", "D", "E", "F"], allocation.Lines.Select(l => l.Stock.Ticker));
        // Parts 500, 477.27, 409.09, 340.91, 272.73 buy 3, 3, 6, 7, 9 shares (1755); the 245 pooled
        // buys C's 4th share, then D's 7th and 8th; 5 is left.
        Assert.Equal([3, 4, 8, 7, 9], allocation.Lines.Select(l => l.Shares));
        Assert.Equal([450m, 480m, 480m, 315m, 270m], allocation.Lines.Select(l => l.Cost));
        Assert.Equal((1995m, 5m), (allocation.Spent, allocation.Leftover));
        Assert.Equal([22.5, 24, 24, 15.8, 13.5], allocation.Lines.Select(l => l.Percent));
        Assert.Equal(0.2, allocation.LeftoverPercent);
        Assert.Equal(100, allocation.Lines.Sum(l => l.Percent) + allocation.LeftoverPercent, 9);
    }

    [Fact]
    public void A_replacement_follows_the_per_sector_rule()
    {
        // T1 is too dear for its part; the next eligible is T3 (Tech's second slot frees up), not E2 below it.
        StockDay[] latest =
        [
            Day("T1", 90, "Tech", 5000), Day("T2", 85, "Tech", 10), Day("T3", 80, "Tech", 10),
            Day("H1", 70, "Health", 10), Day("E1", 60, "Energy", 10), Day("E2", 55, "Energy", 10), Day("U1", 50, "Utilities", 10),
        ];

        var allocation = StockAllocation.Illustrate(latest, 5, 1000m, 1);

        Assert.Equal(["T1"], allocation.Dropped.Select(d => d.Ticker));
        Assert.Equal(["T2", "T3", "H1", "E1", "E2"], allocation.Lines.Select(l => l.Stock.Ticker));
        Assert.All(allocation.Lines, l => Assert.True(l.Shares >= 1));
    }

    [Fact]
    public void An_amount_below_every_price_buys_nothing()
    {
        StockDay[] latest = [Day("A", 90, "Tech", 120), Day("B", 80, "Health", 150), Day("C", 70, "Energy", 101)];

        var allocation = StockAllocation.Illustrate(latest, 5, 100m, 1);

        Assert.Empty(allocation.Lines);
        Assert.Equal(["A", "B", "C"], allocation.Dropped.Select(d => d.Ticker));
        Assert.Equal((0m, 100m, 100.0), (allocation.Spent, allocation.Leftover, allocation.LeftoverPercent));
        Assert.Empty(StockAllocation.Illustrate([], 5, 100m, 1).Lines);
    }

    [Fact]
    public void Another_currency_converts_to_usd_for_the_shares_and_back_for_the_costs()
    {
        // 1 EUR = 1.10 USD, two stocks so the cap is 50% = 1000 EUR. A: 1100 USD = 11 shares at 100,
        // costing 1000.00 EUR. B: 7 shares at 150 = 1050 USD = 954.55 EUR. One more of either is over the cap.
        var allocation = StockAllocation.Allocate([Day("A", 50, "Tech", 100), Day("B", 50, "Health", 150)], 2000m, 1.1);

        Assert.Equal([11, 7], allocation.Lines.Select(l => l.Shares));
        Assert.Equal([1000m, 954.55m], allocation.Lines.Select(l => l.Cost));
        Assert.Equal((1954.55m, 45.45m), (allocation.Spent, allocation.Leftover));
        Assert.Equal([50, 47.7], allocation.Lines.Select(l => l.Percent));
        Assert.Equal(2.3, allocation.LeftoverPercent);
    }

    [Theory]
    [InlineData(100, 1.0)]
    [InlineData(1234.56, 1.0812)]
    [InlineData(2000, 1.5625)]
    [InlineData(99999.99, 0.0067)]
    public void Costs_and_leftover_add_up_to_the_amount_and_percents_to_100(double amountValue, double usdPerUnit)
    {
        var amount = (decimal)amountValue;
        StockDay[] latest =
        [
            Day("A", 90, "Tech", 181.75), Day("B", 80, "Health", 905.6), Day("C", 70, "Energy", 117.8),
            Day("D", 60, "Utilities", 70.2), Day("E", 50, "Materials", 33.33), Day("F", 40, "Industrials", 12.5),
        ];

        var allocation = StockAllocation.Illustrate(latest, 5, amount, usdPerUnit);

        Assert.Equal(amount, allocation.Spent + allocation.Leftover);
        Assert.Equal(allocation.Spent, allocation.Lines.Sum(l => l.Cost));
        Assert.True(allocation.Leftover >= 0);
        Assert.All(allocation.Lines, l => Assert.True(l.Shares >= 1));
        var cap = amount * (decimal)Math.Max(StockAllocation.MaxWeight, 1.0 / allocation.Lines.Count);
        Assert.All(allocation.Lines, l => Assert.True(l.Cost <= cap, $"{l.Stock.Ticker} costs {l.Cost}, over {cap}"));
        Assert.Equal(100, allocation.Lines.Sum(l => l.Percent) + allocation.LeftoverPercent, 9);
    }
}
