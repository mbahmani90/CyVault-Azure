using Azure;
using Azure.Data.Tables;
using CyVault.Api.Balance.Domain;

namespace CyVault.Api.Balance.Data;

/// <summary>
/// One row of the balances table. PartitionKey is the owner's oid, so all of a user's balances sit
/// in one partition that only their own token can reach. RowKey is the balance ID, built by
/// <see cref="BalanceKey"/> so the table itself keeps each partition newest first.
/// </summary>
public sealed class BalanceEntity : ITableEntity
{
    public string PartitionKey { get; set; } = "";
    public string RowKey { get; set; } = "";
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    public string Name { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>
    /// The amount as an invariant decimal string: Table Storage has no decimal type, and a
    /// double would round money. Above zero, with <see cref="Type"/> giving the direction; only
    /// rows stored before the Type column are signed.
    /// </summary>
    public string Amount { get; set; } = "0";

    public string Currency { get; set; } = "";

    /// <summary>
    /// When the purchase or income happened. Unlike Timestamp, it doesn't move when the row is
    /// edited. Null only on rows stored before this column existed.
    /// </summary>
    public DateTimeOffset? Date { get; set; }

    /// <summary>
    /// The caller's card the purchase or income belongs to: a RowKey in the cards table. Empty
    /// only on rows stored before this column existed.
    /// </summary>
    public string CardId { get; set; } = "";

    /// <summary>One of <see cref="BalanceTypes"/>; empty only on rows stored before this column.</summary>
    public string Type { get; set; } = "";

    /// <summary>On a transfer or receive row, the other side's phone number (E.164); else empty.</summary>
    public string Counterparty { get; set; } = "";

    /// <summary>On a transfer or receive row, the transfer it came from; else empty.</summary>
    public string TransferId { get; set; } = "";
}

/// <summary>
/// One user's total per currency and oldest balance date: a row in their own partition, so a single
/// batch can change it together with a balance. Balance IDs can't contain '~', so no route can reach
/// this row.
/// </summary>
public sealed class BalanceTotalsEntity : ITableEntity
{
    /// <summary>Sorts after every balance's RowKey, which starts with a digit.</summary>
    public const string Key = "~totals";

    public string PartitionKey { get; set; } = "";
    public string RowKey { get; set; } = Key;
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    /// <summary>Currency to invariant decimal string, as JSON: a double would round money.</summary>
    public string Totals { get; set; } = "{}";

    /// <summary>When the user's oldest balance happened; null when they have none.</summary>
    public DateTimeOffset? OldestDate { get; set; }

    /// <summary>
    /// How these totals were made. One older than <see cref="CurrentVersion"/> was started before
    /// the balances already stored were counted, so it's rebuilt from them.
    /// </summary>
    public int Version { get; set; }

    public const int CurrentVersion = 1;
}
