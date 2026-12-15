using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CyVault.Api.Stock.Domain;
using OpenAI.Chat;

namespace CyVault.Api.Assistant.Agents;

/// <summary>Runs the tool calls the stock agent's model asks for; the evals wrap it to record them.</summary>
public interface IStockToolRunner
{
    /// <summary>Runs one tool call and returns its result as JSON for the model.</summary>
    Task<string> RunAsync(ChatToolCall call, CancellationToken cancellationToken);
}

/// <summary>
/// The stock agent's tools. They only read the nightly scoring's tables (docs/azure/stock-data.md):
/// market data, the same for every user, so no tool takes or needs a user. Results are compact JSON
/// with rounded numbers; measures the data source didn't have are left out, never sent as 0.
/// illustrate_allocation computes every number of an illustration in code (<see cref="StockAllocation"/>),
/// so the model only presents them.
/// </summary>
public sealed partial class StockAgentTools(IStockStore store, TimeProvider clock) : IStockToolRunner
{
    public const int DefaultTopCount = 10;
    public const int MaxTopCount = 25;
    public const int DefaultNewsDays = StockScoring.NewsWindowDays;

    /// <summary>The news table keeps 30 days (RunStockScoring.NewsRetentionDays).</summary>
    public const int MaxNewsDays = 30;

    public const int MaxHeadlines = 20;

    /// <summary>Data older than this many days (the run is nightly) is flagged stale for the model.</summary>
    public const int StaleAfterDays = 2;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static readonly ChatTool GetTopStocks = ChatTool.CreateFunctionTool(
        functionName: "get_top_stocks",
        functionDescription:
            "The S&P 500 stocks with the highest total score on the latest scored day, best first, with the " +
            "date, the five sub-scores (value, quality, growth, momentum, news; each 0-100), price and P/E. " +
            "Optionally only one GICS sector.",
        functionParameters: BinaryData.FromString(
            """
            {
              "type": "object",
              "properties": {
                "count": { "type": "integer", "description": "How many stocks, 1 to 25. Default 10." },
                "sector": { "type": "string", "description": "Only this GICS sector, e.g. Information Technology, Health Care, Energy." }
              },
              "additionalProperties": false
            }
            """));

    public static readonly ChatTool GetStock = ChatTool.CreateFunctionTool(
        functionName: "get_stock",
        functionDescription:
            "One stock's latest saved row: its date, name, sector, price, P/E, ROE, debt to equity, EPS and " +
            "revenue growth, 13/26/52-week returns, market cap, news sentiment, the five sub-scores and the total.",
        functionParameters: BinaryData.FromString(
            """
            {
              "type": "object",
              "properties": {
                "ticker": { "type": "string", "description": "The ticker, e.g. AAPL or BRK.B." }
              },
              "required": ["ticker"],
              "additionalProperties": false
            }
            """));

    public static readonly ChatTool GetStockNews = ChatTool.CreateFunctionTool(
        functionName: "get_stock_news",
        functionDescription:
            "One stock's saved headlines from the last days, newest first (at most 20), each labelled " +
            "positive, neutral or negative for the company.",
        functionParameters: BinaryData.FromString(
            """
            {
              "type": "object",
              "properties": {
                "ticker": { "type": "string", "description": "The ticker, e.g. AAPL." },
                "days": { "type": "integer", "description": "How many days back, 1 to 30. Default 7." }
              },
              "required": ["ticker"],
              "additionalProperties": false
            }
            """));

    public static readonly ChatTool IllustrateAllocation = ChatTool.CreateFunctionTool(
        functionName: "illustrate_allocation",
        functionDescription:
            "An illustration, not a recommendation: the amount spread over CyVault's top-ranked stocks by a fixed " +
            "rule (the top stocks by total score, at most 2 per sector, weighted by score, at most 25% each). " +
            "Returns per stock the weight in percent, the part of the amount in the user's currency, the price in " +
            "USD, the approximate whole shares that part covers and the leftover, plus the data date, the rule " +
            "and the exchange rate used. Every number is computed; present them as returned.",
        functionParameters: BinaryData.FromString(
            """
            {
              "type": "object",
              "properties": {
                "amount": { "type": "number", "description": "The amount to spread, greater than 0, e.g. 2000." },
                "currency": { "type": "string", "description": "The amount's ISO 4217 currency code, e.g. EUR, USD, GBP. Default EUR." },
                "count": { "type": "integer", "description": "How many stocks, 3 to 10. Default 5." }
              },
              "required": ["amount"],
              "additionalProperties": false
            }
            """));

