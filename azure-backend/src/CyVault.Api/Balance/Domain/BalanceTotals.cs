namespace CyVault.Api.Balance.Domain;

/// <summary>What a user's balances add up to per currency, and when the oldest one happened.</summary>
public sealed record BalanceTotals(IReadOnlyDictionary<string, decimal> Amounts, DateTimeOffset? OldestDate);

/// <summary>One page of balances, newest first; a null token means there are no more.</summary>
public sealed record BalancePage(IReadOnlyList<BalanceRecord> Items, string? ContinuationToken);
