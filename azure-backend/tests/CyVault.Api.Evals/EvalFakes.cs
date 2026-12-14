using System.Collections.Concurrent;
using CyVault.Api.Assistant;
using CyVault.Api.Balance.Data;
using CyVault.Api.Balance.Domain;
using OpenAI.Chat;

namespace CyVault.Api.Evals;

/// <summary>Always the same moment: noon UTC on the eval file's "today".</summary>
public sealed class FixedClock(DateOnly today) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => new(today, new TimeOnly(12, 0), TimeSpan.Zero);
}

/// <summary>The seeded balances, read the way the table is: by owner and ID only.</summary>
public sealed class InMemoryBalanceRepository(IReadOnlyList<BalanceRecord> balances) : IBalanceRepository
{
    private readonly Dictionary<(string Oid, string Id), BalanceRecord> byKey =
        balances.ToDictionary(b => (b.Oid, b.Id));

    public Task<BalanceRecord?> GetAsync(string oid, string id, CancellationToken cancellationToken) =>
        Task.FromResult(byKey.GetValueOrDefault((oid, id)));

    public Task<IReadOnlyList<BalanceRecord>> ListAllAsync(string oid, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BalanceRecord>>(balances.Where(b => b.Oid == oid).ToList());

    public Task<BalancePage> ListPageAsync(string oid, int pageSize, string? continuationToken, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<BalanceTotals> GetTotalsAsync(string oid, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task SaveAsync(BalanceRecord balance, string? replacesId, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The assistant's tools only read.");

    public Task DeleteAsync(string oid, string id, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The assistant's tools only read.");

    public Task DeleteManyAsync(string oid, IReadOnlyCollection<string> ids, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The assistant's tools only read.");
}

/// <summary>
/// AI Search's vector query, in memory: the same embedding model, the same owner, date and type filters,
/// the same similarity cut-off and match limit. Vectors are cached for the whole run, so each text
/// is embedded once.
/// </summary>
public sealed class InMemorySemanticSearch(IReadOnlyList<BalanceRecord> balances, TextEmbeddings embeddings)
    : ISemanticBalanceSearch
{
    private static readonly ConcurrentDictionary<string, Lazy<Task<float[]>>> Vectors = new();

    public async Task<IReadOnlyList<BalanceSearchDocument>> SearchAsync(
        string oid, IReadOnlyList<string> texts, DateTimeOffset? from, DateTimeOffset? to, IReadOnlyCollection<string>? types,
        CancellationToken cancellationToken)
    {
        var candidates = balances.Where(b =>
            b.Oid == oid && (from is null || b.Date >= from) && (to is null || b.Date <= to) &&
            (types is not { Count: > 0 } || types.Contains(b.Type)));

        // Without a text, every balance the filters let through, newest first.
        if (texts.Count == 0)
        {
            return candidates
                .OrderByDescending(b => b.Date)
                .Take(AiSearchBalanceIndex.MaxMatches)
                .Select(b => BalanceSearchMapper.ToDocument(b, null))
                .ToList();
        }

        // Each text on its own, merged as AI Search's results are: each balance once, at its best.
        var scored = new List<(BalanceSearchDocument Document, double Similarity)>();
        foreach (var text in texts)
        {
            var query = await VectorOfAsync(text, cancellationToken);
            foreach (var balance in candidates)
            {
                var vector = await VectorOfAsync($"{balance.Name}\n{balance.Description}".Trim(), cancellationToken);
                scored.Add((BalanceSearchMapper.ToDocument(balance, vector), Cosine(query, vector)));
            }
        }
        return AiSearchBalanceIndex.BestMatches(scored);
    }

    private async Task<float[]> VectorOfAsync(string text, CancellationToken cancellationToken)
    {
        var lazy = Vectors.GetOrAdd(text, t => new Lazy<Task<float[]>>(async () =>
            await embeddings.TryEmbedAsync(t, cancellationToken)
                ?? throw new InvalidOperationException("Couldn't embed the search text.")));
        try
        {
            return await lazy.Value;
        }
        catch
        {
            Vectors.TryRemove(text, out _);
            throw;
        }
    }

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0, normA = 0, normB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }
        return dot / (Math.Sqrt(normA) * Math.Sqrt(normB));
    }
}

/// <summary>One tool call the model made, with what the tool sent back.</summary>
public sealed record ToolCallRecord(string Name, string Arguments, string Result);

/// <summary>
/// Runs the real tools and keeps every call, in the order they finished. The calls of one round run
/// at the same time (AgentLoop), so adding is locked; rounds still come one after the other.
/// </summary>
public sealed class RecordingToolRunner(IAssistantToolRunner inner) : IAssistantToolRunner
{
    private readonly List<ToolCallRecord> calls = [];
    private readonly Lock gate = new();

    public IReadOnlyList<ToolCallRecord> Calls
    {
        get
        {
            lock (gate) return calls.ToList();
        }
    }

    public async Task<string> RunAsync(string oid, ChatToolCall call, CancellationToken cancellationToken)
    {
        var result = await inner.RunAsync(oid, call, cancellationToken);
        lock (gate) calls.Add(new ToolCallRecord(call.FunctionName, call.FunctionArguments.ToString(), result));
        return result;
    }
}
