using System.Text.RegularExpressions;

namespace CyVault.Api.Assistant;

/// <summary>
/// Strips personal data from shared chat text in code, before it leaves for the eval candidates:
/// email addresses, the user's oid and answer id, any GUID or 32-digit hex id, IBANs, card-like digit
/// runs and phone numbers, each replaced by a token. It errs towards removing too much: a long
/// amount written with spaces can come out as [phone]. Names and addresses aren't detected; the
/// reviewer of the cases PR is the check for those.
/// </summary>
public static partial class FeedbackRedactor
{
    public const string Email = "[email]";
    public const string Id = "[id]";
    public const string Iban = "[iban]";
    public const string Card = "[card]";
    public const string Phone = "[phone]";

    public static string Redact(string text, string oid, string answerId)
    {
        if (string.IsNullOrEmpty(text)) return text;

        text = EmailPattern().Replace(text, Email);
        if (!string.IsNullOrEmpty(oid)) text = text.Replace(oid, Id, StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(answerId)) text = text.Replace(answerId, Id, StringComparison.OrdinalIgnoreCase);
        text = GuidPattern().Replace(text, Id);
        text = HexIdPattern().Replace(text, Id);
        // IBANs before cards and phones, which would otherwise take their digits.
        text = IbanPattern().Replace(text, m => CountDigits(m.Value) >= 10 ? Iban : m.Value);
        text = CardPattern().Replace(text, Card);
        text = PhonePattern().Replace(text, m => CountDigits(m.Value) >= 9 ? Phone : m.Value);
        return text;
    }

    private static int CountDigits(string value) => value.Count(char.IsAsciiDigit);

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex GuidPattern();

    [GeneratedRegex(@"\b[0-9a-fA-F]{32}\b")]
    private static partial Regex HexIdPattern();

    /// <summary>Country code, check digits, then groups of four (spaces or dashes allowed), as printed or compact.</summary>
    [GeneratedRegex(@"\b[A-Za-z]{2}\d{2}(?:[ \-]?[A-Za-z0-9]{4}){2,7}(?:[ \-]?[A-Za-z0-9]{1,3})?\b")]
    private static partial Regex IbanPattern();

    /// <summary>13 to 19 digits, optionally split by single spaces or dashes.</summary>
    [GeneratedRegex(@"(?<![\w])\d(?:[ \-]?\d){12,18}(?![\w])")]
    private static partial Regex CardPattern();

    /// <summary>
    /// An optional +, then groups of up to four digits split by at most one space, dash or dot (brackets
    /// allowed); 9 digits or more (counted in code), so dates such as 2026-12-01 aren't caught.
    /// </summary>
    [GeneratedRegex(@"(?<![\w+])\+?\(?\d{1,4}\)?(?:[ .\-]?\(?\d{1,4}\)?){1,7}(?![\w])")]
    private static partial Regex PhonePattern();
}
