using System.Globalization;
using CyVault.Api.Balance.Domain;

namespace CyVault.Api.Balance.Data;

/// <summary>Converts between a balance and its row in the balances table.</summary>
public static class BalanceEntityMapper
{
    /// <summary>
    /// The row as a balance. Rows stored before the Type column hold a signed amount: negative was
    /// a purchase, the rest income. Read that way, they add the same to a total as before.
    /// </summary>
    public static BalanceRecord ToDomain(BalanceEntity entity)
    {
        var amount = decimal.Parse(entity.Amount, CultureInfo.InvariantCulture);
        var type = entity.Type.Length > 0
            ? entity.Type
            : amount < 0 ? BalanceTypes.Purchase : BalanceTypes.Income;
        return new BalanceRecord(
            entity.PartitionKey,
            entity.RowKey,
            entity.Name,
            entity.Description,
            Math.Abs(amount),
            entity.Currency,
            entity.Date,
            entity.CardId,
            type,
            entity.Counterparty,
            entity.TransferId,
            entity.Timestamp);
    }

    public static BalanceEntity ToEntity(BalanceRecord balance) => new()
    {
        PartitionKey = balance.Oid,
        RowKey = balance.Id,
        Name = balance.Name,
        Description = balance.Description,
        Amount = balance.Amount.ToString(CultureInfo.InvariantCulture),
        Currency = balance.Currency,
        Date = balance.Date,
        CardId = balance.CardId,
        Type = balance.Type,
        Counterparty = balance.Counterparty,
        TransferId = balance.TransferId,
    };
}
