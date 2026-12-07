using System.Text.RegularExpressions;

namespace CyVault.Api.Card.Domain;

/// <summary>
/// One of a user's cards, as the rules see it. Named CardRecord, not Card, because CyVault.Api.Card
/// is the feature's namespace. The full card number is only ever held encrypted.
/// </summary>
/// <param name="Oid">The owner: every card belongs to exactly one user.</param>
/// <param name="Id">Picked by the client, so a retried request updates the same card.</param>
/// <param name="Brand">Visa, Mastercard, Maestro or Other; empty on cards stored before brands were kept.</param>
/// <param name="PhoneNumber">E.164, such as +351912345678: the same number always has the same form.</param>
/// <param name="CreatedAt">When the card was added; it doesn't move when the card is edited.</param>
public sealed record CardRecord(
    string Oid,
    string Id,
    string Last4,
    string Brand,
    string BankName,
    string PhoneNumber,
    DateTimeOffset CreatedAt,
    EncryptedCardNumber EncryptedNumber);

/// <summary>
/// A card number encrypted with its own data key, and that data key wrapped by card-key. All empty
/// on cards stored before encryption existed.
/// </summary>
public sealed record EncryptedCardNumber(string Ciphertext, string WrappedKey, string KeyId);

/// <summary>Which user and card a phone number is linked to: one phone number, one card.</summary>
public sealed record PhoneLink(string Oid, string CardId);

/// <summary>What the user asks to store, before <see cref="UseCases.SaveCard"/> checks it.</summary>
public sealed record CardInput(string? CardNumber, string? PhoneNumber, string? BankName);

/// <summary>The rules for card IDs, card numbers and phone numbers.</summary>
public static partial class CardRules
{
    public const int MaxBankNameLength = 50;

    /// <summary>
    /// A card ID. Storage keys can't contain / \ # ? or control characters; a narrow pattern keeps
    /// IDs safe and simple.
    /// </summary>
    public static bool IsValidId(string id) => IdPattern().IsMatch(id);

    /// <summary>The value without the spaces and dashes people type between groups of digits.</summary>
    public static string Digits(string? value) =>
        new((value ?? "").Where(c => c is not (' ' or '-')).ToArray());

    /// <summary>
    /// 16-19 digits, so the last four and the brand can be read from it. No Luhn check: any such
    /// number is accepted, so made-up numbers work for testing.
    /// </summary>
    public static bool IsValidCardNumber(string digits) => CardNumberPattern().IsMatch(digits);

    /// <summary>
    /// The card network, from the number's first digits (its IIN range). Amex is missing because
    /// its 15-digit numbers don't pass the 16-19 digit check.
    /// </summary>
    public static string BrandOf(string digits)
    {
        if (digits.StartsWith('4')) return "Visa";

        var firstTwo = int.Parse(digits[..2]);
        var firstFour = int.Parse(digits[..4]);
        if (firstTwo is >= 51 and <= 55 || firstFour is >= 2221 and <= 2720) return "Mastercard";
        if (firstTwo is 50 or (>= 56 and <= 58) or 63 or 67) return "Maestro";
        return "Other";
    }

    /// <summary>
    /// The number in E.164, or null when it isn't valid. A 9-digit Portuguese mobile number
    /// (starting with 9) gets the +351 prefix, and 00 is read as +.
    /// </summary>
    public static string? NormalizePhoneNumber(string? value)
    {
        var number = Digits(value);
        if (number.StartsWith("00")) number = "+" + number[2..];
        if (PortugueseMobilePattern().IsMatch(number)) number = "+351" + number;
        return E164Pattern().IsMatch(number) ? number : null;
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[0-9]{16,19}$")]
    private static partial Regex CardNumberPattern();

    [GeneratedRegex("^9[0-9]{8}$")]
    private static partial Regex PortugueseMobilePattern();

    [GeneratedRegex(@"^\+[1-9][0-9]{7,14}$")]
    private static partial Regex E164Pattern();
}
