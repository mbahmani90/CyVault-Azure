using System.Security.Claims;
using System.Text;
using CyVault.Api.Auth;
using CyVault.Api.Balance.Api;
using CyVault.Api.Balance.Domain;
using CyVault.Api.Balance.Domain.UseCases;
using CyVault.Api.Tests.Fakes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CyVault.Api.Tests.Balance.Api;

/// <summary>
/// The HTTP layer over the real use cases, with fakes below them and a fake signed-in user instead
/// of a real Entra token.
/// </summary>
public sealed class BalanceFunctionsTests
{
    private static readonly string Oid = Guid.NewGuid().ToString();
    private const string Card = "card-1";
    private static readonly DateTimeOffset March = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly FakeBalanceRepository repository = new();
    private readonly FakeBalanceSearchIndex index = new();
    private readonly BalanceFunctions functions;

    public BalanceFunctionsTests()
    {
        var save = new SaveBalance(repository, index, new FakeBalanceCards((Oid, Card)));
        functions = new BalanceFunctions(
            new ListBalances(repository),
            new GetBalanceTotals(repository),
            new GetBalance(repository),
            save,
            new DeleteBalance(repository, index),
            NullLogger<BalanceFunctions>.Instance);
    }

    private const string ValidBody =
        """{ "id": "b1", "name": "Banana", "amount": 12.5, "currency": "EUR", "date": "2026-03-01T10:00:00Z", "cardId": "card-1", "type": "Purchase" }""";

