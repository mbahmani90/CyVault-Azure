using System.Text.RegularExpressions;

namespace CyVault.Api.Balance.Domain.UseCases;

/// <summary>What saving a balance came to.</summary>
public abstract record SaveBalanceResult
{
    public sealed record Saved(BalanceRecord Balance) : SaveBalanceResult;

    /// <summary>The input breaks a rule; the message says which.</summary>
    public sealed record Invalid(string Message) : SaveBalanceResult;

    public sealed record NotFound : SaveBalanceResult;

    /// <summary>The balance is a transfer or receive, which can't be edited.</summary>
    public sealed record Conflict(string Message) : SaveBalanceResult;
}

/// <summary>
/// Creates or replaces a purchase or income: checks the rules, stores the balance (with the user's
/// totals), then puts it in the search index. The balance already stored is read once, and that one
/// read answers every rule that needs it.
/// </summary>
public sealed partial class SaveBalance(IBalanceRepository repository, IBalanceSearchIndex index, IBalanceCards cards)
{
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 500;

    private const string TransferLocked = "A transfer or receive can't be edited.";

    /// <summary>
    /// Creates the balance. The client picks <paramref name="uniqueId"/> once per new balance, so a
    /// retry after a lost response replaces the balance it already stored instead of adding another.
    /// </summary>
    public async Task<SaveBalanceResult> CreateAsync(
        string oid, string? uniqueId, BalanceInput input, CancellationToken cancellationToken)
    {
        if (await CheckAsync(oid, input, cancellationToken) is { } error) return new SaveBalanceResult.Invalid(error);
        if (uniqueId is null || !BalanceKey.IsValidUniqueId(uniqueId))
            return new SaveBalanceResult.Invalid("id must be 1-50 letters, digits, '-' or '_'.");
        if (input.Date is not { } date) return new SaveBalanceResult.Invalid("date is required.");

        var id = BalanceKey.For(date, uniqueId);
        var existing = await repository.GetAsync(oid, id, cancellationToken);
        if (existing is not null && BalanceTypes.IsFromTransfer(existing.Type))
            return new SaveBalanceResult.Conflict(TransferLocked);

        var balance = Build(oid, id, input, date);
        await WriteAsync(balance, replacesId: null, cancellationToken);
        return new SaveBalanceResult.Saved(await ReadBackAsync(balance, cancellationToken));
    }

    /// <summary>
    /// Replaces an existing balance. The date is part of the ID, so a new date moves the balance and
    /// the result carries its new ID.
    /// </summary>
    public async Task<SaveBalanceResult> ReplaceAsync(
        string oid, string id, BalanceInput input, CancellationToken cancellationToken)
    {
        if (await CheckAsync(oid, input, cancellationToken) is { } error) return new SaveBalanceResult.Invalid(error);

        var existing = await repository.GetAsync(oid, id, cancellationToken);
        if (existing is null) return new SaveBalanceResult.NotFound();
        // Transfers and receives are a record of money that moved: they can be deleted, not changed.
        if (BalanceTypes.IsFromTransfer(existing.Type)) return new SaveBalanceResult.Conflict(TransferLocked);

        // Without a date in the input, an edit keeps the balance's date (or, on one stored before
        // dates were kept, when it was last written).
        var date = input.Date ?? existing.Date ?? existing.UpdatedAt!.Value;
        var balance = Build(oid, BalanceKey.For(date, BalanceKey.UniqueIdOf(id)), input, date);
        await WriteAsync(balance, replacesId: id, cancellationToken);
        return new SaveBalanceResult.Saved(await ReadBackAsync(balance, cancellationToken));
    }

    /// <summary>
    /// Stores a balance as it is, with no rules checked, then indexes it. The one way balances are
    /// written, so the store and the index stay in step; transfers use it for the rows they make.
    /// </summary>
    public async Task WriteAsync(BalanceRecord balance, string? replacesId, CancellationToken cancellationToken)
    {
        await repository.SaveAsync(balance, replacesId, cancellationToken);
        if (replacesId is not null && replacesId != balance.Id)
            await index.DeleteAsync(balance.Oid, replacesId, cancellationToken);
        await index.SaveAsync(balance, cancellationToken);
    }

    // Read back for the time storage wrote it.
    private async Task<BalanceRecord> ReadBackAsync(BalanceRecord balance, CancellationToken cancellationToken) =>
        await repository.GetAsync(balance.Oid, balance.Id, cancellationToken)
            ?? throw new InvalidOperationException($"Balance {balance.Id} wasn't found right after it was saved.");

    private static BalanceRecord Build(string oid, string id, BalanceInput input, DateTimeOffset date) => new(
        oid,
        id,
        input.Name!.Trim(),
        input.Description?.Trim() ?? "",
        // Stored above zero: the type gives the direction.
        Math.Abs(input.Amount!.Value),
        input.Currency!.ToUpperInvariant(),
        date.ToUniversalTime(),
        input.CardId!,
        TypeOf(input));

    // Input without a type is from an older app, which signs the amount instead.
    private static string TypeOf(BalanceInput input) =>
        input.Type ?? (input.Amount < 0 ? BalanceTypes.Purchase : BalanceTypes.Income);

    // The first rule the input breaks, or null.
    private async Task<string?> CheckAsync(string oid, BalanceInput input, CancellationToken cancellationToken)
    {
        if (Validate(input) is { } error) return error;
        // The card must be one of the user's own.
        return await cards.IsOwnedAsync(oid, input.CardId!, cancellationToken)
            ? null
            : "cardId must be one of your cards.";
    }

    private static string? Validate(BalanceInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > MaxNameLength)
            return $"name is required and must be at most {MaxNameLength} characters.";
        if (input.Description?.Trim().Length > MaxDescriptionLength)
            return $"description must be at most {MaxDescriptionLength} characters.";
        if (input.Amount is null) return "amount is required.";
        if (input.Type is not null)
        {
            if (input.Type is not (BalanceTypes.Purchase or BalanceTypes.Income))
                return "type must be Purchase or Income: transfers are made with POST /me/transfers.";
            if (input.Amount <= 0) return "amount must be above zero: the type gives the direction.";
        }
        else if (input.Amount == 0)
        {
            return "amount can't be zero.";
        }
        if (input.Currency is null || !CurrencyPattern().IsMatch(input.Currency))
            return "currency must be a three-letter ISO 4217 code, such as EUR.";
        if (input.CardId is null || !BalanceKey.IsValid(input.CardId)) return "cardId is required.";
        return null;
    }

    [GeneratedRegex("^[A-Za-z]{3}$")]
    private static partial Regex CurrencyPattern();
}
