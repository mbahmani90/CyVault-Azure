using CyVault.Api.Balance.Domain;
using CyVault.Api.Card.Domain;

namespace CyVault.Api.Balance.Data;

/// <summary>Looks the card up in the cards table, through the Card feature, in the user's own partition only.</summary>
public sealed class TableBalanceCards(ICardRepository cards) : IBalanceCards
{
    public Task<bool> IsOwnedAsync(string oid, string cardId, CancellationToken cancellationToken) =>
        cards.ExistsAsync(oid, cardId, cancellationToken);
}
