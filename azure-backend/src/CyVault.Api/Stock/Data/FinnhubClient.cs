using System.Globalization;
using System.Net;
using System.Text.Json;
using CyVault.Api.Stock.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Stock.Data;

/// <summary>
/// The Finnhub settings, from the <c>Stock</c> section. In Azure <c>Stock:FinnhubApiKey</c> is a Key
/// Vault reference to the <c>finnhub-api-key</c> secret; locally it's empty unless a developer puts
/// a key in their git-ignored local.settings.json.
/// </summary>
public sealed record FinnhubOptions(string? ApiKey, Uri BaseUrl, int CallsPerMinute)
{
    public static readonly Uri DefaultBaseUrl = new("https://finnhub.io/api/v1/");

    /// <summary>Under the free tier's 60 a minute, leaving room for clock drift between us and Finnhub.</summary>
    public const int DefaultCallsPerMinute = 55;

    /// <summary>
    /// False when there's no key, or the Key Vault reference didn't resolve (the secret isn't set
    /// yet, or no access): the Functions host then leaves the reference's own text in the setting.
    /// </summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ApiKey) && !ApiKey.StartsWith("@Microsoft.KeyVault", StringComparison.Ordinal);

    public static FinnhubOptions From(IConfigurationSection config) => new(
        config["FinnhubApiKey"],
        string.IsNullOrWhiteSpace(config["FinnhubBaseUrl"]) ? DefaultBaseUrl : new Uri(config["FinnhubBaseUrl"]!),
        int.TryParse(config["FinnhubCallsPerMinute"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var calls) && calls > 0
            ? calls
            : DefaultCallsPerMinute);
}

/// <summary>
/// Finnhub's free-tier endpoints: /quote, /stock/metric, /stock/profile2 and /company-news (not
/// /stock/candle or index constituents, which are premium). Every call goes through the shared
/// <see cref="FinnhubThrottle"/>; a 429 or 5xx waits and retries. The key goes in a header, not the
/// URL, so it never shows up in request logs or traces.
/// </summary>
public sealed class FinnhubClient : IStockDataSource
{
    /// <summary>The first try plus three retries.</summary>
    public const int MaxAttempts = 4;

    /// <summary>The wait after a 429 without a Retry-After header, times the attempt number.</summary>
    public static readonly TimeSpan RateLimitedWait = TimeSpan.FromSeconds(20);

    /// <summary>The wait after a 5xx or a network error, times the attempt number.</summary>
    public static readonly TimeSpan ServerErrorWait = TimeSpan.FromSeconds(5);

    private readonly HttpClient http;
    private readonly FinnhubOptions options;
    private readonly FinnhubThrottle throttle;
    private readonly ILogger<FinnhubClient> logger;

    public FinnhubClient(HttpClient http, FinnhubOptions options, FinnhubThrottle throttle, ILogger<FinnhubClient> logger)
    {
        this.http = http;
        this.options = options;
        this.throttle = throttle;
        this.logger = logger;
        http.BaseAddress ??= options.BaseUrl;
    }

    public async Task<double?> GetPriceAsync(string ticker, CancellationToken cancellationToken)
    {
        using var json = await GetAsync($"quote?symbol={Uri.EscapeDataString(ticker)}", cancellationToken);
        // An unknown symbol comes back as all zeros rather than an error.
        return Number(json.RootElement, "c") is > 0 and var price ? price : null;
    }

    public async Task<StockMetrics> GetMetricsAsync(string ticker, CancellationToken cancellationToken)
    {
        using var json = await GetAsync($"stock/metric?symbol={Uri.EscapeDataString(ticker)}&metric=all", cancellationToken);
        if (json.RootElement.ValueKind != JsonValueKind.Object
            || !json.RootElement.TryGetProperty("metric", out var m)
            || m.ValueKind != JsonValueKind.Object)
        {
            return StockMetrics.None;
        }

        return new StockMetrics(
            Price: null,
            PeRatio: Number(m, "peTTM", "peBasicExclExtraTTM", "peExclExtraTTM", "peNormalizedAnnual"),
            Roe: Number(m, "roeTTM", "roeRfy"),
            DebtToEquity: Number(m, "totalDebt/totalEquityQuarterly", "totalDebt/totalEquityAnnual"),
            EpsGrowth: Number(m, "epsGrowthTTMYoy", "epsGrowthQuarterlyYoy"),
            RevenueGrowth: Number(m, "revenueGrowthTTMYoy", "revenueGrowthQuarterlyYoy"),
            Return13Weeks: Number(m, "13WeekPriceReturnDaily"),
            Return26Weeks: Number(m, "26WeekPriceReturnDaily"),
            Return52Weeks: Number(m, "52WeekPriceReturnDaily"),
            MarketCap: Number(m, "marketCapitalization"));
    }

