using Azure.Search.Documents.Indexes;

namespace CyVault.Api.Balance.Data;

/// <summary>
/// One balance in the AI Search index: the searchable copy of a balances-table row, with the vector
/// of its name and description. The table stays the source of truth; this copy exists only so
/// AI Search can find balances by meaning ("fruit" finds "banana").
/// </summary>
public sealed class BalanceSearchDocument
{
    /// <summary>oid + "_" + the balance ID: unique across users, and only letters, digits, '-' and '_'.</summary>
    [SimpleField(IsKey = true)]
    public string Id { get; set; } = "";

    /// <summary>The owner. Every search filters on it, so a user only ever finds their own balances.</summary>
    [SimpleField(IsFilterable = true)]
    public string Oid { get; set; } = "";

    /// <summary>The balance's RowKey, to read the row back from the table.</summary>
    [SimpleField]
    public string BalanceId { get; set; } = "";

    [SearchableField]
    public string Name { get; set; } = "";

    [SearchableField]
    public string Description { get; set; } = "";

    /// <summary>Invariant decimal string, as in the table: a double would round money.</summary>
    [SimpleField]
    public string Amount { get; set; } = "0";

    [SimpleField(IsFilterable = true)]
    public string Currency { get; set; } = "";

    [SimpleField(IsFilterable = true)]
    public string Type { get; set; } = "";

    [SimpleField(IsFilterable = true, IsSortable = true)]
    public DateTimeOffset? Date { get; set; }

    /// <summary>The name and description as 1536 numbers; null when embedding failed.</summary>
    [VectorSearchField(VectorSearchDimensions = AiSearchBalanceIndex.Dimensions, VectorSearchProfileName = AiSearchBalanceIndex.VectorProfile)]
    public float[]? Vector { get; set; }
}
