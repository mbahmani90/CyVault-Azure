using System.Globalization;
using System.Text.RegularExpressions;

namespace CyVault.Api.Balance.Domain;

/// <summary>
/// One of a user's balances, as the rules see it. Named BalanceRecord, not Balance, because
/// CyVault.Api.Balance is the feature's namespace. The amount is always above zero: the
/// <see cref="Type"/> gives the direction.
/// </summary>
/// <param name="Oid">The owner: every balance belongs to exactly one user.</param>
/// <param name="Id">Built by <see cref="BalanceKey"/>, so a user's balances read newest first.</param>
/// <param name="Date">When it happened; null only on balances stored before dates were kept.</param>
/// <param name="Counterparty">On a transfer or receive, the other side's phone number; else empty.</param>
/// <param name="TransferId">On a transfer or receive, the transfer it came from; else empty.</param>
/// <param name="UpdatedAt">When it was last written; set by storage, null before it's saved.</param>
public sealed record BalanceRecord(
    string Oid,
    string Id,
    string Name,
    string Description,
    decimal Amount,
    string Currency,
    DateTimeOffset? Date,
    string CardId,
    string Type,
    string Counterparty = "",
    string TransferId = "",
    DateTimeOffset? UpdatedAt = null)
{
    /// <summary>What it adds to a total: negative for money going out.</summary>
    public decimal SignedAmount => BalanceTypes.IsOutgoing(Type) ? -Amount : Amount;
}

/// <summary>
/// What a balance is. The user adds purchases and income; transfers and receives are written only
/// by POST /me/transfers, and can be deleted but not edited.
/// </summary>
public static class BalanceTypes
{
    public const string Purchase = "Purchase";
    public const string Income = "Income";
    public const string Transfer = "Transfer";
    public const string Receive = "Receive";

    /// <summary>Money going out of the card: a purchase or a transfer.</summary>
    public static bool IsOutgoing(string type) => type is Purchase or Transfer;

    public static bool IsFromTransfer(string type) => type is Transfer or Receive;
}

/// <summary>
/// Builds a balance's ID: inverted ticks, then a unique ID. IDs sort as text from low to high, so
/// with the ticks at a fixed width and a later date giving a smaller number, a user's balances read
/// newest first. Balances dated the same instant keep a stable order by unique ID.
/// </summary>
public static partial class BalanceKey
{
    public static string For(DateTimeOffset date, string uniqueId)
    {
        var invertedTicks = DateTimeOffset.MaxValue.UtcTicks - date.UtcTicks;
        return $"{invertedTicks.ToString("D19", CultureInfo.InvariantCulture)}_{uniqueId}";
    }

    /// <summary>The unique ID a balance ID was built from: what's kept when the date changes.</summary>
    public static string UniqueIdOf(string id) => id[(id.IndexOf('_') + 1)..];

    /// <summary>
    /// A balance or card ID. Storage keys can't contain / \ # ? or control characters; a narrow
    /// pattern keeps IDs safe and simple.
    /// </summary>
    public static bool IsValid(string id) => IdPattern().IsMatch(id);

    /// <summary>The unique ID the client picks for a new balance.</summary>
    public static bool IsValidUniqueId(string uniqueId) => UniqueIdPattern().IsMatch(uniqueId);

    // Long enough for the inverted ticks (20 with the '_') and a 60-character unique ID, the
    // longest being a transfer's: its 50-character ID and "-received".
    [GeneratedRegex("^[A-Za-z0-9_-]{1,80}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,50}$")]
    private static partial Regex UniqueIdPattern();
}
