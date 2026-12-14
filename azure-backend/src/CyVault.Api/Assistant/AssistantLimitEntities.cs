using Azure;
using Azure.Data.Tables;

namespace CyVault.Api.Assistant;

/// <summary>
/// A user's question counters in the assistantlimits table: PartitionKey is the user's oid, RowKey
/// is always <c>requests</c>. The row is reused: when the minute or the day it counts has passed, its
/// count starts again from 0, so each user has one row and nothing old piles up. It also holds the
/// request ids of the last 10 minutes, for the duplicate check. All three are checked and written in
/// one ETag-guarded update, so parallel requests can't slip past.
/// </summary>
public sealed class AssistantRequestCounterEntity : ITableEntity
{
    public const string Row = "requests";

    public string PartitionKey { get; set; } = "";
    public string RowKey { get; set; } = Row;
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    /// <summary>The UTC minute <see cref="MinuteCount"/> counts, as yyyyMMddHHmm.</summary>
    public string MinuteBucket { get; set; } = "";

    public int MinuteCount { get; set; }

    /// <summary>The UTC day <see cref="DayCount"/> counts, as yyyyMMdd.</summary>
    public string DayBucket { get; set; } = "";

    public int DayCount { get; set; }

    /// <summary>JSON: <c>[{ id, at }]</c>, the request ids seen in the duplicate window, oldest first.</summary>
    public string RecentRequests { get; set; } = "[]";
}

/// <summary>
/// A user's token counter in the assistantlimits table: PartitionKey is the user's oid, RowKey is
/// always <c>tokens</c>. Reused like <see cref="AssistantRequestCounterEntity"/>: a new UTC day starts
/// it again from 0.
/// </summary>
public sealed class AssistantTokenCounterEntity : ITableEntity
{
    public const string Row = "tokens";

    public string PartitionKey { get; set; } = "";
    public string RowKey { get; set; } = Row;
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    /// <summary>The UTC day <see cref="Tokens"/> counts, as yyyyMMdd.</summary>
    public string DayBucket { get; set; } = "";

    /// <summary>Total tokens (input and output, the lead and every sub-agent) of the day's answers.</summary>
    public long Tokens { get; set; }
}

/// <summary>The assistantlimits table, kept apart from the other tables in DI.</summary>
public sealed record AssistantLimitsTable(TableClient Client);
