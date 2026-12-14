using CyVault.Api.Stock.Domain;
using CyVault.Api.Stock.Domain.UseCases;
using CyVault.Api.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace CyVault.Api.Tests.Stock.Domain;

/// <summary>The nightly run with a fake data source, an in-memory store and a fake labeller.</summary>
public sealed class RunStockScoringTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 22, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly FakeStockDataSource source = new();
    private readonly InMemoryStockStore store = new();

    private static readonly StockListing Apple = new("AAPL", "Apple", "Information Technology");
    private static readonly StockListing Exxon = new("XOM", "ExxonMobil", "Energy");

    public RunStockScoringTests()
    {
        source.Prices["AAPL"] = 190;
        source.Metrics["AAPL"] = StockMetrics.None with { PeRatio = 30, Roe = 150, MarketCap = 2_900_000 };
        source.Prices["XOM"] = 110;
        source.Metrics["XOM"] = StockMetrics.None with { PeRatio = 14, Roe = 15, MarketCap = 450_000 };
    }

    private readonly FakeFxRateSource fx = new();

    private RunStockScoring Run(INewsLabeller labeller) =>
        new(source, store, labeller, fx, new ManualClock(Now), NullLogger<RunStockScoring>.Instance);

    private static StockHeadline Headline(long id, string text, double hoursAgo = 2) =>
        new(id, text, "Reuters", $"https://example.com/{id}", Now.AddHours(-hoursAgo));

    [Fact]
    public async Task Every_stock_is_scored_and_saved_for_today()
    {
        var summary = await Run(new FakeNewsLabeller()).RunAsync([Apple, Exxon], None);

        Assert.Equal(new StockScoringSummary(2, 0, 0, 0, 0, FxRatesSaved: true), summary);
        var apple = Assert.Single(store.Days, d => d.Ticker == "AAPL");
        Assert.Equal(Today, apple.Date);
        Assert.Equal("Apple", apple.Name);
        Assert.Equal("Information Technology", apple.Sector);
        Assert.Equal(190, apple.Metrics.Price);
        Assert.Equal(StockScoring.Neutral, apple.Score.News);
        Assert.Empty(source.ProfileCalls);
    }

    [Fact]
    public async Task Only_new_headlines_are_labelled_and_yesterdays_labels_are_reused()
    {
        await store.SaveNewsAsync(
            [new StockNewsItem("AAPL", 1, "Apple beats estimates", "Reuters", "u", Now.AddDays(-1), NewsLabels.Positive)], None);
        source.News["AAPL"] = [Headline(1, "Apple beats estimates", 24), Headline(2, "Apple misses on iPad")];
        var labeller = new FakeNewsLabeller();

        var summary = await Run(labeller).RunAsync([Apple, Exxon], None);

        var call = Assert.Single(labeller.Calls);
        Assert.Equal("AAPL", call.Ticker);
        Assert.Equal(["Apple misses on iPad"], call.Headlines);
        Assert.Equal(1, summary.HeadlinesLabelled);
        Assert.Equal(FakeNewsLabeller.TokensPerCall, summary.TokensUsed);
        Assert.Equal(NewsLabels.Negative, store.NewsItems.Single(n => n.Id == 2).Label);
        // Both headlines count towards today's score.
        Assert.Equal(2, store.Days.Single(d => d.Ticker == "AAPL").NewsCount);
    }

    [Fact]
    public async Task Without_a_model_new_headlines_are_not_stored_so_they_are_labelled_later()
    {
        source.News["AAPL"] = [Headline(2, "Apple misses on iPad")];

        var summary = await Run(new FakeNewsLabeller(configured: false)).RunAsync([Apple], None);

        Assert.Equal(1, summary.Scored);
        Assert.Equal(0, summary.HeadlinesLabelled);
        Assert.Empty(store.NewsItems);
    }

    [Fact]
    public async Task A_failed_labelling_still_scores_the_stock_on_stored_news()
    {
        source.News["AAPL"] = [Headline(2, "Apple misses on iPad")];

        var summary = await Run(new FakeNewsLabeller(fail: true)).RunAsync([Apple], None);

        Assert.Equal(1, summary.Scored);
        Assert.Empty(store.NewsItems);
        Assert.Equal(0, store.Days.Single().NewsCount);
    }

    [Fact]
    public async Task A_failing_or_unknown_stock_is_skipped_not_the_run()
    {
        source.Failing.Add("XOM");

        var summary = await Run(new FakeNewsLabeller()).RunAsync([Apple, Exxon, new StockListing("GONE", "Gone", "Energy")], None);

        Assert.Equal(1, summary.Scored);
        Assert.Equal(2, summary.Skipped);
        Assert.Equal(["AAPL"], store.Days.Select(d => d.Ticker));
    }

    [Fact]
    public async Task A_refused_key_stops_the_run_and_saves_nothing()
    {
        source.Unauthorized = true;

        var summary = await Run(new FakeNewsLabeller()).RunAsync([Apple, Exxon], None);

        Assert.True(summary.Aborted);
        Assert.Equal(0, summary.Scored);
        Assert.Empty(store.Days);
    }

    [Fact]
    public async Task The_profile_fills_a_missing_sector_and_market_cap()
    {
        source.Metrics["XOM"] = source.Metrics["XOM"] with { MarketCap = null };
        source.Profiles["XOM"] = new StockProfile("Exxon Mobil Corp", "Energy", 460_000);

        await Run(new FakeNewsLabeller()).RunAsync([Exxon with { Sector = "" }], None);

        var day = store.Days.Single();
        Assert.Equal("Energy", day.Sector);
        Assert.Equal(460_000, day.Metrics.MarketCap);
        Assert.Equal(["XOM"], source.ProfileCalls);
    }

    [Fact]
    public async Task Headlines_older_than_30_days_are_deleted_and_daily_rows_kept()
    {
        await store.SaveNewsAsync(
        [
            new StockNewsItem("AAPL", 1, "old", "s", "u", Now.AddDays(-31), NewsLabels.Neutral),
            new StockNewsItem("AAPL", 2, "recent", "s", "u", Now.AddDays(-29), NewsLabels.Neutral),
        ], None);
        await store.SaveDaysAsync([OldDay()], None);

        var summary = await Run(new FakeNewsLabeller()).RunAsync([Apple], None);

        Assert.Equal(1, summary.NewsDeleted);
        Assert.Equal([2L], store.NewsItems.Select(n => n.Id));
        Assert.Equal(2, store.Days.Count);
    }

    private static StockDay OldDay() => new(
        "AAPL", Today.AddDays(-90), "Apple", "Information Technology", StockMetrics.None, null, 0, new StockScore(50, 50, 50, 50, 50, 50));

    [Fact]
    public async Task The_exchange_rates_are_saved_after_the_stocks()
    {
        var summary = await Run(new FakeNewsLabeller()).RunAsync([Apple], None);

        Assert.True(summary.FxRatesSaved);
        Assert.Equal(1, fx.Calls);
        Assert.Same(fx.Rates, store.FxRates);
    }

    [Theory]
    [InlineData("rates")]
    [InlineData("http")]
    [InlineData("other")]
    public async Task A_failed_rates_fetch_keeps_the_old_rates_and_never_fails_the_run(string failure)
    {
        var yesterdays = new FxRates(Today.AddDays(-1), new Dictionary<string, double> { ["USD"] = 1.07 });
        store.FxRates = yesterdays;
        fx.Fail = failure switch
        {
            "rates" => new FxRateException("ECB down"),
            "http" => new HttpRequestException("ECB down"),
            _ => new InvalidOperationException("ECB down"),
        };

        var summary = await Run(new FakeNewsLabeller()).RunAsync([Apple, Exxon], None);

        Assert.Equal(new StockScoringSummary(2, 0, 0, 0, 0, FxRatesSaved: false), summary);
        Assert.Equal(2, store.Days.Count);
        Assert.Same(yesterdays, store.FxRates);
    }
}
