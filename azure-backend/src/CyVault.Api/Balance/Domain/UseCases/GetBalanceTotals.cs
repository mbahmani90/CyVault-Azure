namespace CyVault.Api.Balance.Domain.UseCases;

/// <summary>The user's totals and oldest balance date, kept up to date by every balance write.</summary>
public sealed class GetBalanceTotals(IBalanceRepository repository)
{
    public Task<BalanceTotals> RunAsync(string oid, CancellationToken cancellationToken) =>
        repository.GetTotalsAsync(oid, cancellationToken);
}
