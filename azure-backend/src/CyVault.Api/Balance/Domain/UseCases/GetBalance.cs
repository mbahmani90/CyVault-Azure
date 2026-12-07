namespace CyVault.Api.Balance.Domain.UseCases;

/// <summary>One of the user's balances; null when they have none with that ID.</summary>
public sealed class GetBalance(IBalanceRepository repository)
{
    public Task<BalanceRecord?> RunAsync(string oid, string id, CancellationToken cancellationToken) =>
        repository.GetAsync(oid, id, cancellationToken);
}
