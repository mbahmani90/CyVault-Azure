using Azure;
using Azure.Data.Tables;

namespace CyVault.Api.Stock.Data;

/// <summary>
/// One row of the stockdaily table: one stock on one day. PartitionKey is the ticker, RowKey the
/// date (yyyy-MM-dd), so a stock's history sits in one partition, oldest first. Rows are kept.
/// Measures Finnhub didn't have are null (Table Storage leaves the column out).
/// The partition <see cref="LatestPartition"/> holds a copy of each stock's most recent row, with
/// the ticker as RowKey and the day in <see cref="Date"/>, so the stock agent reads one partition
/// instead of every ticker's history.
/// </summary>
public sealed class StockDailyEntity : ITableEntity
{
    public string PartitionKey { get; set; } = "";
    public string RowKey { get; set; } = "";
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    /// <summary>"~" sorts after every ticker and no ticker contains it.</summary>
    public const string LatestPartition = "~latest";

    /// <summary>The day (yyyy-MM-dd) of a <see cref="LatestPartition"/> row; null on the dated rows, whose RowKey is the day.</summary>
    public string? Date { get; set; }

    public string Name { get; set; } = "";

    /// <summary>The GICS sector from the universe list (Finnhub's industry when the list has none).</summary>
    public string Sector { get; set; } = "";

    public double? Price { get; set; }
    public double? PeRatio { get; set; }
    public double? Roe { get; set; }
    public double? DebtToEquity { get; set; }
    public double? EpsGrowth { get; set; }
    public double? RevenueGrowth { get; set; }
    public double? Return13Weeks { get; set; }
    public double? Return26Weeks { get; set; }
    public double? Return52Weeks { get; set; }

    /// <summary>In millions of USD.</summary>
    public double? MarketCap { get; set; }

    /// <summary>The weighted average news label (-1..+1) over the window; null with no news.</summary>
    public double? NewsSentiment { get; set; }

    public int NewsCount { get; set; }

    public double ValueScore { get; set; }
    public double QualityScore { get; set; }
    public double GrowthScore { get; set; }
    public double MomentumScore { get; set; }
    public double NewsScore { get; set; }
    public double TotalScore { get; set; }
}

/// <summary>
/// One row of the stocknews table: a labelled headline. PartitionKey is the ticker, RowKey the
/// published date (yyyy-MM-dd) and Finnhub's news id, so the same headline always gets the same key
/// and a date range is a RowKey range. Rows older than 30 days are deleted by the nightly run.
/// </summary>
public sealed class StockNewsEntity : ITableEntity
{
    public string PartitionKey { get; set; } = "";
    public string RowKey { get; set; } = "";
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    /// <summary>Finnhub's id for the headline.</summary>
    public long NewsId { get; set; }

    public string Headline { get; set; } = "";
    public string Source { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTimeOffset PublishedAt { get; set; }

    /// <summary>The effect on the company: -1 negative, 0 neutral, +1 positive.</summary>
    public int Label { get; set; }
}

/// <summary>
/// The ECB's latest euro reference rates, one row in the stockdaily table: PartitionKey
/// <see cref="Partition"/>, RowKey <see cref="Row"/> (the base currency). Replaced by every nightly run
/// that fetches them; the stock agent's illustrate_allocation reads it.
/// </summary>
public sealed class StockFxEntity : ITableEntity
{
    /// <summary>"~" sorts after every ticker and no ticker contains it, like <see cref="StockDailyEntity.LatestPartition"/>.</summary>
    public const string Partition = "~fx";

    public const string Row = "EUR";

    public string PartitionKey { get; set; } = Partition;
    public string RowKey { get; set; } = Row;
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    /// <summary>The ECB's date of the rates (yyyy-MM-dd).</summary>
    public string Date { get; set; } = "";

    /// <summary>Currency → units per euro, as JSON, e.g. {"USD":1.0812,"GBP":0.8321}.</summary>
    public string Rates { get; set; } = "{}";
}

/// <summary>The stockdaily and stocknews tables, so DI can tell them from the other tables.</summary>
public sealed record StockTables(TableClient Daily, TableClient News);
