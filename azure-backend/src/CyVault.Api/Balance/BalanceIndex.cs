using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Core.Serialization;
using Azure.Identity;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using CyVault.Api.Assistant;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Balance;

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
    [VectorSearchField(VectorSearchDimensions = BalanceIndex.Dimensions, VectorSearchProfileName = BalanceIndex.VectorProfile)]
    public float[]? Vector { get; set; }
}

/// <summary>
/// Keeps the AI Search index in step with the balances table: <see cref="BalanceWriter"/> calls it
/// after every save and delete. A failure here never fails the request (the table write already
/// happened); it's logged, and the balance is indexed again on its next save.
/// </summary>
public sealed class BalanceIndex(
    SearchIndexClient? indexes, string indexName, TextEmbeddings embeddings, ILogger<BalanceIndex> logger)
{
    public const int Dimensions = 1536;
    public const string VectorProfile = "balance-vectors";
    private const string VectorAlgorithm = "balance-hnsw";

    /// <summary>camelCase field names in the index, the same as the API's JSON.</summary>
    public static readonly JsonObjectSerializer Serializer = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    });

    private readonly SearchClient? search = indexes?.GetSearchClient(indexName);
    private Task? indexReady;

    public async Task SaveAsync(BalanceEntity balance, CancellationToken cancellationToken)
    {
        if (search is null) return;

        var document = new BalanceSearchDocument
        {
            Id = KeyOf(balance.PartitionKey, balance.RowKey),
            Oid = balance.PartitionKey,
            BalanceId = balance.RowKey,
            Name = balance.Name,
            Description = balance.Description,
            Amount = balance.Amount,
            Currency = balance.Currency,
            Type = balance.Type,
            Date = balance.Date,
            Vector = await embeddings.TryEmbedAsync($"{balance.Name}\n{balance.Description}".Trim(), cancellationToken),
        };

        await TryAsync("index", balance.RowKey, async () =>
        {
            await EnsureIndexAsync(cancellationToken);
            // Upload replaces the whole document, so an old vector never outlives a new text.
            await search.UploadDocumentsAsync([document], cancellationToken: cancellationToken);
        });
    }

    /// <summary>Removing a balance that isn't in the index does nothing.</summary>
    public async Task DeleteAsync(string oid, string rowKey, CancellationToken cancellationToken)
    {
        if (search is null) return;

        await TryAsync("remove", rowKey, async () =>
        {
            await EnsureIndexAsync(cancellationToken);
            await search.DeleteDocumentsAsync("id", [KeyOf(oid, rowKey)], cancellationToken: cancellationToken);
        });
    }

    private static string KeyOf(string oid, string rowKey) => $"{oid}_{rowKey}";

    private async Task TryAsync(string action, string rowKey, Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (Exception e) when (e is RequestFailedException or AuthenticationFailedException)
        {
            logger.LogWarning(e, "Couldn't {Action} balance {Id} in the search index", action, rowKey);
        }
    }

    // Bicep can't create indexes, so the first save or delete of each instance creates or updates it
    // from BalanceSearchDocument. A failed attempt is tried again next time.
    private Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        var ready = indexReady ??= CreateOrUpdateIndexAsync(cancellationToken);
        if (ready.IsFaulted || ready.IsCanceled) ready = indexReady = CreateOrUpdateIndexAsync(cancellationToken);
        return ready;
    }

    private async Task CreateOrUpdateIndexAsync(CancellationToken cancellationToken)
    {
        var index = new SearchIndex(indexName)
        {
            Fields = new FieldBuilder { Serializer = Serializer }.Build(typeof(BalanceSearchDocument)),
            VectorSearch = new VectorSearch
            {
                Profiles = { new VectorSearchProfile(VectorProfile, VectorAlgorithm) },
                Algorithms =
                {
                    new HnswAlgorithmConfiguration(VectorAlgorithm)
                    {
                        Parameters = new HnswParameters { Metric = VectorSearchAlgorithmMetric.Cosine },
                    },
                },
            },
        };
        await indexes!.CreateOrUpdateIndexAsync(index, cancellationToken: cancellationToken);
    }
}
