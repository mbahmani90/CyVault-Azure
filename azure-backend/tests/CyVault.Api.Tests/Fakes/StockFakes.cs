using System.Net;
using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Tests.Fakes;

/// <summary>A clock that only moves when a test moves it.</summary>
public sealed class ManualClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>
/// Answers HTTP requests from a function of the request, and keeps every request, so the Finnhub
/// client is tested without the network.
/// </summary>
public sealed class FakeHttpHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(respond(request, Requests.Count));
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
}

/// <summary>Stock data from dictionaries: a ticker that isn't there is unknown, one in <see cref="Failing"/> throws.</summary>
public sealed class FakeStockDataSource : IStockDataSource
{
    public Dictionary<string, double> Prices { get; } = new();
    public Dictionary<string, StockMetrics> Metrics { get; } = new();
    public Dictionary<string, StockProfile> Profiles { get; } = new();
    public Dictionary<string, List<StockHeadline>> News { get; } = new();
    public HashSet<string> Failing { get; } = [];
    public bool Unauthorized { get; set; }
    public List<string> ProfileCalls { get; } = [];

    public Task<double?> GetPriceAsync(string ticker, CancellationToken cancellationToken)
    {
        if (Unauthorized) throw new StockDataUnauthorizedException("401");
        if (Failing.Contains(ticker)) throw new StockDataException("500");
        return Task.FromResult<double?>(Prices.TryGetValue(ticker, out var price) ? price : null);
    }

    public Task<StockMetrics> GetMetricsAsync(string ticker, CancellationToken cancellationToken) =>
        Task.FromResult(Metrics.GetValueOrDefault(ticker) ?? StockMetrics.None);

    public Task<StockProfile?> GetProfileAsync(string ticker, CancellationToken cancellationToken)
    {
        ProfileCalls.Add(ticker);
        return Task.FromResult(Profiles.GetValueOrDefault(ticker));
    }

    public Task<IReadOnlyList<StockHeadline>> GetNewsAsync(string ticker, DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StockHeadline>>(News.GetValueOrDefault(ticker) ?? []);
}

/// <summary>The stock tables in memory.</summary>
public sealed class InMemoryStockStore : IStockStore
{
    public List<StockNewsItem> NewsItems { get; } = [];
    public List<StockDay> Days { get; } = [];

    public Task<IReadOnlyList<StockNewsItem>> ListNewsAsync(string ticker, DateOnly from, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StockNewsItem>>(NewsItems
            .Where(n => n.Ticker == ticker && DateOnly.FromDateTime(n.PublishedAt.UtcDateTime) >= from)
            .ToList());

    public Task SaveNewsAsync(IReadOnlyList<StockNewsItem> news, CancellationToken cancellationToken)
    {
        foreach (var item in news)
        {
            NewsItems.RemoveAll(n => n.Ticker == item.Ticker && n.Id == item.Id);
            NewsItems.Add(item);
        }
        return Task.CompletedTask;
    }

    public Task<int> DeleteNewsBeforeAsync(DateOnly before, CancellationToken cancellationToken) =>
        Task.FromResult(NewsItems.RemoveAll(n => DateOnly.FromDateTime(n.PublishedAt.UtcDateTime) < before));

    public Task SaveDaysAsync(IReadOnlyList<StockDay> days, CancellationToken cancellationToken)
    {
        foreach (var day in days)
        {
            Days.RemoveAll(d => d.Ticker == day.Ticker && d.Date == day.Date);
            Days.Add(day);
        }
        return Task.CompletedTask;
    }

    public Task<StockDay?> GetDayAsync(string ticker, DateOnly date, CancellationToken cancellationToken) =>
        Task.FromResult(Days.FirstOrDefault(d => d.Ticker == ticker && d.Date == date));

    public Task<IReadOnlyList<StockDay>> ListLatestAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StockDay>>(Days.GroupBy(d => d.Ticker).Select(g => g.MaxBy(d => d.Date)!).ToList());

    public Task<StockDay?> GetLatestAsync(string ticker, CancellationToken cancellationToken) =>
        Task.FromResult(Days.Where(d => d.Ticker == ticker).MaxBy(d => d.Date));

    public FxRates? FxRates { get; set; }

    public Task SaveFxRatesAsync(FxRates rates, CancellationToken cancellationToken)
    {
        FxRates = rates;
        return Task.CompletedTask;
    }

    public Task<FxRates?> GetFxRatesAsync(CancellationToken cancellationToken) => Task.FromResult(FxRates);
}

/// <summary>Exchange rates from a property; with <see cref="Fail"/> set, fetching them throws that.</summary>
public sealed class FakeFxRateSource : IFxRateSource
{
    public FxRates Rates { get; set; } = new(new DateOnly(2026, 12, 14), new Dictionary<string, double> { ["USD"] = 1.08, ["GBP"] = 0.84 });

    public Exception? Fail { get; set; }

    public int Calls { get; private set; }

    public Task<FxRates> GetLatestAsync(CancellationToken cancellationToken)
    {
        Calls++;
        return Fail is null ? Task.FromResult(Rates) : Task.FromException<FxRates>(Fail);
    }
}

/// <summary>Labels every headline containing "beats" positive, "misses" negative, the rest neutral; keeps what it was asked.</summary>
public sealed class FakeNewsLabeller(bool configured = true, bool fail = false) : INewsLabeller
{
    public const int TokensPerCall = 120;

    public List<(string Ticker, List<string> Headlines)> Calls { get; } = [];

    public bool IsConfigured => configured;

    public Task<NewsLabelling> LabelAsync(StockListing stock, IReadOnlyList<StockHeadline> headlines, CancellationToken cancellationToken)
    {
        Calls.Add((stock.Ticker, headlines.Select(h => h.Headline).ToList()));
        if (fail) throw new FormatException("not JSON");
        var labels = headlines
            .Select(h => h.Headline.Contains("beats") ? NewsLabels.Positive : h.Headline.Contains("misses") ? NewsLabels.Negative : NewsLabels.Neutral)
            .ToList();
        return Task.FromResult(new NewsLabelling(labels, TokensPerCall));
    }
}
