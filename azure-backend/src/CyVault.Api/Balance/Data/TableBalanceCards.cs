using CyVault.Api.Balance.Domain;
using CyVault.Api.Card;

namespace CyVault.Api.Balance.Data;

/// <summary>Looks a card up in the cards table, in the user's own partition only.</summary>
public sealed class TableBalanceCards(CardTables cardTables) : IBalanceCards
{
    public async Task<bool> IsOwnedAsync(string oid, string cardId, CancellationToken cancellationToken)
    {
        var card = await cardTables.Cards.GetEntityIfExistsAsync<CardEntity>(
            oid, cardId, select: ["RowKey"], cancellationToken: cancellationToken);
        return card.HasValue;
    }
}
