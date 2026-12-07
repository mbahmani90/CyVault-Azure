namespace CyVault.Api.Balance.Api;

/// <summary>What the API returns for a balance: the amount is always above zero.</summary>
public sealed record BalanceResponse(
    string Id,
    string Name,
    string Description,
    decimal Amount,
    string Currency,
    DateTimeOffset? Date,
    DateTimeOffset? UpdatedAt,
    string CardId,
    string Type,
    string Counterparty,
    string TransferId);

/// <summary>What the user's balances add up to in one currency.</summary>
public sealed record BalanceTotalResponse(string Currency, decimal Total);

/// <summary>The user's totals per currency, and when their oldest balance happened; null with none.</summary>
public sealed record BalanceTotalsResponse(DateTimeOffset? OldestDate, List<BalanceTotalResponse> Totals);

/// <summary>One page of balances, newest first; a null token means there are no more.</summary>
public sealed record BalancePageResponse(List<BalanceResponse> Items, string? ContinuationToken);
