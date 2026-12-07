using Azure;
using Azure.Data.Tables;
using CyVault.Api.Card.Domain;

namespace CyVault.Api.Card.Data;

/// <summary>The cards table: one partition per user, keyed by their oid.</summary>
public sealed class TableCardRepository(CardTables tables) : ICardRepository
{
    public async Task<IReadOnlyList<CardRecord>> ListAsync(string oid, CancellationToken cancellationToken)
    {
        var result = new List<CardRecord>();
        await foreach (var entity in tables.Cards.QueryAsync<CardEntity>(
            e => e.PartitionKey == oid, cancellationToken: cancellationToken))
        {
            result.Add(CardEntityMapper.ToDomain(entity));
        }
        return result;
    }

    public async Task<CardRecord?> GetAsync(string oid, string id, CancellationToken cancellationToken)
    {
        var entity = await tables.Cards.GetEntityIfExistsAsync<CardEntity>(oid, id, cancellationToken: cancellationToken);
        return entity.HasValue ? CardEntityMapper.ToDomain(entity.Value!) : null;
    }

    public async Task<bool> ExistsAsync(string oid, string id, CancellationToken cancellationToken)
    {
        var entity = await tables.Cards.GetEntityIfExistsAsync<CardEntity>(
            oid, id, select: ["RowKey"], cancellationToken: cancellationToken);
        return entity.HasValue;
    }

    public async Task SaveAsync(CardRecord card, CancellationToken cancellationToken) =>
        await tables.Cards.UpsertEntityAsync(CardEntityMapper.ToEntity(card), TableUpdateMode.Replace, cancellationToken);

    public async Task DeleteAsync(string oid, string id, CancellationToken cancellationToken) =>
        await tables.Cards.DeleteEntityAsync(oid, id, ETag.All, cancellationToken);
}
