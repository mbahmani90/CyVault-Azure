using Azure.Data.Tables;
using CyVault.Api.Card.Data;
using CyVault.Api.Card.Domain;

namespace CyVault.Api.Tests.Card.Data;

/// <summary>The cards and phones tables on Azurite; each test gets its own pair of tables.</summary>
[Trait("Category", "Azurite")]
public sealed class CardTableTests : IAsyncLifetime
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateTimeOffset March = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly string Connection =
        Environment.GetEnvironmentVariable("AZURITE_TABLES") ?? "UseDevelopmentStorage=true";

    private readonly CardTables tables;
    private readonly TableCardRepository repository;
    private readonly TablePhoneLinks phoneLinks;

    public CardTableTests()
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        tables = new CardTables(new TableClient(Connection, "cards" + suffix), new TableClient(Connection, "phones" + suffix));
        repository = new TableCardRepository(tables);
        phoneLinks = new TablePhoneLinks(tables);
    }

    public async Task InitializeAsync()
    {
        await tables.Cards.CreateIfNotExistsAsync();
        await tables.Phones.CreateIfNotExistsAsync();
    }

    public async Task DisposeAsync()
    {
        await tables.Cards.DeleteAsync();
        await tables.Phones.DeleteAsync();
    }

    private static CardRecord Card(string id, string oid = "user-1") => new(
        oid, id, "1234", "Visa", "CGD", "+351912345678", March, new EncryptedCardNumber("cipher", "wrapped", "key/1"));

    [Fact]
    public async Task A_card_survives_the_round_trip()
    {
        await repository.SaveAsync(Card("c1"), None);

        Assert.Equal(Card("c1"), await repository.GetAsync("user-1", "c1", None));
        Assert.True(await repository.ExistsAsync("user-1", "c1", None));
        Assert.Single(await repository.ListAsync("user-1", None));
    }

    [Fact]
    public async Task One_users_cards_are_invisible_to_another()
    {
        await repository.SaveAsync(Card("c1"), None);

        Assert.Null(await repository.GetAsync("user-2", "c1", None));
        Assert.False(await repository.ExistsAsync("user-2", "c1", None));
        Assert.Empty(await repository.ListAsync("user-2", None));
    }

    [Fact]
    public async Task Deleting_removes_the_card_and_a_missing_one_is_fine()
    {
        await repository.SaveAsync(Card("c1"), None);

        await repository.DeleteAsync("user-1", "c1", None);
        await repository.DeleteAsync("user-1", "c1", None);

        Assert.Null(await repository.GetAsync("user-1", "c1", None));
    }

    [Fact]
    public async Task A_phone_number_links_to_one_card_only()
    {
        var link = new PhoneLink("user-1", "c1");

        Assert.True(await phoneLinks.TryLinkAsync("+351912345678", link, None));
        Assert.True(await phoneLinks.TryLinkAsync("+351912345678", link, None));
        Assert.False(await phoneLinks.TryLinkAsync("+351912345678", new PhoneLink("user-2", "c9"), None));
        Assert.Equal(link, await phoneLinks.GetAsync("+351912345678", None));
    }

    [Fact]
    public async Task Unlinking_only_removes_a_link_to_the_same_card()
    {
        var link = new PhoneLink("user-1", "c1");
        await phoneLinks.TryLinkAsync("+351912345678", link, None);

        await phoneLinks.UnlinkAsync("+351912345678", new PhoneLink("user-1", "other"), None);
        Assert.NotNull(await phoneLinks.GetAsync("+351912345678", None));

        await phoneLinks.UnlinkAsync("+351912345678", link, None);
        Assert.Null(await phoneLinks.GetAsync("+351912345678", None));

        await phoneLinks.UnlinkAsync("+351912345678", link, None);
    }
}
