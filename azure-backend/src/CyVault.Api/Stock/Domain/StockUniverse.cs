namespace CyVault.Api.Stock.Domain;

/// <summary>
/// The stocks the nightly run scores: the S&amp;P 500 list in Stock/Data/sp500.csv, embedded in the
/// assembly. Where it came from and when to refresh it is in the file's header.
/// </summary>
public static class StockUniverse
{
    private const string ResourceName = "CyVault.Api.Stock.Data.sp500.csv";

    private static readonly Lazy<IReadOnlyList<StockListing>> sp500 = new(() =>
    {
        using var stream = typeof(StockUniverse).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource {ResourceName} is missing.");
        using var reader = new StreamReader(stream);
        return Parse(reader);
    });

    public static IReadOnlyList<StockListing> SP500 => sp500.Value;

    /// <summary>
    /// Reads <c>ticker,name,sector</c> lines after a header line. Blank lines and lines starting
    /// with '#' are skipped, tickers are upper-cased, and a ticker listed twice is kept once.
    /// </summary>
    public static IReadOnlyList<StockListing> Parse(TextReader reader)
    {
        var listings = new List<StockListing>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var headerSeen = false;
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (!headerSeen)
            {
                headerSeen = true;
                continue;
            }

            var parts = line.Split(',');
            var ticker = parts[0].Trim().ToUpperInvariant();
            if (ticker.Length == 0 || !seen.Add(ticker)) continue;
            listings.Add(new StockListing(
                ticker,
                parts.Length > 1 ? parts[1].Trim() : ticker,
                parts.Length > 2 ? parts[2].Trim() : ""));
        }
        return listings;
    }
}
