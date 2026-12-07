namespace CyVault.Api.Card.Domain.UseCases;

/// <summary>What saving a card came to.</summary>
public abstract record SaveCardResult
{
    public sealed record Saved(CardRecord Card) : SaveCardResult;

    /// <summary>The input breaks a rule; the message says which.</summary>
    public sealed record Invalid(string Message) : SaveCardResult;

    /// <summary>The phone number is already linked to another card.</summary>
    public sealed record Conflict(string Message) : SaveCardResult;
}

/// <summary>
/// Adds a card, or changes the phone number and bank of the card with this ID. The client picks
/// the ID, so a retried request updates the same card instead of adding a second one.
/// </summary>
public sealed class SaveCard(ICardRepository cards, IPhoneLinks phoneLinks, ICardEncryption encryption)
{
    public async Task<SaveCardResult> RunAsync(
        string oid, string id, CardInput input, CancellationToken cancellationToken)
    {
        var cardNumber = CardRules.Digits(input.CardNumber);
        if (!CardRules.IsValidCardNumber(cardNumber))
            return new SaveCardResult.Invalid("cardNumber must be 16 to 19 digits.");
        var phoneNumber = CardRules.NormalizePhoneNumber(input.PhoneNumber);
        if (phoneNumber is null)
            return new SaveCardResult.Invalid(
                "phoneNumber must be a Portuguese mobile number or an E.164 number, such as +351912345678.");
        var bankName = input.BankName?.Trim() ?? "";
        if (bankName.Length is 0 or > CardRules.MaxBankNameLength)
            return new SaveCardResult.Invalid(
                $"bankName is required and must be at most {CardRules.MaxBankNameLength} characters.");

        var existing = await cards.GetAsync(oid, id, cancellationToken);

        // Link the phone number first: it fails if another card already has it. The card and its
        // link can't be written in one transaction, so a crash between the two writes can leave a
        // link to a card that wasn't saved; retrying with the same ID completes it, because a link
        // to the same card counts as already done.
        var link = new PhoneLink(oid, id);
        if (!await phoneLinks.TryLinkAsync(phoneNumber, link, cancellationToken))
            return new SaveCardResult.Conflict("This phone number is already linked to a card.");

        // Only the encrypted number is stored; the last four and the brand stay readable for the list.
        var card = new CardRecord(
            oid,
            id,
            cardNumber[^4..],
            CardRules.BrandOf(cardNumber),
            bankName,
            phoneNumber,
            existing?.CreatedAt ?? DateTimeOffset.UtcNow,
            await encryption.EncryptAsync(cardNumber, cancellationToken));
        await cards.SaveAsync(card, cancellationToken);

        // The card's old phone number is free again.
        if (existing is not null && existing.PhoneNumber != phoneNumber)
            await phoneLinks.UnlinkAsync(existing.PhoneNumber, link, cancellationToken);

        return new SaveCardResult.Saved(card);
    }
}
