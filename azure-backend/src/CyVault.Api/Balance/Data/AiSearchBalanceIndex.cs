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
using CyVault.Api.Balance.Domain;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Balance.Data;

/// <summary>Finds a user's balances by meaning, for the assistant's search_balances tool.</summary>
public interface ISemanticBalanceSearch
{
    /// <summary>
    /// The user's balances closest in meaning to <paramref name="text"/>, most similar first; with no
    /// text, all of them, newest first. At most <see cref="AiSearchBalanceIndex.MaxMatches"/>, optionally
    /// only between two dates and only of the given <paramref name="types"/>.
    /// </summary>
    Task<IReadOnlyList<BalanceSearchDocument>> SearchAsync(
        string oid, string? text, DateTimeOffset? from, DateTimeOffset? to, IReadOnlyCollection<string>? types,
        CancellationToken cancellationToken);
}

/// <summary>
/// The AI Search index of balances, kept in step with the balances table: the balance use cases
/// call it after every save and delete. A failure here never fails the request (the table write already
/// happened); it's logged, and the balance is indexed again on its next save.
/// </summary>
public sealed class AiSearchBalanceIndex(
    SearchIndexClient? indexes, string indexName, TextEmbeddings embeddings, ILogger<AiSearchBalanceIndex> logger)
    : IBalanceSearchIndex, ISemanticBalanceSearch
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

    public async Task SaveAsync(BalanceRecord balance, CancellationToken cancellationToken)
    {
        if (search is null) return;

        var vector = await embeddings.TryEmbedAsync($"{balance.Name}\n{balance.Description}".Trim(), cancellationToken);
        var document = BalanceSearchMapper.ToDocument(balance, vector);

        await TryAsync("index", balance.Id, async () =>
        {
            await EnsureIndexAsync(cancellationToken);
            // Upload replaces the whole document, so an old vector never outlives a new text.
            await search.UploadDocumentsAsync([document], cancellationToken: cancellationToken);
        });
    }

    /// <summary>Removing a balance that isn't in the index does nothing.</summary>
    public async Task DeleteAsync(string oid, string id, CancellationToken cancellationToken)
    {
        if (search is null) return;

        await TryAsync("remove", id, async () =>
        {
            await EnsureIndexAsync(cancellationToken);
            await search.DeleteDocumentsAsync("id", [BalanceSearchMapper.KeyOf(oid, id)], cancellationToken: cancellationToken);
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
    /// most similar first; with no text, all of them, newest first ("everything I spent in October").
    /// Optionally only between two dates and only of some types. Always only the user's own: the oid
    /// filter comes from the token, never from the model.
    /// </summary>
    public async Task<IReadOnlyList<BalanceSearchDocument>> SearchAsync(
        string oid, string? text, DateTimeOffset? from, DateTimeOffset? to, IReadOnlyCollection<string>? types,
        CancellationToken cancellationToken)
    {
        if (search is null) throw new InvalidOperationException("No search service is configured.");

        var filters = new List<string> { SearchFilter.Create($"oid eq {oid}") };
        if (from is { } start) filters.Add(SearchFilter.Create($"date ge {start}"));
        if (to is { } end) filters.Add(SearchFilter.Create($"date le {end}"));
        if (types is { Count: > 0 })
            filters.Add("(" + string.Join(" or ", types.Select(type => SearchFilter.Create($"type eq {type}"))) + ")");

        var options = new SearchOptions { Filter = string.Join(" and ", filters), Size = MaxMatches };
        var byMeaning = !string.IsNullOrWhiteSpace(text);
        if (byMeaning)
        {
            var vector = await embeddings.TryEmbedAsync(text!, cancellationToken)
                ?? throw new InvalidOperationException("Couldn't embed the search text.");
            options.VectorSearch = new VectorSearchOptions
            {
                // The filter runs first, so the nearest neighbours are all the user's own.
                FilterMode = VectorFilterMode.PreFilter,
                Queries = { new VectorizedQuery(vector) { KNearestNeighborsCount = MaxMatches, Fields = { "vector" } } },
            };
        }
        else
        {
            options.OrderBy.Add("date desc");
        }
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
            // Without a text every balance the filter lets through is a match.
            if (!byMeaning || (result.Score is { } score && SimilarityOf(score) >= MinSimilarity))
                matches.Add(result.Document);
        }
        return matches;
    }

    // For cosine, AI Search scores a vector match as 1 / (1 + distance), with distance = 1 - similarity.
    private static double SimilarityOf(double score) => 2 - 1 / score;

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
