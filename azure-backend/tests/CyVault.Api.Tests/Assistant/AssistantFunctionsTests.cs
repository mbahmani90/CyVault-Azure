using Azure.Data.Tables;
using CyVault.Api.Assistant;
using CyVault.Api.Auth;
using CyVault.Api.Tests.Fakes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Assistant;

/// <summary>
/// The assistant's HTTP layer with fake chat models and a fake signed-in user. The usage rows go to
/// Azurite, like the other table tests.
/// </summary>
[Trait("Category", "Azurite")]
public sealed class AssistantFunctionsTests : IAsyncLifetime
{
    private static readonly string Oid = Guid.NewGuid().ToString();
    private static readonly CancellationToken None = CancellationToken.None;

    private static readonly AssistantModels Models = new(
        [
            new AssistantModel("gpt-5.4-mini", "GPT-5.4 mini", "gpt-5.4-mini", new AssistantPricing("USD", 0.75m, 0.075m, 4.50m)),
            new AssistantModel("gpt-5.4", "GPT-5.4", "gpt-5.4", new AssistantPricing("USD", 2.50m, 0.25m, 15m)),
            new AssistantModel("o3", "o3", "o3", new AssistantPricing("USD", 2m, 0.5m, 8m)),
        ],
        "gpt-5.4-mini");

    private readonly TableClient table = new(
        Environment.GetEnvironmentVariable("AZURITE_TABLES") ?? "UseDevelopmentStorage=true",
        "usage" + Guid.NewGuid().ToString("N")[..12]);
    private readonly FakeChatClient mini = new("From mini.");
    private readonly FakeChatClient large = new("From 5.4.");
    private readonly AssistantFunctions functions;

    public AssistantFunctionsTests()
    {
        // o3 is on the list but has no client here, like a model this environment doesn't run.
        var chat = new AssistantChat(
            new Dictionary<string, ChatClient> { ["gpt-5.4-mini"] = mini, ["gpt-5.4"] = large },
            new NoTools(), TimeProvider.System, NullLogger<AssistantChat>.Instance);
        functions = new AssistantFunctions(
            chat, Models, new AssistantUsageLog(new AssistantUsageTable(table), NullLogger<AssistantUsageLog>.Instance),
            TimeProvider.System, NullLogger<AssistantFunctions>.Instance);
    }

    public async Task InitializeAsync() => await table.CreateIfNotExistsAsync();

    public async Task DisposeAsync() => await table.DeleteAsync();

    [Fact]
    public async Task Without_a_model_the_default_answers_and_is_recorded()
    {
        var response = Ok(await functions.Ask(Request("""{ "question": "How much on fruit?" }"""), None));

        Assert.Equal("From mini.", response.Answer);
        Assert.Single(mini.Calls);
        Assert.Empty(large.Calls);
        var row = await SavedRow(response.AnswerId!);
        Assert.Equal("gpt-5.4-mini", row.Model);
        Assert.Equal(AssistantPrompts.Resolve("gpt-5.4-mini").Version, row.PromptVersion);
        // 1000 input * 0.75 + 100 output * 4.50, per million.
        Assert.Equal(0.0012m, response.Usage.Cost);
    }

    [Fact]
    public async Task A_chosen_model_answers_with_its_own_prompt_and_price()
    {
        var response = Ok(await functions.Ask(Request("""{ "question": "How much on fruit?", "model": "gpt-5.4" }"""), None));

        Assert.Equal("From 5.4.", response.Answer);
        Assert.Empty(mini.Calls);
        var row = await SavedRow(response.AnswerId!);
        Assert.Equal("gpt-5.4", row.Model);
        Assert.Equal(AssistantPrompts.Resolve("gpt-5.4").Version, row.PromptVersion);
        // 1000 input * 2.50 + 100 output * 15, per million.
        Assert.Equal(0.004m, response.Usage.Cost);
        Assert.Equal("0.004", row.Cost);
    }

    [Fact]
    public async Task An_unknown_model_is_a_bad_request_with_its_code()
    {
        var result = Assert.IsType<BadRequestObjectResult>(
            await functions.Ask(Request("""{ "question": "Hi", "model": "gpt-3.5-turbo" }"""), None));

        var error = Assert.IsType<AssistantErrorResponse>(result.Value);
        Assert.Equal(AssistantFunctions.UnknownModelError, error.Error);
        Assert.Contains("gpt-5.4-mini, gpt-5.4, o3", error.Message);
        Assert.Empty(mini.Calls);
        Assert.Empty(large.Calls);
    }

    [Fact]
    public async Task A_listed_model_this_environment_doesnt_run_is_unavailable()
    {
        var result = Assert.IsType<ObjectResult>(await functions.Ask(Request("""{ "question": "Hi", "model": "o3" }"""), None));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, result.StatusCode);
    }

    [Fact]
    public async Task The_models_route_lists_ids_and_labels_with_the_default()
    {
        var response = Assert.IsType<AssistantModelsResponse>(
            Assert.IsType<OkObjectResult>(await functions.Models(Request())).Value);

        Assert.Equal("gpt-5.4-mini", response.Default);
        Assert.Equal(["gpt-5.4-mini", "gpt-5.4", "o3"], response.Models.Select(m => m.Id));
        Assert.Equal("GPT-5.4 mini", response.Models[0].Label);
    }

    [Fact]
    public async Task The_models_route_needs_a_token_with_the_balance_scope()
    {
        Assert.IsType<UnauthorizedResult>(await functions.Models(Request(signedIn: false)));
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            Assert.IsType<ObjectResult>(await functions.Models(Request(scope: CallerAuthentication.CardScope))).StatusCode);
    }

    private static AssistantResponse Ok(IActionResult result) =>
        Assert.IsType<AssistantResponse>(Assert.IsType<OkObjectResult>(result).Value);

    private async Task<AssistantUsageEntity> SavedRow(string answerId) =>
        (await table.GetEntityAsync<AssistantUsageEntity>(Oid, answerId)).Value;

    private static HttpRequest Request(
        string? body = null, bool signedIn = true, string scope = CallerAuthentication.BalanceScope) =>
        FakeHttp.Request(body, signedIn ? Oid : null, scope);

    private sealed class NoTools : IAssistantToolRunner
    {
        public Task<string> RunAsync(string oid, ChatToolCall call, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