    /// <summary>
    /// stock-v3's illustrate_allocation: the same tool and arguments, described as it now works (whole
    /// shares, leftovers re-spent within the cap, stocks priced above their part dropped and replaced).
    /// </summary>
    public static readonly ChatTool IllustrateAllocationV3 = ChatTool.CreateFunctionTool(
        functionName: "illustrate_allocation",
        functionDescription:
            "An illustration, not a recommendation: the amount spread over CyVault's top-ranked stocks by a fixed " +
            "rule, in whole shares (the top stocks by total score, at most 2 per sector, weighted by score, at most " +
            "25% each). Each stock's part buys whole shares at the latest USD price; the leftovers are pooled and " +
            "buy more whole shares, best score first, without any stock going over the cap; a stock whose share " +
            "costs more than its part is dropped and the next eligible stock takes its place. Returns per stock " +
            "the whole shares, the price in USD, the cost (shares x price) in the user's currency and its actual " +
            "percent of the amount, plus the total spent, the total leftover, any dropped stocks, the data date, " +
            "the rule and the exchange rate used. Every number is computed; present them as returned.",
        functionParameters: BinaryData.FromString(
            """
            {
              "type": "object",
              "properties": {
                "amount": { "type": "number", "description": "The amount to spread, greater than 0, e.g. 2000." },
                "currency": { "type": "string", "description": "The amount's ISO 4217 currency code, e.g. EUR, USD, GBP. Default EUR." },
                "count": { "type": "integer", "description": "How many stocks, 3 to 10. Default 5." }
              },
              "required": ["amount"],
              "additionalProperties": false
            }
            """));

    /// <summary>stock-v1's tools, as released.</summary>
    public static IReadOnlyList<ChatTool> V1 { get; } = [GetTopStocks, GetStock, GetStockNews];

    /// <summary>stock-v2's tools, as released: v1's and illustrate_allocation (its first description).</summary>
    public static IReadOnlyList<ChatTool> All { get; } = [GetTopStocks, GetStock, GetStockNews, IllustrateAllocation];

    /// <summary>stock-v3's tools: v2's with illustrate_allocation described in whole shares.</summary>
    public static IReadOnlyList<ChatTool> V3 { get; } = [GetTopStocks, GetStock, GetStockNews, IllustrateAllocationV3];

    /// <summary>Exchange rates older than this many days are flagged stale (the ECB skips weekends and holidays).</summary>
    public const int FxStaleAfterDays = 5;

    /// <summary>The rule, in words, returned with every illustration.</summary>
    public const string AllocationRule =
        "The top {0} stocks by CyVault total score on the latest scored day, at most 2 per sector, weighted by score, " +
        "at most 25% each (the excess spread over the others by score), weights summing to 100%. Each part buys whole " +
        "shares at the latest saved USD price; the leftovers are pooled and buy more whole shares, best score first, " +
        "while no stock goes over the cap; a stock whose share costs more than its part is dropped and the next " +
        "eligible stock takes its place. What no whole share fits is the leftover.";

    /// <summary>Runs one tool call and returns its result as JSON for the model; mistakes come back as { "error" }.</summary>
    public async Task<string> RunAsync(ChatToolCall call, CancellationToken cancellationToken)
    {
        try
        {
            using var arguments = JsonDocument.Parse(call.FunctionArguments);
            var args = arguments.RootElement;
            object result = call.FunctionName switch
            {
                "get_top_stocks" => await TopStocksAsync(args, cancellationToken),
                "get_stock" => await StockAsync(args, cancellationToken),
                "get_stock_news" => await NewsAsync(args, cancellationToken),
                "illustrate_allocation" => await AllocationAsync(args, cancellationToken),
                _ => new { error = $"There's no tool called {call.FunctionName}." },
            };
            return JsonSerializer.Serialize(result, Json);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return JsonSerializer.Serialize(new { error = e.Message }, Json);
        }
    }

    private async Task<object> TopStocksAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var count = Math.Clamp(IntArgument(args, "count") ?? DefaultTopCount, 1, MaxTopCount);
        var sector = StringArgument(args, "sector");

        var latest = await store.ListLatestAsync(cancellationToken);
        if (latest.Count == 0) return new { note = "No stock data has been saved yet." };

        // One day's ranking: a stock skipped in the last run keeps an older row, which isn't comparable.
        var date = latest.Max(d => d.Date);
        IEnumerable<StockDay> day = latest.Where(d => d.Date == date);
        if (sector is not null)
        {
            var sectors = day.Select(d => d.Sector).Where(s => s.Length > 0).Distinct().Order().ToList();
            var match = sectors.FirstOrDefault(s => string.Equals(s, sector, StringComparison.OrdinalIgnoreCase));
            if (match is null) return new { error = $"No sector called \"{sector}\".", sectors };
            day = day.Where(d => d.Sector == match);
            sector = match;
        }