    public async Task<StockProfile?> GetProfileAsync(string ticker, CancellationToken cancellationToken)
    {
        using var json = await GetAsync($"stock/profile2?symbol={Uri.EscapeDataString(ticker)}", cancellationToken);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.EnumerateObject().Any()) return null;
        return new StockProfile(Text(root, "name"), Text(root, "finnhubIndustry"), Number(root, "marketCapitalization"));
    }

    public async Task<IReadOnlyList<StockHeadline>> GetNewsAsync(
        string ticker, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        using var json = await GetAsync(
            $"company-news?symbol={Uri.EscapeDataString(ticker)}&from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}", cancellationToken);
        if (json.RootElement.ValueKind != JsonValueKind.Array) return [];

        var headlines = new List<StockHeadline>();
        foreach (var item in json.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("id", out var id) || !id.TryGetInt64(out var newsId)) continue;
            if (!item.TryGetProperty("datetime", out var at) || !at.TryGetInt64(out var unixSeconds)) continue;
            var headline = Text(item, "headline");
            if (string.IsNullOrWhiteSpace(headline)) continue;
            headlines.Add(new StockHeadline(
                newsId,
                headline.Trim(),
                Text(item, "source") ?? "",
                Text(item, "url") ?? "",
                DateTimeOffset.FromUnixTimeSeconds(unixSeconds)));
        }
        return headlines;
    }

    /// <summary>
    /// One GET, throttled, retried on 429 (after Retry-After, else <see cref="RateLimitedWait"/> times
    /// the attempt) and on 5xx or network errors. 401/403 stop the run; any other failure skips the stock.
    /// </summary>
    private async Task<JsonDocument> GetAsync(string pathAndQuery, CancellationToken cancellationToken)
    {
        var path = pathAndQuery.Split('?')[0];
        for (var attempt = 1; ; attempt++)
        {
            await throttle.WaitAsync(cancellationToken);

            TimeSpan wait;
            string reason;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, pathAndQuery);
                request.Headers.Add("X-Finnhub-Token", options.ApiKey);
                using var response = await http.SendAsync(request, cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync(cancellationToken);
                    return string.IsNullOrWhiteSpace(body) ? JsonDocument.Parse("{}") : ParseJson(body, path);
                }

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    throw new StockDataUnauthorizedException($"Finnhub answered {(int)response.StatusCode} to {path}.");

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    wait = RetryAfter(response) ?? RateLimitedWait * attempt;
                    reason = "429";
                }
                else if ((int)response.StatusCode >= 500)
                {
                    wait = ServerErrorWait * attempt;
                    reason = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
                }
                else
                {
                    throw new StockDataException($"Finnhub answered {(int)response.StatusCode} to {path}.");
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                if (attempt >= MaxAttempts) throw new StockDataException($"Finnhub didn't answer {path}.", e);
                wait = ServerErrorWait * attempt;
                reason = e.GetType().Name;
            }

            if (attempt >= MaxAttempts)
                throw new StockDataException($"Finnhub still answered {reason} to {path} after {MaxAttempts} attempts.");

            logger.LogWarning("Finnhub answered {Reason} to {Path}; retrying in {Wait} (attempt {Attempt})", reason, path, wait, attempt);
            await throttle.PauseAsync(wait, cancellationToken);
        }
    }

    private static JsonDocument ParseJson(string body, string path)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException e)
        {
            throw new StockDataException($"Finnhub's answer to {path} isn't JSON.", e);
        }
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        if (retryAfter?.Delta is { } delta) return delta;
        if (retryAfter?.Date is { } date)
        {
            var until = date - throttle.Clock.GetUtcNow();
            return until > TimeSpan.Zero ? until : TimeSpan.Zero;
        }
        return null;
    }

    /// <summary>The first of <paramref name="names"/> that is a finite number; null when none is.</summary>
    private static double? Number(JsonElement obj, params string[] names)
    {
        if (obj.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in names)
        {
            if (obj.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.Number
                && value.TryGetDouble(out var number)
                && double.IsFinite(number))
            {
                return number;
            }
        }
        return null;
    }

    private static string? Text(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
