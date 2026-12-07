namespace CyVault.Api.Card.Domain;

/// <summary>Where cards are kept, each in its owner's own space.</summary>
public interface ICardRepository
{
    /// <summary>All the user's cards, in no particular order.</summary>
    Task<IReadOnlyList<CardRecord>> ListAsync(string oid, CancellationToken cancellationToken);

    Task<CardRecord?> GetAsync(string oid, string id, CancellationToken cancellationToken);

    /// <summary>Whether the user has a card with this ID, without reading the card itself.</summary>
    Task<bool> ExistsAsync(string oid, string id, CancellationToken cancellationToken);

    /// <summary>Stores the card, replacing one with the same ID.</summary>
    Task SaveAsync(CardRecord card, CancellationToken cancellationToken);

    Task DeleteAsync(string oid, string id, CancellationToken cancellationToken);
}
