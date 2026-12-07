namespace CyVault.Api.Card.Domain;

/// <summary>
/// Which card each phone number is linked to, so a transfer to a phone number finds its owner. One
/// phone number, one card: linking a number that's already linked elsewhere fails.
/// </summary>
public interface IPhoneLinks
{
    Task<PhoneLink?> GetAsync(string phoneNumber, CancellationToken cancellationToken);

    /// <summary>
    /// Links the number to the card. True when it's now linked to it, including when it already
    /// was; false when another card has it.
    /// </summary>
    Task<bool> TryLinkAsync(string phoneNumber, PhoneLink link, CancellationToken cancellationToken);

    /// <summary>Removes the number's link, but only while it still points to this card.</summary>
    Task UnlinkAsync(string phoneNumber, PhoneLink link, CancellationToken cancellationToken);
}
