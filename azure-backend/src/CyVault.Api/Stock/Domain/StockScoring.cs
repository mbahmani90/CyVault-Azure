namespace CyVault.Api.Stock.Domain;

/// <summary>One stock's input to the scoring: its sector, measures and recent labelled headlines.</summary>
public sealed record StockScoringInput(
    string Ticker, string Sector, StockMetrics Metrics, IReadOnlyList<StockNewsItem> News);

/// <summary>One stock's result: its score, and the weighted news average it came from (null with no news).</summary>
public sealed record StockScoringResult(StockScore Score, double? NewsSentiment, int NewsCount);

/// <summary>
/// Scores stocks against each other. Pure code: no I/O, no clock (the run passes "now").
/// Each measure becomes 0-100 by percentile rank across the stocks scored together; a stock that
/// lacks a measure's data gets <see cref="Neutral"/> for it. Ranking by criteria, not investment advice.
/// </summary>
public static class StockScoring
{
    public const double ValueWeight = 0.25;
    public const double QualityWeight = 0.25;
    public const double GrowthWeight = 0.20;
    public const double MomentumWeight = 0.15;
    public const double NewsWeight = 0.15;

    /// <summary>Headlines older than this don't count towards the news score.</summary>
    public const int NewsWindowDays = 7;

    /// <summary>A headline's weight on its day; it falls linearly to <see cref="OldestNewsWeight"/> at <see cref="NewsWindowDays"/>.</summary>
    public const double NewestNewsWeight = 1.0;

    public const double OldestNewsWeight = 0.3;

    /// <summary>The score of a measure the stock has no data for.</summary>
    public const double Neutral = 50;

