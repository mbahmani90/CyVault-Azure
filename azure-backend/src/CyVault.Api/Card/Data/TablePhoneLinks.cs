using Azure;
using Azure.Data.Tables;
using CyVault.Api.Card.Domain;

namespace CyVault.Api.Card.Data;

/// <summary>
/// The phones table: the E.164 number is the PartitionKey and the RowKey is empty, so adding a
/// number that's already linked fails.
/// </summary>
public sealed class TablePhoneLinks(CardTables tables) : IPhoneLinks
{
    public async Task<PhoneLink?> GetAsync(string phoneNumber, CancellationToken cancellationToken)
    {
        var entity = await tables.Phones.GetEntityIfExistsAsync<PhoneEntity>(
            phoneNumber, "", cancellationToken: cancellationToken);
        return entity.HasValue ? new PhoneLink(entity.Value!.Oid, entity.Value.CardId) : null;
    }

    public async Task<bool> TryLinkAsync(string phoneNumber, PhoneLink link, CancellationToken cancellationToken)
    {
        try
        {
            await tables.Phones.AddEntityAsync(
                new PhoneEntity { PartitionKey = phoneNumber, RowKey = "", Oid = link.Oid, CardId = link.CardId },
                cancellationToken);
            return true;
        }
        catch (RequestFailedException e) when (e.Status == 409)
        {
            var stored = await tables.Phones.GetEntityAsync<PhoneEntity>(phoneNumber, "", cancellationToken: cancellationToken);
            return stored.Value.Oid == link.Oid && stored.Value.CardId == link.CardId;
        }
    }

    public async Task UnlinkAsync(string phoneNumber, PhoneLink link, CancellationToken cancellationToken)
    {
        var stored = await tables.Phones.GetEntityIfExistsAsync<PhoneEntity>(
            phoneNumber, "", cancellationToken: cancellationToken);
        if (!stored.HasValue || stored.Value!.Oid != link.Oid || stored.Value.CardId != link.CardId) return;

        try
        {
            // The ETag makes sure the row is deleted as read, not after someone else re-linked it.
            await tables.Phones.DeleteEntityAsync(phoneNumber, "", stored.Value.ETag, cancellationToken);
        }
        catch (RequestFailedException e) when (e.Status is 404 or 412)
        {
            // Already removed or re-linked: nothing left to undo.
        }
    }
}
