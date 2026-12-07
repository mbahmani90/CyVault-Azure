using CyVault.Api.Card.Domain;

namespace CyVault.Api.Tests.Fakes;

/// <summary>Cards kept in memory, by owner and ID.</summary>
public sealed class FakeCardRepository : ICardRepository
{
    public Dictionary<(string Oid, string Id), CardRecord> Cards { get; } = [];

    public Task<IReadOnlyList<CardRecord>> ListAsync(string oid, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CardRecord>>(Cards.Values.Where(c => c.Oid == oid).ToList());

    public Task<CardRecord?> GetAsync(string oid, string id, CancellationToken cancellationToken) =>
        Task.FromResult(Cards.GetValueOrDefault((oid, id)));

    public Task<bool> ExistsAsync(string oid, string id, CancellationToken cancellationToken) =>
        Task.FromResult(Cards.ContainsKey((oid, id)));

    public Task SaveAsync(CardRecord card, CancellationToken cancellationToken)
    {
        Cards[(card.Oid, card.Id)] = card;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string oid, string id, CancellationToken cancellationToken)
    {
        Cards.Remove((oid, id));
        return Task.CompletedTask;
    }
}

/// <summary>Phone links kept in memory: one card per phone number.</summary>
public sealed class FakePhoneLinks : IPhoneLinks
{
    public Dictionary<string, PhoneLink> Links { get; } = [];

    public Task<PhoneLink?> GetAsync(string phoneNumber, CancellationToken cancellationToken) =>
        Task.FromResult(Links.GetValueOrDefault(phoneNumber));

    public Task<bool> TryLinkAsync(string phoneNumber, PhoneLink link, CancellationToken cancellationToken) =>
        Task.FromResult(Links.TryAdd(phoneNumber, link) || Links[phoneNumber] == link);

    public Task UnlinkAsync(string phoneNumber, PhoneLink link, CancellationToken cancellationToken)
    {
        if (Links.GetValueOrDefault(phoneNumber) == link) Links.Remove(phoneNumber);
        return Task.CompletedTask;
    }
}

/// <summary>"Encrypts" by reversing the number, so tests can check what was stored without Key Vault.</summary>
public sealed class FakeCardEncryption : ICardEncryption
{
    public Task<EncryptedCardNumber> EncryptAsync(string cardNumber, CancellationToken cancellationToken) =>
        Task.FromResult(new EncryptedCardNumber(new string(cardNumber.Reverse().ToArray()), "wrapped", "key/1"));

    public Task<string> DecryptAsync(EncryptedCardNumber encrypted, CancellationToken cancellationToken) =>
        Task.FromResult(new string(encrypted.Ciphertext.Reverse().ToArray()));
}
