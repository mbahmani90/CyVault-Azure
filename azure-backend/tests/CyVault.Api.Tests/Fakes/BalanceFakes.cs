using CyVault.Api.Balance.Domain;

namespace CyVault.Api.Tests.Fakes;

/// <summary>Balances kept in memory, ordered by ID like the table, counting the reads.</summary>
public sealed class FakeBalanceRepository : IBalanceRepository
{
    private readonly SortedDictionary<(string Oid, string Id), BalanceRecord> rows = new();

    public int Reads { get; private set; }

    public void Add(BalanceRecord balance) => rows[(balance.Oid, balance.Id)] = balance with { UpdatedAt = DateTimeOffset.UtcNow };

    public bool Contains(string oid, string id) => rows.ContainsKey((oid, id));

    public Task<IReadOnlyList<BalanceRecord>> ListAllAsync(string oid, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<BalanceRecord>>(Of(oid).ToList());

    public Task<BalancePage> ListPageAsync(
        string oid, int pageSize, string? continuationToken, CancellationToken cancellationToken)
    {
        var start = continuationToken is null ? 0 : int.Parse(continuationToken);
        var items = Of(oid).Skip(start).Take(pageSize).ToList();
        var next = start + items.Count < Of(oid).Count() ? (start + items.Count).ToString() : null;
        return Task.FromResult(new BalancePage(items, next));
    }

    public Task<BalanceRecord?> GetAsync(string oid, string id, CancellationToken cancellationToken)
    {
        Reads++;
        return Task.FromResult(rows.GetValueOrDefault((oid, id)));
    }

    public Task<BalanceTotals> GetTotalsAsync(string oid, CancellationToken cancellationToken)
    {
        var amounts = Of(oid)
            .GroupBy(b => b.Currency)
            .ToDictionary(g => g.Key, g => g.Sum(b => b.SignedAmount));
        var oldest = Of(oid).Min(b => b.Date);
        return Task.FromResult(new BalanceTotals(amounts, oldest));
    }

    public Task SaveAsync(BalanceRecord balance, string? replacesId, CancellationToken cancellationToken)
    {
        if (replacesId is not null) rows.Remove((balance.Oid, replacesId));
        Add(balance);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string oid, string id, CancellationToken cancellationToken)
    {
        rows.Remove((oid, id));
        return Task.CompletedTask;
    }

    public Task DeleteManyAsync(string oid, IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        foreach (var id in ids) rows.Remove((oid, id));
        return Task.CompletedTask;
    }

    private IEnumerable<BalanceRecord> Of(string oid) =>
        rows.Where(r => r.Key.Oid == oid).OrderBy(r => r.Key.Id, StringComparer.Ordinal).Select(r => r.Value);
}

/// <summary>The search index as a dictionary of documents by owner and ID.</summary>
public sealed class FakeBalanceSearchIndex : IBalanceSearchIndex
{
    public Dictionary<(string Oid, string Id), BalanceRecord> Documents { get; } = [];

    public Task SaveAsync(BalanceRecord balance, CancellationToken cancellationToken)
    {
        Documents[(balance.Oid, balance.Id)] = balance;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string oid, string id, CancellationToken cancellationToken)
    {
        Documents.Remove((oid, id));
        return Task.CompletedTask;
    }
}

/// <summary>Each user owns only the cards listed for them.</summary>
public sealed class FakeBalanceCards(params (string Oid, string CardId)[] owned) : IBalanceCards
{
    public Task<bool> IsOwnedAsync(string oid, string cardId, CancellationToken cancellationToken) =>
        Task.FromResult(owned.Contains((oid, cardId)));
}
