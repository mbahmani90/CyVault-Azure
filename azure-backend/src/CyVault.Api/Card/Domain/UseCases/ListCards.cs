namespace CyVault.Api.Card.Domain.UseCases;

/// <summary>The user's cards, newest first; the ID breaks ties so the order is stable.</summary>
public sealed class ListCards(ICardRepository cards)
{
    public async Task<IReadOnlyList<CardRecord>> RunAsync(string oid, CancellationToken cancellationToken) =>
        (await cards.ListAsync(oid, cancellationToken))
            .OrderByDescending(c => c.CreatedAt)
            .ThenBy(c => c.Id, StringComparer.Ordinal)
            .ToList();
}
