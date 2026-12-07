using CyVault.Api.Auth;
using CyVault.Api.Card.Api;
using CyVault.Api.Card.Domain.UseCases;
using CyVault.Api.Tests.Fakes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace CyVault.Api.Tests.Card.Api;

/// <summary>The HTTP layer over the real use cases, with fakes below them and a fake signed-in user.</summary>
public sealed class CardFunctionsTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private const string ValidBody = """{ "cardNumber": "4111 1111 1111 1234", "phoneNumber": "912345678", "bankName": "CGD" }""";

    private readonly FakeCardRepository cards = new();
    private readonly FakePhoneLinks phoneLinks = new();
    private readonly CardFunctions functions;
    private readonly string oid = Guid.NewGuid().ToString();

    public CardFunctionsTests() => functions = new CardFunctions(
        new ListCards(cards),
        new SaveCard(cards, phoneLinks, new FakeCardEncryption()),
        new DeleteCard(cards, phoneLinks),
        NullLogger<CardFunctions>.Instance);

    private HttpRequest Request(string? body = null, bool signedIn = true, string scope = CallerAuthentication.CardScope) =>
        FakeHttp.Request(body, signedIn ? oid : null, scope);

    [Fact]
    public async Task Put_returns_the_card_without_its_full_number()
    {
        var result = Assert.IsType<OkObjectResult>(await functions.Put(Request(ValidBody), "c1", None));

        var card = Assert.IsType<CardResponse>(result.Value);
        Assert.Equal(new CardResponse("c1", "1234", "Visa", "CGD", "+351912345678", card.CreatedAt), card);
    }

    [Fact]
    public async Task List_returns_the_users_cards()
    {
        await functions.Put(Request(ValidBody), "c1", None);

        var result = Assert.IsType<OkObjectResult>(await functions.List(Request(), None));

        Assert.Equal(["c1"], Assert.IsType<List<CardResponse>>(result.Value).Select(c => c.Id));
    }

    [Theory]
    [InlineData("not json", "The body must be JSON")]
    [InlineData("null", "cardNumber must be 16 to 19 digits.")]
    [InlineData("""{ "cardNumber": "4111111111111111", "phoneNumber": "1" , "bankName": "CGD" }""", "phoneNumber must be")]
    public async Task A_bad_body_is_a_bad_request_with_its_message(string body, string message)
    {
        var result = Assert.IsType<BadRequestObjectResult>(await functions.Put(Request(body), "c1", None));

        Assert.StartsWith(message, (string)result.Value!);
    }

    [Fact]
    public async Task A_phone_number_on_another_card_is_a_conflict()
    {
        await functions.Put(Request(ValidBody), "c1", None);

        Assert.IsType<ConflictObjectResult>(await functions.Put(Request(ValidBody), "c2", None));
    }

    [Fact]
    public async Task An_unsafe_card_id_is_a_bad_request()
    {
        Assert.IsType<BadRequestObjectResult>(await functions.Put(Request(ValidBody), "a b", None));
        Assert.IsType<BadRequestObjectResult>(await functions.Delete(Request(), new string('a', 65), None));
    }

    [Fact]
    public async Task Delete_is_no_content_even_when_nothing_was_there()
    {
        await functions.Put(Request(ValidBody), "c1", None);

        Assert.IsType<NoContentResult>(await functions.Delete(Request(), "c1", None));
        Assert.IsType<NoContentResult>(await functions.Delete(Request(), "c1", None));
        Assert.Empty(cards.Cards);
    }

    [Fact]
    public async Task Without_a_token_or_the_card_scope_nothing_runs()
    {
        Assert.IsType<UnauthorizedResult>(await functions.List(Request(signedIn: false), None));
        Assert.IsType<UnauthorizedResult>(await functions.Put(Request(ValidBody, signedIn: false), "c1", None));
        var forbidden = Assert.IsType<ObjectResult>(
            await functions.Put(Request(ValidBody, scope: CallerAuthentication.BalanceScope), "c1", None));
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        Assert.Empty(cards.Cards);
    }
}
