namespace CyVault.Api.Balance.Domain.UseCases;

/// <summary>The user's balances, newest first: all of them, or a page at a time.</summary>
public sealed class ListBalances(IBalanceRepository repository)
{
    public Task<IReadOnlyList<BalanceRecord>> AllAsync(string oid, CancellationToken cancellationToken) =>
        repository.ListAllAsync(oid, cancellationToken);

    public Task<BalancePage> PageAsync(
        string oid, int pageSize, string? continuationToken, CancellationToken cancellationToken) =>
        repository.ListPageAsync(oid, pageSize, continuationToken, cancellationToken);
}
