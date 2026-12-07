namespace CyVault.Api.Balance.Domain;

/// <summary>
/// Where balances are kept, with each user's totals. Every save and delete changes the balance and
/// the totals together, so the totals can't fall behind.
/// </summary>
public interface IBalanceRepository
{
    /// <summary>Most balances one page can hold.</summary>
    const int MaxPageSize = 1000;

    /// <summary>All the user's balances, newest first.</summary>
    Task<IReadOnlyList<BalanceRecord>> ListAllAsync(string oid, CancellationToken cancellationToken);

    /// <summary>One page of the user's balances, newest first, from where the token left off.</summary>
    Task<BalancePage> ListPageAsync(string oid, int pageSize, string? continuationToken, CancellationToken cancellationToken);

    Task<BalanceRecord?> GetAsync(string oid, string id, CancellationToken cancellationToken);

    Task<BalanceTotals> GetTotalsAsync(string oid, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the balance, replacing one with the same ID. With <paramref name="replacesId"/>, that
    /// balance is removed in the same write: how a balance moves when its date, and so its ID, changes.
    /// </summary>
    Task SaveAsync(BalanceRecord balance, string? replacesId, CancellationToken cancellationToken);

    /// <summary>Deleting a balance that isn't there does nothing.</summary>
    Task DeleteAsync(string oid, string id, CancellationToken cancellationToken);
}
