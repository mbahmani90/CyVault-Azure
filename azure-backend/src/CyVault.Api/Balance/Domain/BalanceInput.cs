namespace CyVault.Api.Balance.Domain;

/// <summary>
/// What the user asks to store, before <see cref="UseCases.SaveBalance"/> checks it: every field
/// may be missing. Without a date, an edit keeps the balance's date. Without a type, the amount's
/// sign gives it (negative is a purchase), as older apps send it.
/// </summary>
public sealed record BalanceInput(
    string? Name,
    string? Description,
    decimal? Amount,
    string? Currency,
    DateTimeOffset? Date,
    string? CardId,
    string? Type);
