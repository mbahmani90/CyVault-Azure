namespace CyVault.Api.Card.Domain.UseCases;

/// <summary>
/// Deletes a card and frees its phone number. Deleting a card that isn't there is still a success:
/// the result is the same.
/// </summary>
public sealed class DeleteCard(ICardRepository cards, IPhoneLinks phoneLinks)
{
    public async Task RunAsync(string oid, string id, CancellationToken cancellationToken)
    {
        var existing = await cards.GetAsync(oid, id, cancellationToken);
        if (existing is null) return;

        await cards.DeleteAsync(oid, id, cancellationToken);
        await phoneLinks.UnlinkAsync(existing.PhoneNumber, new PhoneLink(oid, id), cancellationToken);
    }
}
