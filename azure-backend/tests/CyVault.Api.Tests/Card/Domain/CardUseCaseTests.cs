using CyVault.Api.Card.Domain;
using CyVault.Api.Card.Domain.UseCases;
using CyVault.Api.Tests.Fakes;

namespace CyVault.Api.Tests.Card.Domain;

public sealed class CardUseCaseTests
{
    private const string Oid = "user-1";
    private const string Visa = "4111 1111 1111 1234";
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly FakeCardRepository cards = new();
    private readonly FakePhoneLinks phoneLinks = new();
    private readonly SaveCard saveCard;

    public CardUseCaseTests() => saveCard = new SaveCard(cards, phoneLinks, new FakeCardEncryption());

    private static CardInput Input(string? number = Visa, string? phone = "912345678", string? bank = " CGD ") =>
        new(number, phone, bank);

    private Task<SaveCardResult> Save(CardInput input, string id = "c1", string oid = Oid) =>
        saveCard.RunAsync(oid, id, input, None);

    private static CardRecord Saved(SaveCardResult result) => Assert.IsType<SaveCardResult.Saved>(result).Card;

    private static string Invalid(SaveCardResult result) => Assert.IsType<SaveCardResult.Invalid>(result).Message;

    [Fact]
    public async Task Save_stores_the_last_four_brand_and_encrypted_number_only()
    {
        var card = Saved(await Save(Input()));

        Assert.Equal("1234", card.Last4);
        Assert.Equal("Visa", card.Brand);
        Assert.Equal("CGD", card.BankName);
        Assert.Equal("+351912345678", card.PhoneNumber);
        Assert.Equal("4321111111111114", card.EncryptedNumber.Ciphertext);
        Assert.Equal(card, cards.Cards[(Oid, "c1")]);
        Assert.Equal(new PhoneLink(Oid, "c1"), phoneLinks.Links["+351912345678"]);
    }

    [Fact]
    public async Task Each_field_has_its_rule()
    {
        Assert.Equal("cardNumber must be 16 to 19 digits.", Invalid(await Save(Input(number: "1234"))));
        Assert.StartsWith("phoneNumber must be", Invalid(await Save(Input(phone: "123"))));
        Assert.StartsWith("bankName is required", Invalid(await Save(Input(bank: "  "))));
        Assert.StartsWith("bankName is required", Invalid(await Save(Input(bank: new string('b', 51)))));
        Assert.Empty(cards.Cards);
        Assert.Empty(phoneLinks.Links);
    }

    [Fact]
    public async Task A_phone_number_linked_to_another_card_is_a_conflict()
    {
        await Save(Input(), "c1");

        Assert.IsType<SaveCardResult.Conflict>(await Save(Input(), "c2"));
        Assert.IsType<SaveCardResult.Conflict>(await Save(Input(), "c1", oid: "user-2"));
        Assert.Single(cards.Cards);
    }

    [Fact]
    public async Task Saving_the_same_card_again_keeps_when_it_was_added()
    {
        var first = Saved(await Save(Input()));

        var again = Saved(await Save(Input(bank: "Millennium")));

        Assert.Equal(first.CreatedAt, again.CreatedAt);
        Assert.Equal("Millennium", again.BankName);
    }

    [Fact]
    public async Task A_new_phone_number_frees_the_old_one()
    {
        await Save(Input(phone: "912345678"));

        await Save(Input(phone: "961111111"));

        Assert.False(phoneLinks.Links.ContainsKey("+351912345678"));
        Assert.True(phoneLinks.Links.ContainsKey("+351961111111"));
        Assert.Equal("+351961111111", cards.Cards[(Oid, "c1")].PhoneNumber);
    }

    [Fact]
    public async Task A_link_left_by_a_half_finished_save_is_completed_by_a_retry()
    {
        phoneLinks.Links["+351912345678"] = new PhoneLink(Oid, "c1");

        Saved(await Save(Input()));

        Assert.True(cards.Cards.ContainsKey((Oid, "c1")));
    }

    [Fact]
    public async Task Cards_list_newest_first_then_by_id()
    {
        var day = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var empty = new EncryptedCardNumber("", "", "");
        await cards.SaveAsync(new CardRecord(Oid, "old", "1", "Visa", "B", "+1", day, empty), None);
        await cards.SaveAsync(new CardRecord(Oid, "b", "2", "Visa", "B", "+2", day.AddDays(1), empty), None);
        await cards.SaveAsync(new CardRecord(Oid, "a", "3", "Visa", "B", "+3", day.AddDays(1), empty), None);
        await cards.SaveAsync(new CardRecord("user-2", "x", "4", "Visa", "B", "+4", day, empty), None);

        var listed = await new ListCards(cards).RunAsync(Oid, None);

        Assert.Equal(["a", "b", "old"], listed.Select(c => c.Id));
    }

    [Fact]
    public async Task Delete_removes_the_card_and_frees_its_phone_number()
    {
        await Save(Input());
        var delete = new DeleteCard(cards, phoneLinks);

        await delete.RunAsync(Oid, "c1", None);
        await delete.RunAsync(Oid, "c1", None);

        Assert.Empty(cards.Cards);
        Assert.Empty(phoneLinks.Links);
    }

    [Fact]
    public async Task Delete_leaves_a_link_another_card_has_taken_since()
    {
        await Save(Input());
        phoneLinks.Links["+351912345678"] = new PhoneLink("user-2", "other");

        await new DeleteCard(cards, phoneLinks).RunAsync(Oid, "c1", None);

        Assert.Equal(new PhoneLink("user-2", "other"), phoneLinks.Links["+351912345678"]);
    }
}
