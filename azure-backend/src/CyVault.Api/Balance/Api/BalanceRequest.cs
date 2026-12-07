namespace CyVault.Api.Balance.Api;

/// <summary>What the client sends to create or replace a balance.</summary>
/// Creating needs the ID and date: the row's key is built from them, so sending the same ones again
/// reaches the same row instead of adding another. Without a date, an edit keeps the row's date.
/// Without a type, the amount's sign gives it (negative is a purchase), as older apps send it.
public sealed record BalanceRequest(
    string? Name,
    string? Description,
    decimal? Amount,
    string? Currency,
    DateTimeOffset? Date,
    string? CardId,
    string? Type,
    string? Id = null);

/// <summary>The balances to delete in one request.</summary>
public sealed record DeleteBalancesRequest(List<string>? Ids);
