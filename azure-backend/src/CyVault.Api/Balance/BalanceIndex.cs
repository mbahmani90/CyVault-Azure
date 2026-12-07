using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Core.Serialization;
using Azure.Identity;
using Azure.Search.Documents;
using Azure.Search.Documents.Indexes;
using Azure.Search.Documents.Indexes.Models;
using Azure.Search.Documents.Models;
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

    /// <summary>Most matches one search returns: enough to sum a topic over a few months.</summary>
    public const int MaxMatches = 100;

    /// <summary>
    /// Below this cosine similarity a balance isn't counted as a match. A starting value for
    /// text-embedding-3-small, to tune with real questions: the model still checks every match.
    /// </summary>
    public const double MinSimilarity = 0.30;

    /// <summary>
    /// The user's balances closest in meaning to <paramref name="text"/> ("fruit" finds "banana"),
    /// most similar first, optionally only between two dates. Always only the user's own: the oid
    /// filter comes from the token, never from the model.
    /// </summary>
    public async Task<IReadOnlyList<BalanceSearchDocument>> SearchAsync(
        string oid, string text, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        if (search is null) throw new InvalidOperationException("No search service is configured.");
        var vector = await embeddings.TryEmbedAsync(text, cancellationToken)
            ?? throw new InvalidOperationException("Couldn't embed the search text.");

        var filters = new List<string> { SearchFilter.Create($"oid eq {oid}") };
        if (from is { } start) filters.Add(SearchFilter.Create($"date ge {start}"));
        if (to is { } end) filters.Add(SearchFilter.Create($"date le {end}"));

        var options = new SearchOptions
        {
            Filter = string.Join(" and ", filters),
            Size = MaxMatches,
            VectorSearch = new VectorSearchOptions
            {
                // The filter runs first, so the nearest neighbours are all the user's own.
                FilterMode = VectorFilterMode.PreFilter,
                Queries = { new VectorizedQuery(vector) { KNearestNeighborsCount = MaxMatches, Fields = { "vector" } } },
            },
        };
        options.Select.Add("balanceId");
        options.Select.Add("name");
        options.Select.Add("description");
        options.Select.Add("amount");
        options.Select.Add("currency");
        options.Select.Add("type");
        options.Select.Add("date");

        await EnsureIndexAsync(cancellationToken);
        var response = await search.SearchAsync<BalanceSearchDocument>(searchText: null, options, cancellationToken);
        var matches = new List<BalanceSearchDocument>();
        await foreach (var result in response.Value.GetResultsAsync())
        {
            if (result.Score is { } score && SimilarityOf(score) >= MinSimilarity) matches.Add(result.Document);
        }
        return matches;
    }

    // For cosine, AI Search scores a vector match as 1 / (1 + distance), with distance = 1 - similarity.
    private static double SimilarityOf(double score) => 2 - 1 / score;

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
