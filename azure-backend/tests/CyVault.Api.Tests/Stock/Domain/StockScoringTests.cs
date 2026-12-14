using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Tests.Stock.Domain;

public sealed class StockScoringTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 22, 30, 0, TimeSpan.Zero);

    private static StockMetrics Metrics(
        double? pe = null, double? roe = null, double? debt = null, double? eps = null, double? revenue = null,
        double? r13 = null, double? r26 = null, double? r52 = null) =>
        StockMetrics.None with
        {
            PeRatio = pe, Roe = roe, DebtToEquity = debt, EpsGrowth = eps, RevenueGrowth = revenue,
            Return13Weeks = r13, Return26Weeks = r26, Return52Weeks = r52,
        };

    private static StockScoringInput Stock(string ticker, StockMetrics metrics, string sector = "Tech", params StockNewsItem[] news) =>
        new(ticker, sector, metrics, news);

    private static StockNewsItem News(string ticker, int label, double daysAgo, long id = 1) =>
        new(ticker, id, "headline", "src", "https://example.com", Now.AddDays(-daysAgo), label);

    [Fact]
    public void The_weights_add_up_to_one()
    {
        Assert.Equal(1.0, StockScoring.ValueWeight + StockScoring.QualityWeight + StockScoring.GrowthWeight
                          + StockScoring.MomentumWeight + StockScoring.NewsWeight, 10);
        Assert.Equal(7, StockScoring.NewsWindowDays);
    }

    [Fact]
    public void Percentile_rank_goes_from_0_for_the_worst_to_100_for_the_best()
    {
        var stocks = new[] { Stock("A", Metrics(roe: 5)), Stock("B", Metrics(roe: 10)), Stock("C", Metrics(roe: 20)) };

        var ranks = StockScoring.Rank(stocks, s => s.Metrics.Roe, higherIsBetter: true);

        Assert.Equal(0, ranks["A"]);
        Assert.Equal(50, ranks["B"]);
        Assert.Equal(100, ranks["C"]);
    }

    [Fact]
    public void Lower_is_better_reverses_the_rank()
    {
        var stocks = new[] { Stock("A", Metrics(debt: 0.5)), Stock("B", Metrics(debt: 2)) };

        var ranks = StockScoring.Rank(stocks, s => s.Metrics.DebtToEquity, higherIsBetter: false);

        Assert.Equal(100, ranks["A"]);
        Assert.Equal(0, ranks["B"]);
    }

    [Fact]
    public void Ties_share_their_average_rank_and_a_lone_stock_is_neutral()
    {
        var stocks = new[] { Stock("A", Metrics(roe: 1)), Stock("B", Metrics(roe: 5)), Stock("C", Metrics(roe: 5)), Stock("D", Metrics(roe: 9)) };

        var ranks = StockScoring.Rank(stocks, s => s.Metrics.Roe, higherIsBetter: true);
        var lone = StockScoring.Rank([Stock("A", Metrics(roe: 1))], s => s.Metrics.Roe, higherIsBetter: true);

        Assert.Equal(50, ranks["B"]);
        Assert.Equal(50, ranks["C"]);
        Assert.Equal(100, ranks["D"]);
        Assert.Equal(50, lone["A"]);
    }

    [Fact]
    public void Stocks_without_the_measure_are_left_out_of_the_ranking()
    {
        var stocks = new[] { Stock("A", Metrics(roe: 1)), Stock("B", Metrics()), Stock("C", Metrics(roe: 3)) };

        var ranks = StockScoring.Rank(stocks, s => s.Metrics.Roe, higherIsBetter: true);

        Assert.Equal(2, ranks.Count);
        Assert.Equal(100, ranks["C"]);
    }

    [Fact]
    public void Value_compares_pe_to_the_sector_median_so_a_cheap_stock_in_a_dear_sector_wins()
    {
        // Tech median 40, energy median 10. T1 at 30 is 0.75 of its median; E1 at 12 is 1.2 of its.
        var stocks = new[]
        {
            Stock("T1", Metrics(pe: 30), "Tech"), Stock("T2", Metrics(pe: 50), "Tech"),
            Stock("E1", Metrics(pe: 12), "Energy"), Stock("E2", Metrics(pe: 8), "Energy"),
        };

        var scores = StockScoring.Score(stocks, Now);

        Assert.True(scores["T1"].Score.Value > scores["E1"].Score.Value);
        // Ratios: E2 0.8, T1 0.75 -> T1 best, then E2, then E1 1.2, then T2 1.25.
        Assert.Equal(100, scores["T1"].Score.Value);
        Assert.Equal(0, scores["T2"].Score.Value);
    }

    [Fact]
    public void A_missing_or_negative_pe_scores_neutral_value()
    {
        var stocks = new[] { Stock("A", Metrics(pe: 10)), Stock("B", Metrics(pe: 20)), Stock("L", Metrics(pe: -5)), Stock("N", Metrics()) };

        var scores = StockScoring.Score(stocks, Now);

        Assert.Equal(StockScoring.Neutral, scores["L"].Score.Value);
        Assert.Equal(StockScoring.Neutral, scores["N"].Score.Value);
        Assert.Equal(100, scores["A"].Score.Value);
    }

    [Fact]
    public void Quality_averages_roe_and_debt_and_skips_a_negative_debt_ratio()
    {
        var stocks = new[]
        {
            Stock("A", Metrics(roe: 30, debt: 0.2)), // ROE ties C at 75, best debt 100
            Stock("B", Metrics(roe: 10, debt: 2)),   // worst on both: 0
            Stock("C", Metrics(roe: 30, debt: -3)),  // ROE 75, negative debt ignored
        };

        var scores = StockScoring.Score(stocks, Now);

        Assert.Equal(87.5, scores["A"].Score.Quality);
        Assert.Equal(0, scores["B"].Score.Quality);
        Assert.Equal(75, scores["C"].Score.Quality);
    }

    [Fact]
    public void A_stock_with_no_data_at_all_is_neutral_everywhere()
    {
        var stocks = new[] { Stock("A", Metrics(roe: 1, eps: 1, r13: 1)), Stock("B", Metrics(roe: 2, eps: 2, r13: 2)), Stock("Z", Metrics()) };

        var z = StockScoring.Score(stocks, Now)["Z"];

        Assert.Equal(new StockScore(50, 50, 50, 50, 50, 50), z.Score);
        Assert.Null(z.NewsSentiment);
        Assert.Equal(0, z.NewsCount);
    }

    [Fact]
    public void Momentum_averages_the_three_returns()
    {
        var stocks = new[]
        {
            Stock("A", Metrics(r13: 10, r26: -5, r52: 30)),
            Stock("B", Metrics(r13: -10, r26: 5, r52: 20)),
        };

        var scores = StockScoring.Score(stocks, Now);

        // A wins two of three: (100 + 0 + 100) / 3.
        Assert.Equal(66.67, scores["A"].Score.Momentum);
        Assert.Equal(33.33, scores["B"].Score.Momentum);
    }

    [Fact]
    public void The_total_is_the_weighted_sum_of_the_sub_scores()
    {
        Assert.Equal(0.25 * 80 + 0.25 * 60 + 0.20 * 40 + 0.15 * 20 + 0.15 * 100, StockScoring.Total(80, 60, 40, 20, 100), 10);

        var stocks = new[] { Stock("A", Metrics(pe: 10, roe: 30, eps: 5, r13: 5)), Stock("B", Metrics(pe: 20, roe: 10, eps: 10, r13: 1)) };
        var a = StockScoring.Score(stocks, Now)["A"].Score;

        // A: value 100, quality 100, growth 0, momentum 100, news 50 (none).
        Assert.Equal(25 + 25 + 0 + 15 + 7.5, a.Total, 10);
    }

    [Fact]
    public void A_headline_weighs_one_today_and_falls_linearly_to_0_3_at_seven_days()
    {
        Assert.Equal(1.0, StockScoring.HeadlineWeight(TimeSpan.Zero));
        Assert.Equal(0.65, StockScoring.HeadlineWeight(TimeSpan.FromDays(3.5))!.Value, 10);
        Assert.Equal(0.3, StockScoring.HeadlineWeight(TimeSpan.FromDays(7))!.Value, 10);
        Assert.Null(StockScoring.HeadlineWeight(TimeSpan.FromDays(7.01)));
        Assert.Equal(1.0, StockScoring.HeadlineWeight(TimeSpan.FromHours(-2)));
    }

    [Fact]
    public void News_sentiment_weights_newer_headlines_more_and_ignores_old_ones()
    {
        var news = new[]
        {
            News("A", NewsLabels.Positive, 0, 1),  // weight 1.0
            News("A", NewsLabels.Negative, 7, 2),  // weight 0.3
            News("A", NewsLabels.Negative, 10, 3), // outside the window
        };

        var (average, count) = StockScoring.NewsSentiment(news, Now);

        Assert.Equal((1.0 - 0.3) / 1.3, average!.Value, 10);
        Assert.Equal(2, count);
    }

    [Fact]
    public void No_news_scores_neutral_and_good_news_beats_bad_news()
    {
        var stocks = new[]
        {
            Stock("GOOD", Metrics(), "Tech", News("GOOD", NewsLabels.Positive, 1)),
            Stock("BAD", Metrics(), "Tech", News("BAD", NewsLabels.Negative, 1)),
            Stock("QUIET", Metrics(), "Tech"),
            Stock("STALE", Metrics(), "Tech", News("STALE", NewsLabels.Positive, 9)),
        };

        var scores = StockScoring.Score(stocks, Now);

        Assert.Equal(100, scores["GOOD"].Score.News);
        Assert.Equal(0, scores["BAD"].Score.News);
        Assert.Equal(StockScoring.Neutral, scores["QUIET"].Score.News);
        Assert.Equal(StockScoring.Neutral, scores["STALE"].Score.News);
        Assert.Equal(1, scores["GOOD"].NewsCount);
        Assert.Equal(-1, scores["BAD"].NewsSentiment);
    }

    [Fact]
    public void An_empty_universe_scores_nothing()
    {
        Assert.Empty(StockScoring.Score([], Now));
    }
}