        var top = day.OrderByDescending(d => d.Score.Total).ThenBy(d => d.Ticker, StringComparer.Ordinal).Take(count).ToList();
        return new
        {
            date = DateText(date),
            stale = Stale(date),
            sector,
            count = top.Count,
            stocks = top.Select((d, i) => new
            {
                rank = i + 1,
                ticker = d.Ticker,
                name = d.Name,
                sector = sector is null ? d.Sector : null,
                total = Round(d.Score.Total, 1),
                value = Round(d.Score.Value, 1),
                quality = Round(d.Score.Quality, 1),
                growth = Round(d.Score.Growth, 1),
                momentum = Round(d.Score.Momentum, 1),
                news = Round(d.Score.News, 1),
                price = Round(d.Metrics.Price, 2),
                pe = Round(d.Metrics.PeRatio, 1),
            }),
        };
    }

    private async Task<object> StockAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var ticker = Ticker(args);
        if (ticker is null) return new { error = "Give a ticker, e.g. AAPL." };
        if (!TickerShape().IsMatch(ticker)) return NotFound(ticker);

        var day = await store.GetLatestAsync(ticker, cancellationToken);
        if (day is null) return NotFound(ticker);

        var m = day.Metrics;
        return new
        {
            ticker = day.Ticker,
            found = true,
            date = DateText(day.Date),
            stale = Stale(day.Date),
            name = day.Name,
            sector = day.Sector,
            price = Round(m.Price, 2),
            pe = Round(m.PeRatio, 1),
            roePercent = Round(m.Roe, 1),
            debtToEquity = Round(m.DebtToEquity, 2),
            epsGrowthPercent = Round(m.EpsGrowth, 1),
            revenueGrowthPercent = Round(m.RevenueGrowth, 1),
            return13WeeksPercent = Round(m.Return13Weeks, 1),
            return26WeeksPercent = Round(m.Return26Weeks, 1),
            return52WeeksPercent = Round(m.Return52Weeks, 1),
            marketCapMillionsUsd = Round(m.MarketCap, 0),
            newsSentiment = Round(day.NewsSentiment, 2),
            newsCount = day.NewsCount,
            scores = new
            {
                total = Round(day.Score.Total, 1),
                value = Round(day.Score.Value, 1),
                quality = Round(day.Score.Quality, 1),
                growth = Round(day.Score.Growth, 1),
                momentum = Round(day.Score.Momentum, 1),
                news = Round(day.Score.News, 1),
            },
        };
    }

    private async Task<object> NewsAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var ticker = Ticker(args);
        if (ticker is null) return new { error = "Give a ticker, e.g. AAPL." };
        var days = Math.Clamp(IntArgument(args, "days") ?? DefaultNewsDays, 1, MaxNewsDays);

        // Only stocks in the saved data: a ticker the scoring never saw has no news either.
        if (!TickerShape().IsMatch(ticker) || await store.GetLatestAsync(ticker, cancellationToken) is null) return NotFound(ticker);

        var from = Today().AddDays(-days);
        var news = (await store.ListNewsAsync(ticker, from, cancellationToken))
            .OrderByDescending(n => n.PublishedAt)
            .ThenByDescending(n => n.Id)
            .ToList();
        return new
        {
            ticker,
            from = DateText(from),
            count = Math.Min(news.Count, MaxHeadlines),
            more = news.Count > MaxHeadlines ? news.Count - MaxHeadlines : (int?)null,
            headlines = news.Take(MaxHeadlines).Select(n => new
            {
                date = DateText(DateOnly.FromDateTime(n.PublishedAt.UtcDateTime)),
                headline = n.Headline,
                source = n.Source,
                label = n.Label switch
                {
                    NewsLabels.Positive => "positive",
                    NewsLabels.Negative => "negative",
                    _ => "neutral",
                },
            }),
        };
    }

    private async Task<object> AllocationAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var amountArgument = DecimalArgument(args, "amount");
        if (amountArgument is not { } requested)
            return new { error = "Give the amount as a number, e.g. 2000." };
        var amount = Math.Round(requested, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0)
            return new { error = "The amount must be more than 0." };
        if (amount > StockAllocation.MaxAmount)
            return new { error = $"The amount can be at most {StockAllocation.MaxAmount.ToString("N0", CultureInfo.InvariantCulture)}." };

        var currency = (StringArgument(args, "currency") ?? FxRates.Euro).ToUpperInvariant();
        if (!CurrencyShape().IsMatch(currency))
            return new { error = $"\"{currency[..Math.Min(currency.Length, 10)]}\" isn't an ISO currency code. Ask the user for the amount in EUR or USD." };
        var count = Math.Clamp(IntArgument(args, "count") ?? StockAllocation.DefaultCount, StockAllocation.MinCount, StockAllocation.MaxCount);

        // Currency first: no point ranking for an amount we can't convert.
        double usdPerUnit = 1;
        FxRates? rates = null;
        if (currency != FxRates.Dollar)
        {
            rates = await store.GetFxRatesAsync(cancellationToken);
            if (rates is null)
                return new { error = "No exchange rates are saved yet, so only USD amounts can be illustrated. Ask the user for the amount in USD.", currency };
            if (rates.UsdPerUnit(currency) is not { } rate)
                return new { error = $"There's no exchange rate for {currency}. Ask the user for the amount in EUR or USD.", currency };
            usdPerUnit = rate;
        }

        var latest = await store.ListLatestAsync(cancellationToken);
        if (StockAllocation.Pick(latest, count).Count == 0) return new { note = "No stock data has been saved yet." };

        var allocation = StockAllocation.Illustrate(latest, count, amount, usdPerUnit);
        var lines = allocation.Lines;
        var date = latest.Max(d => d.Date);
        var exchangeRate = rates is null
            ? null
            : new
            {
                text = $"1 {currency} = {Round(usdPerUnit, 4)!.Value.ToString(CultureInfo.InvariantCulture)} USD",
                usdPerUnit = Round(usdPerUnit, 6),
                date = DateText(rates.Date),
                stale = Today().DayNumber - rates.Date.DayNumber > FxStaleAfterDays ? true : (bool?)null,
                source = "ECB euro reference rates",
            };
        var dropped = allocation.Dropped.Count == 0
            ? null
            : allocation.Dropped.Select(d => new { ticker = d.Ticker, name = d.Name, priceUsd = Round(d.Metrics.Price, 2) }).ToList();

        if (lines.Count == 0)
        {
            return new
            {
                illustration = true,
                date = DateText(date),
                stale = Stale(date),
                currency,
                amount,
                count = 0,
                note = $"{amount.ToString("0.00", CultureInfo.InvariantCulture)} {currency} is too small to buy one whole share " +
                       "of the top-ranked stocks under the rule, so there is nothing to illustrate.",
                exchangeRate,
                dropped,
            };
        }

        return new
        {
            illustration = true,
            date = DateText(date),
            stale = Stale(date),
            currency,
            amount,
            requestedCount = lines.Count < count ? count : (int?)null,
            count = lines.Count,
            note = lines.Count < count
                ? $"Only {lines.Count} stocks fit the rule (at most 2 per sector, with a price, at least one whole share)."
                : null,
            rule = string.Format(CultureInfo.InvariantCulture, AllocationRule, lines.Count),
            exchangeRate,
            stocks = lines.Select((l, i) => new
            {
                rank = i + 1,
                ticker = l.Stock.Ticker,
                name = l.Stock.Name,
                sector = l.Stock.Sector,
                score = Round(l.Stock.Score.Total, 1),
                shares = l.Shares,
                priceUsd = l.PriceUsd,
                cost = l.Cost,
                percent = l.Percent,
            }),
            totalSpent = allocation.Spent,
            totalLeftover = allocation.Leftover,
            leftoverPercent = allocation.LeftoverPercent,
            dropped,
        };
    }

    private static object NotFound(string ticker) =>
        new { ticker, found = false, note = $"{ticker} isn't in the saved stock data (the S&P 500 as scored each night)." };

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private bool? Stale(DateOnly date) => Today().DayNumber - date.DayNumber > StaleAfterDays ? true : null;

    private static string DateText(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static double? Round(double? value, int digits) =>
        value is { } v && double.IsFinite(v) ? Math.Round(v, digits, MidpointRounding.AwayFromZero) : null;

    // Upper case, "-" as "." (BRK-B is stored as BRK.B), at most 20 characters for the reply.
    private static string? Ticker(JsonElement args) =>
        StringArgument(args, "ticker") is { } text ? text.ToUpperInvariant().Replace('-', '.')[..Math.Min(text.Length, 20)] : null;

    private static string? StringArgument(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String && value.GetString()?.Trim() is { Length: > 0 } text
            ? text
            : null;

    private static decimal? DecimalArgument(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.Number when value.TryGetDecimal(out var number) => number,
                JsonValueKind.Number => decimal.MaxValue, // too large for decimal: over the cap anyway
                JsonValueKind.String when decimal.TryParse(
                    value.GetString()?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var number) => number,
                _ => null,
            }
            : null;

    private static int? IntArgument(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.Number when value.TryGetDouble(out var number) => (int)Math.Clamp(Math.Round(number), int.MinValue, int.MaxValue),
                JsonValueKind.String when int.TryParse(value.GetString(), CultureInfo.InvariantCulture, out var number) => number,
                _ => null,
            }
            : null;

    // What a stored ticker looks like; anything else isn't looked up and is simply not found.
    [GeneratedRegex(@"^[A-Z0-9]{1,6}(\.[A-Z]{1,2})?$")]
    private static partial Regex TickerShape();

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyShape();
}
