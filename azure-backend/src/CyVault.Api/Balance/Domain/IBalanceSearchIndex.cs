namespace CyVault.Api.Balance.Domain;

/// <summary>
/// The searchable copy of the user's balances. A failure here never fails the request: the stored
/// balance is the source of truth, and it's indexed again on its next save.
/// </summary>
public interface IBalanceSearchIndex
{
    Task SaveAsync(BalanceRecord balance, CancellationToken cancellationToken);

    /// <summary>Removing a balance that isn't in the index does nothing.</summary>
    Task DeleteAsync(string oid, string id, CancellationToken cancellationToken);
}
