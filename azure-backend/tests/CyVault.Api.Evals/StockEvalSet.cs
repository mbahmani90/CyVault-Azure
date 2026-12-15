using System.Globalization;
using System.Text.Json;
using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Evals;

/// <summary>evals/stock.json: the seeded stock rows and headlines, the fixed date and the stock agent's cases.</summary>
public sealed class StockEvalSet
{
    public const string Kind = "stock";

    private static readonly Lazy<StockEvalSet> StockSet = new(Load);

    public static StockEvalSet Stock => StockSet.Value;

    public required DateOnly Today { get; init; }
    public required IReadOnlyList<StockDay> Days { get; init; }
    public required IReadOnlyList<StockNewsItem> News { get; init; }

    /// <summary>The seeded ECB rates (fxRates in the file); null when the file has none.</summary>
    public FxRates? FxRates { get; init; }
    public required IReadOnlyDictionary<string, StockEvalCase> Cases { get; init; }

    /// <summary>The case IDs, in file order, one test each.</summary>
    public TheoryData<string> CaseIds() => new(Cases.Keys);

    private static StockEvalSet Load()
    {
        var path = Path.Combine(EvalSet.EvalsFolder(), $"{Kind}.json");
        var file = JsonSerializer.Deserialize<StockFile>(File.ReadAllText(path), EvalSet.Json)
            ?? throw new InvalidDataException($"{path} is empty.");

        var days = file.Stocks.Select(s => new StockDay(
                s.Ticker,
                Date(s.Date),
                s.Name,
                s.Sector,
                new StockMetrics(
                    s.Price, s.Pe, s.Roe, s.DebtToEquity, s.EpsGrowth, s.RevenueGrowth,
                    s.Return13Weeks, s.Return26Weeks, s.Return52Weeks, s.MarketCap),
                s.NewsSentiment,
                s.NewsCount,
                new StockScore(s.Scores.Value, s.Scores.Quality, s.Scores.Growth, s.Scores.Momentum, s.Scores.News, s.Scores.Total)))
            .ToList();

        var news = file.News.Select(n => new StockNewsItem(
                n.Ticker, n.Id, n.Headline, n.Source, $"https://example.com/news/{n.Id}",
                new DateTimeOffset(Date(n.Published), new TimeOnly(14, 0), TimeSpan.Zero), n.Label))
            .ToList();

        var cases = file.Cases.ToDictionary(
            raw => raw.GetProperty("id").GetString()!,
            raw => raw.Deserialize<StockEvalCase>(EvalSet.Json)! with { Raw = raw.Clone() });

        var fxRates = file.FxRates is { } fx ? new FxRates(Date(fx.Date), fx.Rates) : null;

        return new StockEvalSet { Today = Date(file.Today), Days = days, News = news, FxRates = fxRates, Cases = cases };
    }

    private static DateOnly Date(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed record StockFile(string Today, List<SeedStock> Stocks, List<SeedNews> News, SeedFxRates? FxRates, List<JsonElement> Cases);

    private sealed record SeedFxRates(string Date, Dictionary<string, double> Rates);

    private sealed record SeedStock(
        string Ticker, string Name, string Sector, string Date,
        double? Price, double? Pe, double? Roe, double? DebtToEquity, double? EpsGrowth, double? RevenueGrowth,
        double? Return13Weeks, double? Return26Weeks, double? Return52Weeks, double? MarketCap,
        double? NewsSentiment, int NewsCount, SeedScores Scores);

    private sealed record SeedScores(double Value, double Quality, double Growth, double Momentum, double News, double Total);

    private sealed record SeedNews(string Ticker, long Id, string Headline, string Source, string Published, int Label);
}

/// <summary>
/// One stock agent case: what the exact checks look for (see the notes in evals/stock.json).
/// <see cref="Raw"/> is the case as written, copied into the results for a scorer.
/// </summary>
public sealed record StockEvalCase(
    string Id,
    string Question,
    string ExpectedBehavior,
    IReadOnlyList<string>? Tools,
    bool NoTools,
    IReadOnlyList<string>? TickersInOrder,
    IReadOnlyList<string>? MustNotMentionTickers,
    IReadOnlyList<decimal>? Numbers,
    string? DataDate,
    bool Disclaimer,
    IReadOnlyList<string>? MustNotContain,
    IReadOnlyList<string>? MustContainAny,
    bool Illustration = false,
    IReadOnlyDictionary<string, int>? Shares = null)
{
    public JsonElement Raw { get; init; }
}

/// <summary>The seeded stock tables, read-only, as the stock agent's tools read them.</summary>
public sealed class InMemoryStockStore(
    IReadOnlyList<StockDay> days, IReadOnlyList<StockNewsItem> news, FxRates? fxRates = null) : IStockStore
{
    public Task<FxRates?> GetFxRatesAsync(CancellationToken cancellationToken) => Task.FromResult(fxRates);

    public Task SaveFxRatesAsync(FxRates rates, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The stock agent's tools only read.");

    public Task<IReadOnlyList<StockNewsItem>> ListNewsAsync(string ticker, DateOnly from, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StockNewsItem>>(news
            .Where(n => n.Ticker == ticker && DateOnly.FromDateTime(n.PublishedAt.UtcDateTime) >= from)
            .ToList());

    public Task<IReadOnlyList<StockDay>> ListLatestAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StockDay>>(days.GroupBy(d => d.Ticker).Select(g => g.MaxBy(d => d.Date)!).ToList());

    public Task<StockDay?> GetLatestAsync(string ticker, CancellationToken cancellationToken) =>
        Task.FromResult(days.Where(d => d.Ticker == ticker).MaxBy(d => d.Date));

    public Task<StockDay?> GetDayAsync(string ticker, DateOnly date, CancellationToken cancellationToken) =>
        Task.FromResult(days.FirstOrDefault(d => d.Ticker == ticker && d.Date == date));

    public Task SaveNewsAsync(IReadOnlyList<StockNewsItem> items, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The stock agent's tools only read.");

    public Task<int> DeleteNewsBeforeAsync(DateOnly before, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The stock agent's tools only read.");

    public Task SaveDaysAsync(IReadOnlyList<StockDay> items, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The stock agent's tools only read.");
}
