namespace CyVault.Api.Stock.Domain;

/// <summary>Picks the headlines that still need a label, so last night's labels are reused, not paid for again.</summary>
public static class StockNewsDedup
{
    /// <summary>
    /// The fetched headlines whose Finnhub id isn't stored yet, each once, without empty ones, the
    /// newest <paramref name="max"/> of them, newest first. The rest wait: if they are still in the
    /// window tomorrow and newer ones don't crowd them out, they get their turn then.
    /// </summary>
    public static IReadOnlyList<StockHeadline> NewHeadlines(
        IReadOnlyList<StockHeadline> fetched, IReadOnlyList<StockNewsItem> stored, int max)
    {
        var known = stored.Select(s => s.Id).ToHashSet();
        return fetched
            .Where(h => !string.IsNullOrWhiteSpace(h.Headline) && !known.Contains(h.Id))
            .DistinctBy(h => h.Id)
            .OrderByDescending(h => h.PublishedAt)
            .Take(max)
            .ToList();
    }
}
