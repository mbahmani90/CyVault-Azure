using System.Security.Cryptography;
using System.Text;
using Azure.Core;
using Azure.Security.KeyVault.Keys.Cryptography;

namespace CyVault.Api.Crypto;

/// <summary>Text encrypted with its own data key: what's needed to decrypt it, all as text.</summary>
/// <param name="Ciphertext">Base64 of nonce | ciphertext | tag.</param>
/// <param name="WrappedKey">Base64 of the AES data key, wrapped with the vault key.</param>
/// <param name="KeyId">The versioned ID of the vault key that wrapped it.</param>
public sealed record EnvelopeCiphertext(string Ciphertext, string WrappedKey, string KeyId);

/// <summary>Encrypts text so it's never stored in the clear.</summary>
public interface IEnvelopeEncryption
{
    Task<EnvelopeCiphertext> EncryptAsync(string plaintext, CancellationToken cancellationToken);

    Task<string> DecryptAsync(EnvelopeCiphertext encrypted, CancellationToken cancellationToken);
}

/// <summary>
/// Envelope encryption: each text is encrypted with its own random AES-256 data key, and that key is
/// wrapped with an RSA key in Key Vault. Wrapping uses the public key; unwrapping needs the private
/// key, which never leaves the vault.
/// </summary>
public sealed class KeyVaultEnvelopeEncryption(Uri keyId, TokenCredential credential) : IEnvelopeEncryption
{
    private const int DataKeySize = 32; // AES-256
    private const int NonceSize = 12; // AES-GCM standard
    private const int TagSize = 16;

    // Without a version, so the SDK wraps with the key's current version.
    private readonly CryptographyClient _currentKey = new(keyId, credential);

    public async Task<EnvelopeCiphertext> EncryptAsync(string plaintext, CancellationToken cancellationToken)
    {
        var dataKey = RandomNumberGenerator.GetBytes(DataKeySize);
        try
        {
            var bytes = Encoding.UTF8.GetBytes(plaintext);
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var ciphertext = new byte[bytes.Length];
            var tag = new byte[TagSize];
            using (var aes = new AesGcm(dataKey, TagSize))
            {
                aes.Encrypt(nonce, bytes, ciphertext, tag);
            }

            var wrapped = await _currentKey.WrapKeyAsync(KeyWrapAlgorithm.RsaOaep256, dataKey, cancellationToken);

            // nonce | ciphertext | tag, so one value holds everything AES-GCM needs to decrypt.
            return new EnvelopeCiphertext(
                Convert.ToBase64String([.. nonce, .. ciphertext, .. tag]),
                Convert.ToBase64String(wrapped.EncryptedKey),
                // The versioned ID, so this text still unwraps after the key is rotated.
                wrapped.KeyId);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    public async Task<string> DecryptAsync(EnvelopeCiphertext encrypted, CancellationToken cancellationToken)
    {
        // The key version that wrapped this text, which may be older than the current one.
        var keyVersion = new CryptographyClient(new Uri(encrypted.KeyId), credential);
        var unwrapped = await keyVersion.UnwrapKeyAsync(
            KeyWrapAlgorithm.RsaOaep256, Convert.FromBase64String(encrypted.WrappedKey), cancellationToken);
        var dataKey = unwrapped.Key;
        try
        {
            var blob = Convert.FromBase64String(encrypted.Ciphertext);
            var nonce = blob.AsSpan(0, NonceSize);
            var ciphertext = blob.AsSpan(NonceSize, blob.Length - NonceSize - TagSize);
            var tag = blob.AsSpan(blob.Length - TagSize);
            var plaintext = new byte[ciphertext.Length];
            using (var aes = new AesGcm(dataKey, TagSize))
            {
                aes.Decrypt(nonce, ciphertext, tag, plaintext);
            }
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dataKey);
        }
    }
}
