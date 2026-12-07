namespace CyVault.Api.Balance.Domain;

/// <summary>The cards a balance may belong to.</summary>
public interface IBalanceCards
{
    /// <summary>Whether the card is one of the user's own.</summary>
    Task<bool> IsOwnedAsync(string oid, string cardId, CancellationToken cancellationToken);
}