    public static IReadOnlyDictionary<string, StockScoringResult> Score(
        IReadOnlyList<StockScoringInput> stocks, DateTimeOffset now)
    {
        // Value: P/E against the sector's median P/E, lower is better. Only positive P/Es count:
        // a negative one (a loss) says nothing about cheapness, so it's neutral like a missing one.
        var sectorMedians = stocks
            .Where(s => s.Metrics.PeRatio is > 0)
            .GroupBy(s => s.Sector, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Median(g.Select(s => s.Metrics.PeRatio!.Value)), StringComparer.OrdinalIgnoreCase);
        var relativePe = Rank(stocks, s => s.Metrics.PeRatio is > 0 ? s.Metrics.PeRatio / sectorMedians[s.Sector] : null, higherIsBetter: false);

        // Quality: return on equity (higher is better) and debt to equity (lower is better; a negative
        // one means negative equity, where the ratio means nothing, so it's left out).
        var roe = Rank(stocks, s => s.Metrics.Roe, higherIsBetter: true);
        var debt = Rank(stocks, s => s.Metrics.DebtToEquity is >= 0 ? s.Metrics.DebtToEquity : null, higherIsBetter: false);

        var epsGrowth = Rank(stocks, s => s.Metrics.EpsGrowth, higherIsBetter: true);
        var revenueGrowth = Rank(stocks, s => s.Metrics.RevenueGrowth, higherIsBetter: true);

        var return13 = Rank(stocks, s => s.Metrics.Return13Weeks, higherIsBetter: true);
        var return26 = Rank(stocks, s => s.Metrics.Return26Weeks, higherIsBetter: true);
        var return52 = Rank(stocks, s => s.Metrics.Return52Weeks, higherIsBetter: true);

        var sentiments = stocks.ToDictionary(s => s.Ticker, s => NewsSentiment(s.News, now), StringComparer.OrdinalIgnoreCase);
        var news = Rank(stocks, s => sentiments[s.Ticker].Average, higherIsBetter: true);

        var results = new Dictionary<string, StockScoringResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var stock in stocks)
        {
            var t = stock.Ticker;
            var value = Combine(relativePe.RankOf(t));
            var quality = Combine(roe.RankOf(t), debt.RankOf(t));
            var growth = Combine(epsGrowth.RankOf(t), revenueGrowth.RankOf(t));
            var momentum = Combine(return13.RankOf(t), return26.RankOf(t), return52.RankOf(t));
            var newsScore = Combine(news.RankOf(t));
            var total = Total(value, quality, growth, momentum, newsScore);
            var sentiment = sentiments[t];
            results[t] = new StockScoringResult(
                new StockScore(Round(value), Round(quality), Round(growth), Round(momentum), Round(newsScore), Round(total)),
                sentiment.Average,
                sentiment.Count);
        }
        return results;
    }

    /// <summary>The weighted total of the five sub-scores.</summary>
    public static double Total(double value, double quality, double growth, double momentum, double news) =>
        ValueWeight * value + QualityWeight * quality + GrowthWeight * growth + MomentumWeight * momentum + NewsWeight * news;

    /// <summary>
    /// The weighted average label (-1..+1) of the headlines published in the last
    /// <see cref="NewsWindowDays"/> days, newer ones weighing more; null when there are none.
    /// </summary>
    public static (double? Average, int Count) NewsSentiment(IReadOnlyList<StockNewsItem> news, DateTimeOffset now)
    {
        double weighted = 0, weights = 0;
        var count = 0;
        foreach (var item in news)
        {
            var weight = HeadlineWeight(now - item.PublishedAt);
            if (weight is null) continue;
            weighted += weight.Value * item.Label;
            weights += weight.Value;
            count++;
        }
        return count == 0 ? (null, 0) : (weighted / weights, count);
    }

    /// <summary>
    /// A headline's weight by its age: <see cref="NewestNewsWeight"/> when new, falling linearly to
    /// <see cref="OldestNewsWeight"/> at <see cref="NewsWindowDays"/> days; null when older than that.
    /// A headline dated slightly in the future (clock skew) counts as new.
    /// </summary>
    public static double? HeadlineWeight(TimeSpan age)
    {
        var days = Math.Max(0, age.TotalDays);
        if (days > NewsWindowDays) return null;
        return NewestNewsWeight - (NewestNewsWeight - OldestNewsWeight) * days / NewsWindowDays;
    }

    /// <summary>
    /// Percentile ranks (0-100) of the stocks that have the measure: the worst 0, the best 100,
    /// ties share their average rank, and a lone stock gets 50. Stocks without it are left out.
    /// </summary>
    public static Dictionary<string, double> Rank(
        IReadOnlyList<StockScoringInput> stocks, Func<StockScoringInput, double?> measure, bool higherIsBetter)
    {
        var values = stocks
            .Select(s => (s.Ticker, Value: measure(s)))
            .Where(x => x.Value is { } v && double.IsFinite(v))
            .Select(x => (x.Ticker, Value: higherIsBetter ? x.Value!.Value : -x.Value!.Value))
            .OrderBy(x => x.Value)
            .ToList();

        var ranks = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (values.Count == 1)
        {
            ranks[values[0].Ticker] = Neutral;
            return ranks;
        }

        for (var i = 0; i < values.Count;)
        {
            // Ties: every stock from i to j-1 has the same value, and gets their average position.
            var j = i;
            while (j < values.Count && values[j].Value == values[i].Value) j++;
            var position = (i + j - 1) / 2.0;
            for (var k = i; k < j; k++) ranks[values[k].Ticker] = 100.0 * position / (values.Count - 1);
            i = j;
        }
        return ranks;
    }

    /// <summary>The mean of the ranks the stock has; <see cref="Neutral"/> when it has none.</summary>
    private static double Combine(params double?[] ranks)
    {
        var present = ranks.Where(r => r.HasValue).Select(r => r!.Value).ToList();
        return present.Count == 0 ? Neutral : present.Average();
    }

    private static double? RankOf(this Dictionary<string, double> ranks, string ticker) =>
        ranks.TryGetValue(ticker, out var rank) ? rank : null;

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private static double Round(double score) => Math.Round(score, 2);
}
