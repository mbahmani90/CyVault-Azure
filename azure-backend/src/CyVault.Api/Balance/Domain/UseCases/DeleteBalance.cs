namespace CyVault.Api.Balance.Domain.UseCases;

/// <summary>
/// Deletes a balance (with its share of the user's totals), then removes it from the search index.
/// Deleting one that isn't there is still a success: the result is the same.
/// </summary>
public sealed class DeleteBalance(IBalanceRepository repository, IBalanceSearchIndex index)
{
    public async Task RunAsync(string oid, string id, CancellationToken cancellationToken)
    {
        await repository.DeleteAsync(oid, id, cancellationToken);
        await index.DeleteAsync(oid, id, cancellationToken);
    }

    /// <summary>Deletes the balances in one write, all of them or none, then removes each from the index.</summary>
    public async Task RunManyAsync(string oid, IReadOnlyCollection<string> ids, CancellationToken cancellationToken)
    {
        await repository.DeleteManyAsync(oid, ids, cancellationToken);
        foreach (var id in ids.Distinct()) await index.DeleteAsync(oid, id, cancellationToken);
    }
}
