using Azure.Data.Tables;
using CyVault.Api.Stock.Data;
using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Tests.Stock.Data;

/// <summary>
/// Runs against Azurite, the local Table Storage emulator: start it before the tests
/// (`azurite-table`), or point AZURITE_TABLES at another Table endpoint's connection string.
/// Each test gets its own tables.
/// </summary>
[Trait("Category", "Azurite")]
public sealed class TableStockStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 22, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 14);
    private static readonly CancellationToken None = CancellationToken.None;

    private static string Connection => Environment.GetEnvironmentVariable("AZURITE_TABLES") ?? "UseDevelopmentStorage=true";

    private readonly TableClient daily = new(Connection, "stockdaily" + Guid.NewGuid().ToString("N")[..12]);
    private readonly TableClient news = new(Connection, "stocknews" + Guid.NewGuid().ToString("N")[..12]);
    private readonly TableStockStore store;

    public TableStockStoreTests() => store = new TableStockStore(new StockTables(daily, news));

    public async Task InitializeAsync()
    {
        await daily.CreateIfNotExistsAsync();
        await news.CreateIfNotExistsAsync();
    }

    public async Task DisposeAsync()
    {
        await daily.DeleteAsync();
        await news.DeleteAsync();
    }

    private static StockNewsItem News(string ticker, long id, double daysAgo, int label = NewsLabels.Positive) =>
        new(ticker, id, $"headline {id}", "Reuters", $"https://example.com/{id}", Now.AddDays(-daysAgo), label);

    [Fact]
    public async Task A_day_reads_back_as_saved_with_missing_measures_still_missing()
    {
        var day = new StockDay(
            "BRK.B", Today, "Berkshire Hathaway", "Financials",
            new StockMetrics(512.3, 13.2, null, 0.21, -4.5, 7.1, 3.3, null, 22.8, 1_100_000),
            0.42, 5,
            new StockScore(71.5, 60, 33.33, 80.25, 90, 65.1));

        await store.SaveDaysAsync([day], None);

        Assert.Equal(day, await store.GetDayAsync("BRK.B", Today, None));
        Assert.Null(await store.GetDayAsync("BRK.B", Today.AddDays(-1), None));
        var row = await daily.GetEntityAsync<TableEntity>("BRK.B", "2026-12-14");
        Assert.False(row.Value.ContainsKey("Roe"));
    }

    [Fact]
    public async Task Saving_the_same_day_again_replaces_it()
    {
        var day = new StockDay("AAPL", Today, "Apple", "Information Technology", StockMetrics.None with { Price = 1 }, null, 0,
            new StockScore(50, 50, 50, 50, 50, 50));

        await store.SaveDaysAsync([day], None);
        await store.SaveDaysAsync([day with { Metrics = StockMetrics.None with { Price = 2 } }], None);

        Assert.Equal(2, (await store.GetDayAsync("AAPL", Today, None))!.Metrics.Price);
    }

    [Fact]
    public async Task Each_stocks_latest_row_reads_back_from_one_partition()
    {
        StockDay Row(string ticker, DateOnly date, double total) => new(
            ticker, date, ticker + " Inc", "Energy", StockMetrics.None with { Price = total, PeRatio = 12.5 }, null, 0,
            new StockScore(50, 50, 50, 50, 50, total));
        // 150 stocks: more than one batch in the latest partition.
        var yesterday = Enumerable.Range(1, 150).Select(i => Row($"T{i:000}", Today.AddDays(-1), i)).ToList();
        await store.SaveDaysAsync(yesterday, None);
        // Today T001 was skipped, so it keeps yesterday's row.
        await store.SaveDaysAsync(yesterday.Skip(1).Select(d => d with { Date = Today, Score = d.Score with { Total = 99 } }).ToList(), None);

        var latest = await store.ListLatestAsync(None);

        Assert.Equal(150, latest.Count);
        Assert.Equal(Today.AddDays(-1), latest.Single(d => d.Ticker == "T001").Date);
        Assert.All(latest.Where(d => d.Ticker != "T001"), d => Assert.Equal((Today, 99.0), (d.Date, d.Score.Total)));
        Assert.Equal(Row("T002", Today, 2) with { Score = new StockScore(50, 50, 50, 50, 50, 99) }, await store.GetLatestAsync("T002", None));
        Assert.Null(await store.GetLatestAsync("ZZZ", None));
        // The dated rows are still there, and the latest copies don't show up as a ticker's history.
        Assert.Equal(1.0, (await store.GetDayAsync("T001", Today.AddDays(-1), None))!.Score.Total);
        Assert.Null(await store.GetDayAsync("~latest", Today, None));
    }

    [Fact]
    public async Task News_reads_back_by_ticker_from_a_date_and_saving_again_adds_no_row()
    {
        await store.SaveNewsAsync([News("AAPL", 1, 1), News("AAPL", 2, 10, NewsLabels.Negative), News("XOM", 3, 1)], None);
        await store.SaveNewsAsync([News("AAPL", 1, 1)], None);

        var recent = await store.ListNewsAsync("AAPL", Today.AddDays(-7), None);
        var all = await store.ListNewsAsync("AAPL", Today.AddDays(-30), None);

        Assert.Equal([News("AAPL", 1, 1)], recent);
        Assert.Equal([1L, 2L], all.Select(n => n.Id).Order());
        Assert.Equal(NewsLabels.Negative, all.Single(n => n.Id == 2).Label);
        var key = (await news.GetEntityAsync<TableEntity>("AAPL", "2026-12-13_1")).Value;
        Assert.Equal("headline 1", key.GetString("Headline"));
    }

    [Fact]
    public async Task More_than_one_batch_of_headlines_is_saved()
    {
        var many = Enumerable.Range(1, 150).Select(i => News("AAPL", i, 2)).ToList();

        await store.SaveNewsAsync(many, None);

        Assert.Equal(150, (await store.ListNewsAsync("AAPL", Today.AddDays(-7), None)).Count);
    }

    [Fact]
    public async Task Old_headlines_are_deleted_in_every_partition()
    {
        await store.SaveNewsAsync([News("AAPL", 1, 31), News("AAPL", 2, 29), News("XOM", 3, 45), News("XOM", 4, 1)], None);

        var deleted = await store.DeleteNewsBeforeAsync(Today.AddDays(-30), None);

        Assert.Equal(2, deleted);
        Assert.Equal([2L], (await store.ListNewsAsync("AAPL", Today.AddDays(-60), None)).Select(n => n.Id));
        Assert.Equal([4L], (await store.ListNewsAsync("XOM", Today.AddDays(-60), None)).Select(n => n.Id));
        Assert.Equal(0, await store.DeleteNewsBeforeAsync(Today.AddDays(-30), None));
    }

    [Fact]
    public async Task The_exchange_rates_read_back_replace_the_old_ones_and_stay_out_of_the_latest_rows()
    {
        Assert.Null(await store.GetFxRatesAsync(None));
        await store.SaveDaysAsync([new StockDay("AAPL", Today, "Apple", "Information Technology", StockMetrics.None, null, 0,
            new StockScore(50, 50, 50, 50, 50, 50))], None);

        await store.SaveFxRatesAsync(new FxRates(Today.AddDays(-1), new Dictionary<string, double> { ["USD"] = 1.07 }), None);
        await store.SaveFxRatesAsync(new FxRates(Today, new Dictionary<string, double> { ["USD"] = 1.0812, ["GBP"] = 0.8321 }), None);

        var rates = await store.GetFxRatesAsync(None);
        Assert.Equal(Today, rates!.Date);
        Assert.Equal(new Dictionary<string, double> { ["GBP"] = 0.8321, ["USD"] = 1.0812 }, rates.PerEuro);
        Assert.Equal(["AAPL"], (await store.ListLatestAsync(None)).Select(d => d.Ticker));
    }
}
