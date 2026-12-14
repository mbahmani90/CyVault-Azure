using System.Net;
using CyVault.Api.Stock.Data;
using CyVault.Api.Stock.Domain;
using CyVault.Api.Tests.Fakes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CyVault.Api.Tests.Stock.Data;

/// <summary>The Finnhub client against a fake HTTP handler: no network, no real key, no real waits.</summary>
public sealed class FinnhubClientTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 14, 22, 30, 0, TimeSpan.Zero));
    private readonly List<TimeSpan> waits = [];

    private FinnhubThrottle Throttle(int callsPerMinute = 55) => new(callsPerMinute, clock, (wait, _) =>
    {
        waits.Add(wait);
        clock.Advance(wait);
        return Task.CompletedTask;
    });

    private (FinnhubClient Client, FakeHttpHandler Handler) Client(
        Func<HttpRequestMessage, int, HttpResponseMessage> respond, int callsPerMinute = 55)
    {
        var handler = new FakeHttpHandler(respond);
        var options = new FinnhubOptions("test-key", FinnhubOptions.DefaultBaseUrl, callsPerMinute);
        return (new FinnhubClient(new HttpClient(handler), options, Throttle(callsPerMinute), NullLogger<FinnhubClient>.Instance), handler);
    }

    [Fact]
    public async Task The_key_goes_in_a_header_not_the_url()
    {
        var (client, handler) = Client((_, _) => FakeHttpHandler.Json("""{"c": 191.5, "pc": 190}"""));

        var price = await client.GetPriceAsync("AAPL", None);

        Assert.Equal(191.5, price);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://finnhub.io/api/v1/quote?symbol=AAPL", request.RequestUri!.ToString());
        Assert.Equal("test-key", Assert.Single(request.Headers.GetValues("X-Finnhub-Token")));
        Assert.DoesNotContain("test-key", request.RequestUri.ToString());
    }

    [Fact]
    public async Task An_unknown_symbol_has_no_price()
    {
        var (client, _) = Client((_, _) => FakeHttpHandler.Json("""{"c": 0, "d": null, "dp": null, "h": 0, "l": 0, "o": 0, "pc": 0, "t": 0}"""));

        Assert.Null(await client.GetPriceAsync("NOPE", None));
    }

    [Fact]
    public async Task Metrics_are_read_with_fallback_names_and_missing_ones_are_null()
    {
        var (client, handler) = Client((_, _) => FakeHttpHandler.Json(
            """
            {
              "metric": {
                "peBasicExclExtraTTM": 28.4,
                "roeTTM": 150.2,
                "totalDebt/totalEquityAnnual": 1.8,
                "epsGrowthTTMYoy": null,
                "revenueGrowthTTMYoy": "n/a",
                "13WeekPriceReturnDaily": 4.5,
                "26WeekPriceReturnDaily": -2.1,
                "52WeekPriceReturnDaily": 18,
                "marketCapitalization": 2900000
              },
              "metricType": "all",
              "symbol": "AAPL"
            }
            """));

        var metrics = await client.GetMetricsAsync("AAPL", None);

        Assert.Equal(new StockMetrics(null, 28.4, 150.2, 1.8, null, null, 4.5, -2.1, 18, 2900000), metrics);
        Assert.Equal("https://finnhub.io/api/v1/stock/metric?symbol=AAPL&metric=all", handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task No_metric_object_means_no_measures()
    {
        var (client, _) = Client((_, _) => FakeHttpHandler.Json("""{"metric": {}, "series": {}}"""));
        var (empty, _) = Client((_, _) => FakeHttpHandler.Json("{}"));

        Assert.Equal(StockMetrics.None, await client.GetMetricsAsync("X", None));
        Assert.Equal(StockMetrics.None, await empty.GetMetricsAsync("X", None));
    }

    [Fact]
    public async Task Profile_reads_industry_and_market_cap_and_an_empty_one_is_null()
    {
        var (client, _) = Client((_, _) => FakeHttpHandler.Json(
            """{"name": "Apple Inc", "finnhubIndustry": "Technology", "marketCapitalization": 2900000.5, "ticker": "AAPL"}"""));
        var (missing, _) = Client((_, _) => FakeHttpHandler.Json("{}"));

        Assert.Equal(new StockProfile("Apple Inc", "Technology", 2900000.5), await client.GetProfileAsync("AAPL", None));
        Assert.Null(await missing.GetProfileAsync("NOPE", None));
    }

    [Fact]
    public async Task News_is_parsed_and_items_without_id_time_or_headline_are_dropped()
    {
        var (client, handler) = Client((_, _) => FakeHttpHandler.Json(
            """
            [
              {"category": "company", "datetime": 1765700000, "headline": " Apple beats estimates ", "id": 131, "source": "Reuters", "url": "https://example.com/1"},
              {"datetime": 1765700000, "headline": "no id"},
              {"id": 132, "headline": "no time"},
              {"id": 133, "datetime": 1765700000, "headline": ""},
              {"id": 134, "datetime": 1765690000, "headline": "No source or url"}
            ]
            """));

        var news = await client.GetNewsAsync("AAPL", new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 14), None);

        Assert.Equal(
            [
                new StockHeadline(131, "Apple beats estimates", "Reuters", "https://example.com/1", DateTimeOffset.FromUnixTimeSeconds(1765700000)),
                new StockHeadline(134, "No source or url", "", "", DateTimeOffset.FromUnixTimeSeconds(1765690000)),
            ],
            news);
        Assert.Equal(
            "https://finnhub.io/api/v1/company-news?symbol=AAPL&from=2026-12-07&to=2026-12-14",
            handler.Requests[0].RequestUri!.ToString());
    }

    [Fact]
    public async Task A_429_waits_for_retry_after_and_tries_again()
    {
        var (client, handler) = Client((_, n) =>
        {
            if (n > 1) return FakeHttpHandler.Json("""{"c": 10}""");
            var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return limited;
        });

        Assert.Equal(10, await client.GetPriceAsync("A", None));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(7)], waits);
    }

    [Fact]
    public async Task A_429_without_retry_after_waits_longer_each_time_then_gives_up()
    {
        var (client, handler) = Client((_, _) => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        await Assert.ThrowsAsync<StockDataException>(() => client.GetPriceAsync("A", None));

        Assert.Equal(FinnhubClient.MaxAttempts, handler.Requests.Count);
        Assert.Equal(
            [FinnhubClient.RateLimitedWait, FinnhubClient.RateLimitedWait * 2, FinnhubClient.RateLimitedWait * 3],
            waits);
    }

    [Fact]
    public async Task A_server_error_is_retried()
    {
        var (client, handler) = Client((_, n) => n == 1
            ? new HttpResponseMessage(HttpStatusCode.BadGateway)
            : FakeHttpHandler.Json("""{"c": 3}"""));

        Assert.Equal(3, await client.GetPriceAsync("A", None));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task A_refused_key_stops_at_once()
    {
        var (client, handler) = Client((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        await Assert.ThrowsAsync<StockDataUnauthorizedException>(() => client.GetPriceAsync("A", None));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Another_client_error_or_a_broken_body_fails_that_stock_only()
    {
        var (notFound, _) = Client((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
        var (broken, _) = Client((_, _) => FakeHttpHandler.Json("<html>"));

        var e = await Assert.ThrowsAsync<StockDataException>(() => notFound.GetPriceAsync("A", None));
        Assert.IsNotType<StockDataUnauthorizedException>(e);
        await Assert.ThrowsAsync<StockDataException>(() => broken.GetMetricsAsync("A", None));
    }

    [Fact]
    public async Task The_throttle_keeps_calls_under_the_limit_per_minute()
    {
        var (client, handler) = Client((_, _) => FakeHttpHandler.Json("""{"c": 1}"""), callsPerMinute: 3);

        for (var i = 0; i < 7; i++) await client.GetPriceAsync("A", None);

        Assert.Equal(7, handler.Requests.Count);
        // Calls 4 and 7 each wait for the window to clear; the clock never moved otherwise.
        Assert.Equal([TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1)], waits);
    }

    [Fact]
    public async Task The_throttle_lets_calls_through_as_the_window_slides()
    {
        var throttle = Throttle(callsPerMinute: 2);

        await throttle.WaitAsync(None);
        clock.Advance(TimeSpan.FromSeconds(40));
        await throttle.WaitAsync(None);
        await throttle.WaitAsync(None); // waits until the first call is a minute old

        Assert.Equal([TimeSpan.FromSeconds(20)], waits);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("@Microsoft.KeyVault(VaultName=kv;SecretName=finnhub-api-key)", false)]
    [InlineData("abc123", true)]
    public void A_key_is_configured_only_when_set_and_resolved(string? key, bool configured)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Stock:FinnhubApiKey"] = key,
        }).Build();

        var options = FinnhubOptions.From(config.GetSection("Stock"));

        Assert.Equal(configured, options.IsConfigured);
        Assert.Equal(FinnhubOptions.DefaultCallsPerMinute, options.CallsPerMinute);
        Assert.Equal(FinnhubOptions.DefaultBaseUrl, options.BaseUrl);
    }
}
