namespace CyVault.Api.Card.Domain;

/// <summary>Encrypts card numbers, so the full number is never stored in the clear.</summary>
public interface ICardEncryption
{
    Task<EncryptedCardNumber> EncryptAsync(string cardNumber, CancellationToken cancellationToken);

    Task<string> DecryptAsync(EncryptedCardNumber encrypted, CancellationToken cancellationToken);
}
