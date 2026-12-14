namespace CyVault.Api.Stock.Domain;

/// <summary>One company of the universe (S&amp;P 500): its ticker, name and GICS sector.</summary>
public sealed record StockListing(string Ticker, string Name, string Sector);

/// <summary>
/// What Finnhub says about one stock on one night. Every measure may be missing: the free tier has
/// gaps, and a missing measure is only left out of that stock's score, never fatal.
/// </summary>
/// <param name="PeRatio">Price to earnings, trailing twelve months.</param>
/// <param name="Roe">Return on equity, in percent.</param>
/// <param name="DebtToEquity">Total debt over total equity.</param>
/// <param name="EpsGrowth">Earnings per share growth, year over year, in percent.</param>
/// <param name="RevenueGrowth">Revenue growth, year over year, in percent.</param>
/// <param name="Return13Weeks">Price return over 13 weeks, in percent.</param>
/// <param name="MarketCap">Market capitalisation in millions of USD.</param>
public sealed record StockMetrics(
    double? Price,
    double? PeRatio,
    double? Roe,
    double? DebtToEquity,
    double? EpsGrowth,
    double? RevenueGrowth,
    double? Return13Weeks,
    double? Return26Weeks,
    double? Return52Weeks,
    double? MarketCap)
{
    public static readonly StockMetrics None = new(null, null, null, null, null, null, null, null, null, null);
}

/// <summary>A company profile from Finnhub: its industry (Finnhub's own grouping) and market cap.</summary>
public sealed record StockProfile(string? Name, string? Industry, double? MarketCap);

/// <summary>A headline as Finnhub returns it, before it's labelled.</summary>
public sealed record StockHeadline(long Id, string Headline, string Source, string Url, DateTimeOffset PublishedAt);

/// <summary>Effect of a headline on its company: -1 negative, 0 neutral, +1 positive.</summary>
public static class NewsLabels
{
    public const int Negative = -1;
    public const int Neutral = 0;
    public const int Positive = 1;
}

/// <summary>A labelled headline, as stored in the stock news table.</summary>
public sealed record StockNewsItem(
    string Ticker, long Id, string Headline, string Source, string Url, DateTimeOffset PublishedAt, int Label);

/// <summary>
/// The five sub-scores and the total, each 0-100 (a percentile rank across the universe; 50 when the
/// stock had none of a measure's data).
/// </summary>
public sealed record StockScore(double Value, double Quality, double Growth, double Momentum, double News, double Total);

/// <summary>One stock's row for one day: what was fetched and how it scored.</summary>
public sealed record StockDay(
    string Ticker,
    DateOnly Date,
    string Name,
    string Sector,
    StockMetrics Metrics,
    double? NewsSentiment,
    int NewsCount,
    StockScore Score);

/// <summary>What one nightly run did, for the log.</summary>
/// <param name="FxRatesSaved">Whether the ECB's exchange rates were fetched and saved.</param>
public sealed record StockScoringSummary(
    int Scored, int Skipped, int HeadlinesLabelled, int TokensUsed, int NewsDeleted, bool Aborted = false, bool FxRatesSaved = false);