    [Fact]
    public async Task Post_returns_the_saved_balance()
    {
        var result = await functions.Post(Request(ValidBody), None);

        var balance = Assert.IsType<BalanceResponse>(Assert.IsType<OkObjectResult>(result).Value);
        Assert.Equal(BalanceKey.For(March, "b1"), balance.Id);
        Assert.Equal(12.5m, balance.Amount);
        Assert.Equal("Purchase", balance.Type);
        Assert.Equal(March, balance.Date);
        Assert.NotNull(balance.UpdatedAt);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task Post_of_a_body_that_isnt_a_balance_is_a_bad_request(string body)
    {
        var result = Assert.IsType<BadRequestObjectResult>(await functions.Post(Request(body), None));

        Assert.StartsWith("The body must be JSON", (string)result.Value!);
    }

    [Fact]
    public async Task A_broken_rule_is_a_bad_request_with_its_message()
    {
        var body = ValidBody.Replace("\"EUR\"", "\"EURO\"");

        var result = Assert.IsType<BadRequestObjectResult>(await functions.Post(Request(body), None));

        Assert.StartsWith("currency", (string)result.Value!);
    }

    [Fact]
    public async Task Without_a_token_every_route_is_unauthorized()
    {
        Assert.IsType<UnauthorizedResult>(await functions.Post(Request(ValidBody, signedIn: false), None));
        Assert.IsType<UnauthorizedResult>(await functions.List(Request(signedIn: false), None));
        Assert.IsType<UnauthorizedResult>(await functions.Get(Request(signedIn: false), "0001_a", None));
        Assert.IsType<UnauthorizedResult>(await functions.Delete(Request(signedIn: false), "0001_a", None));
    }

    [Fact]
    public async Task A_token_without_the_balance_scope_is_forbidden()
    {
        var result = Assert.IsType<ObjectResult>(await functions.List(Request(scope: CallerAuthentication.CardScope), None));

        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
    }

    [Fact]
    public async Task An_unsafe_route_id_is_a_bad_request()
    {
        Assert.IsType<BadRequestObjectResult>(await functions.Get(Request(), "~totals", None));
        Assert.IsType<BadRequestObjectResult>(await functions.Put(Request(ValidBody), "a b", None));
        Assert.IsType<BadRequestObjectResult>(await functions.Delete(Request(), new string('a', 81), None));
    }

    [Fact]
    public async Task Get_returns_the_balance_or_not_found()
    {
        var id = await PostAsync();

        Assert.IsType<OkObjectResult>(await functions.Get(Request(), id, None));
        Assert.IsType<NotFoundResult>(await functions.Get(Request(), BalanceKey.For(March, "other"), None));
    }

    [Fact]
    public async Task Put_maps_missing_and_transfer_balances_to_404_and_409()
    {
        repository.Add(new BalanceRecord(
            Oid, BalanceKey.For(March, "t1-sent"), "", "", 30, "EUR", March, Card, BalanceTypes.Transfer));

        Assert.IsType<NotFoundResult>(await functions.Put(Request(ValidBody), BalanceKey.For(March, "nope"), None));
        var conflict = Assert.IsType<ConflictObjectResult>(
            await functions.Put(Request(ValidBody), BalanceKey.For(March, "t1-sent"), None));
        Assert.Equal("A transfer or receive can't be edited.", conflict.Value);
    }

    [Fact]
    public async Task Delete_is_no_content_even_when_nothing_was_there()
    {
        var id = await PostAsync();

        Assert.IsType<NoContentResult>(await functions.Delete(Request(), id, None));
        Assert.IsType<NoContentResult>(await functions.Delete(Request(), id, None));
        Assert.False(repository.Contains(Oid, id));
    }

    [Fact]
    public async Task List_returns_everything_without_a_page_size()
    {
        await PostAsync("a");
        await PostAsync("b");

        var result = Assert.IsType<OkObjectResult>(await functions.List(Request(), None));

        Assert.Equal(2, Assert.IsType<List<BalanceResponse>>(result.Value).Count);
    }

    [Fact]
    public async Task List_with_a_page_size_returns_a_page_and_the_next_token()
    {
        await PostAsync("a");
        await PostAsync("b");

        var result = Assert.IsType<OkObjectResult>(await functions.List(Request(query: "?pageSize=1"), None));

        var page = Assert.IsType<BalancePageResponse>(result.Value);
        Assert.Single(page.Items);
        Assert.NotNull(page.ContinuationToken);
    }

    [Theory]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=1001")]
    [InlineData("?pageSize=ten")]
    public async Task List_with_a_bad_page_size_is_a_bad_request(string query)
    {
        var result = Assert.IsType<BadRequestObjectResult>(await functions.List(Request(query: query), None));

        Assert.Equal("pageSize must be 1-1000.", result.Value);
    }

    [Fact]
    public async Task Totals_are_sorted_by_currency()
    {
        repository.Add(new BalanceRecord(Oid, "0002_b", "", "", 5, "USD", March, Card, BalanceTypes.Income));
        repository.Add(new BalanceRecord(Oid, "0001_a", "", "", 7, "EUR", March, Card, BalanceTypes.Purchase));

        var result = Assert.IsType<OkObjectResult>(await functions.GetTotals(Request(), None));

        var totals = Assert.IsType<BalanceTotalsResponse>(result.Value);
        Assert.Equal(["EUR", "USD"], totals.Totals.Select(t => t.Currency));
        Assert.Equal(-7, totals.Totals[0].Total);
        Assert.Equal(March, totals.OldestDate);
    }

    private async Task<string> PostAsync(string uniqueId = "b1")
    {
        var result = await functions.Post(Request(ValidBody.Replace("\"b1\"", $"\"{uniqueId}\"")), None);
        return Assert.IsType<BalanceResponse>(Assert.IsType<OkObjectResult>(result).Value).Id;
    }

    private static HttpRequest Request(
        string? body = null, bool signedIn = true, string scope = CallerAuthentication.BalanceScope, string query = "")
    {
        var services = new ServiceCollection()
            .AddSingleton<IAuthenticationService>(new FakeAuthentication(signedIn ? User(scope) : null))
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.QueryString = new QueryString(query);
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body ?? ""));
        return http.Request;
    }

    private static ClaimsPrincipal User(string scope) => new(new ClaimsIdentity(
        [new Claim("oid", Oid), new Claim("scp", scope)], "Bearer"));

    /// <summary>Stands in for the JWT bearer handler: the token is either valid for this user or missing.</summary>
    private sealed class FakeAuthentication(ClaimsPrincipal? user) : IAuthenticationService
    {
        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(user is null
                ? AuthenticateResult.NoResult()
                : AuthenticateResult.Success(new AuthenticationTicket(user, scheme ?? "Bearer")));

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => Task.CompletedTask;
        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;
    }
}
