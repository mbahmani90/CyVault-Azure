using CyVault.Api.Balance.Domain;

namespace CyVault.Api.Balance.Api;

/// <summary>Converts between the API's JSON and the domain's balances.</summary>
public static class BalanceApiMapper
{
    public static BalanceInput ToInput(BalanceRequest request) => new(
        request.Name,
        request.Description,
        request.Amount,
        request.Currency,
        request.Date,
        request.CardId,
        request.Type);

    /// <summary>A balance stored before dates were kept shows when it was last written instead.</summary>
    public static BalanceResponse ToResponse(BalanceRecord balance) => new(
        balance.Id,
        balance.Name,
        balance.Description,
        balance.Amount,
        balance.Currency,
        balance.Date ?? balance.UpdatedAt,
        balance.UpdatedAt,
        balance.CardId,
        balance.Type,
        balance.Counterparty,
        balance.TransferId);

    public static BalancePageResponse ToResponse(BalancePage page) =>
        new(page.Items.Select(ToResponse).ToList(), page.ContinuationToken);

    public static BalanceTotalsResponse ToResponse(BalanceTotals totals) => new(
        totals.OldestDate,
        totals.Amounts
            .OrderBy(t => t.Key, StringComparer.Ordinal)
            .Select(t => new BalanceTotalResponse(t.Key, t.Value))
            .ToList());
}
