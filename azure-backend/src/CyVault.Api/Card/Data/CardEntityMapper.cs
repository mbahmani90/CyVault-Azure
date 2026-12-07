using CyVault.Api.Card.Domain;

namespace CyVault.Api.Card.Data;

/// <summary>Converts between a card and its row in the cards table.</summary>
public static class CardEntityMapper
{
    public static CardRecord ToDomain(CardEntity entity) => new(
        entity.PartitionKey,
        entity.RowKey,
        entity.Last4,
        entity.Brand,
        entity.BankName,
        entity.PhoneNumber,
        entity.CreatedAt,
        new EncryptedCardNumber(entity.EncryptedCardNumber, entity.WrappedKey, entity.KeyId));

    public static CardEntity ToEntity(CardRecord card) => new()
    {
        PartitionKey = card.Oid,
        RowKey = card.Id,
        Last4 = card.Last4,
        Brand = card.Brand,
        BankName = card.BankName,
        EncryptedCardNumber = card.EncryptedNumber.Ciphertext,
        WrappedKey = card.EncryptedNumber.WrappedKey,
        KeyId = card.EncryptedNumber.KeyId,
        PhoneNumber = card.PhoneNumber,
        CreatedAt = card.CreatedAt,
    };
}
