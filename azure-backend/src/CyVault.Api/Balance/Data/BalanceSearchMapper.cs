using System.Globalization;
using CyVault.Api.Balance.Domain;

namespace CyVault.Api.Balance.Data;

/// <summary>Converts a balance to its document in the AI Search index.</summary>
public static class BalanceSearchMapper
{
    public static BalanceSearchDocument ToDocument(BalanceRecord balance, float[]? vector) => new()
    {
        Id = KeyOf(balance.Oid, balance.Id),
        Oid = balance.Oid,
        BalanceId = balance.Id,
        Name = balance.Name,
        Description = balance.Description,
        Amount = balance.Amount.ToString(CultureInfo.InvariantCulture),
        Currency = balance.Currency,
        Type = balance.Type,
        Date = balance.Date,
        Vector = vector,
    };

    /// <summary>The document key: unique across users, as balance IDs are only unique per user.</summary>
    public static string KeyOf(string oid, string id) => $"{oid}_{id}";
}
