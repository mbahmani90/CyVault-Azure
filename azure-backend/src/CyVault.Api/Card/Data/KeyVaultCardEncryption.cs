using Azure.Core;
using CyVault.Api.Card.Domain;
using CyVault.Api.Crypto;

namespace CyVault.Api.Card.Data;

/// <summary>
/// Envelope encryption of card numbers with card-key, an RSA key in Key Vault (see
/// <see cref="KeyVaultEnvelopeEncryption"/>).
/// </summary>
public sealed class KeyVaultCardEncryption(Uri keyId, TokenCredential credential) : ICardEncryption
{
    private readonly KeyVaultEnvelopeEncryption _envelope = new(keyId, credential);

    public async Task<EncryptedCardNumber> EncryptAsync(string cardNumber, CancellationToken cancellationToken)
    {
        var encrypted = await _envelope.EncryptAsync(cardNumber, cancellationToken);
        return new EncryptedCardNumber(encrypted.Ciphertext, encrypted.WrappedKey, encrypted.KeyId);
    }

    public Task<string> DecryptAsync(EncryptedCardNumber encrypted, CancellationToken cancellationToken) =>
        _envelope.DecryptAsync(
            new EnvelopeCiphertext(encrypted.Ciphertext, encrypted.WrappedKey, encrypted.KeyId), cancellationToken);
}
