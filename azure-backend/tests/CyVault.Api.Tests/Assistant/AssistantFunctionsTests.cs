using System.Text.Json;
using Azure.Data.Tables;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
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
    private readonly TableClient limitsTable = new(
        Environment.GetEnvironmentVariable("AZURITE_TABLES") ?? "UseDevelopmentStorage=true",
        "limits" + Guid.NewGuid().ToString("N")[..12]);
    private readonly FakeChatClient mini = new("From mini.");
    private readonly FakeChatClient large = new("From 5.4.");
    private readonly FakeSubAgent accounts = FakeSubAgent.Accounts();
    private readonly FakeSubAgent stock = FakeSubAgent.Stock();
    private readonly AssistantFunctions functions;

    public AssistantFunctionsTests()
    {
        // With the default limits, which none of the earlier tests come near.
        functions = Functions(AssistantLimitOptions.Defaults, TimeProvider.System);
    }

    public async Task InitializeAsync()
    {
        await table.CreateIfNotExistsAsync();
        await limitsTable.CreateIfNotExistsAsync();
    }

    public async Task DisposeAsync()
    {
        await table.DeleteAsync();
        await limitsTable.DeleteAsync();
    }

    private AssistantFunctions Functions(AssistantLimitOptions limits, TimeProvider clock)
    {
        // o3 is on the list but has no client here, like a model this environment doesn't run.
        var chat = new AssistantChat(
            new Dictionary<string, ChatClient> { ["gpt-5.4-mini"] = mini, ["gpt-5.4"] = large },
            [accounts, stock], TimeProvider.System, NullLogger<AssistantChat>.Instance);
        return new AssistantFunctions(
            chat, Models, new AssistantUsageLog(new AssistantUsageTable(table), NullLogger<AssistantUsageLog>.Instance),
            new AssistantLimits(new AssistantLimitsTable(limitsTable), limits, clock, NullLogger<AssistantLimits>.Instance),
            clock, NullLogger<AssistantFunctions>.Instance);
    }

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
    public async Task Usage_is_the_total_over_the_lead_and_sub_agents_each_priced_by_its_own_model()
    {
        large.ToolRounds.Enqueue([("ask_accounts_agent", """{"question":"How much on fruit?"}""")]);
        accounts.Answer = (_, _) => Task.FromResult(
            new SubAgentResult("€12.", new AssistantUsage("gpt-5.4-mini", 2, 2_000, 0, 200), "accounts-v1"));

        var response = Ok(await functions.Ask(Request("""{ "question": "How much on fruit?", "model": "gpt-5.4" }"""), None));

        // Lead on gpt-5.4: 2 calls, 2000 input * 2.50 + 200 output * 15 = 0.008. Accounts on mini:
        // 2000 input * 0.75 + 200 output * 4.50 = 0.0024. Per million.
        Assert.Equal(0.0104m, response.Usage.Cost);
        Assert.Equal(4_000, response.Usage.InputTokens);
        Assert.Equal(400, response.Usage.OutputTokens);
        Assert.Equal(4_400, response.Usage.TotalTokens);
        var row = await SavedRow(response.AnswerId!);
        Assert.Equal("gpt-5.4", row.Model);
        Assert.Equal(4, row.ModelCalls);
        Assert.Equal("0.0104", row.Cost);
        var agents = JsonDocument.Parse(row.Agents).RootElement.EnumerateArray().ToList();
        Assert.Equal(["lead", "accounts"], agents.Select(a => a.GetProperty("agent").GetString()));
        Assert.Equal(["gpt-5.4", "gpt-5.4-mini"], agents.Select(a => a.GetProperty("model").GetString()));
        Assert.Equal([AssistantPrompts.Default, "accounts-v1"], agents.Select(a => a.GetProperty("promptVersion").GetString()));
        Assert.Equal(["0.008", "0.0024"], agents.Select(a => a.GetProperty("cost").GetString()));
    }

    [Fact]
    public async Task A_failed_sub_agent_still_gets_an_answer_and_a_busy_one_is_busy()
    {
        mini.ToolRounds.Enqueue([("ask_stock_agent", """{"question":"Top 10?"}""")]);
        stock.Answer = (_, _) => throw new InvalidOperationException("No stock model here.");

        var response = Ok(await functions.Ask(Request("""{ "question": "Top 10 stocks?" }"""), None));
        Assert.Equal("From mini.", response.Answer);

        mini.ToolRounds.Enqueue([("ask_stock_agent", """{"question":"Top 10?"}""")]);
        stock.Answer = (_, _) => throw FailingChatClient.HttpError(StatusCodes.Status429TooManyRequests);

        var busy = Assert.IsType<ObjectResult>(await functions.Ask(Request("""{ "question": "Top 10 stocks?" }"""), None));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, busy.StatusCode);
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

    [Fact]
    public async Task Over_the_per_minute_limit_is_a_429_with_Retry_After_and_no_model_call()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 14, 10, 15, 20, TimeSpan.Zero));
        var limited = Functions(new AssistantLimitOptions(2, 0, 0), clock);
        Ok(await limited.Ask(Request("""{ "question": "One?" }"""), None));
        Ok(await limited.Ask(Request("""{ "question": "Two?" }"""), None));
        var callsBefore = mini.Calls.Count;

        var request = Request("""{ "question": "Three?" }""");
        var result = Assert.IsType<ObjectResult>(await limited.Ask(request, None));

        Assert.Equal(StatusCodes.Status429TooManyRequests, result.StatusCode);
        var error = Assert.IsType<AssistantErrorResponse>(result.Value);
        Assert.Equal(
            """{"error":"rate_limited","message":"Too many questions at once. Try again in a moment."}""",
            JsonSerializer.Serialize(error, JsonSerializerOptions.Web));
        // 10:15:20: the next minute starts in 40 seconds.
        Assert.Equal("40", request.HttpContext.Response.Headers.RetryAfter.ToString());
        Assert.Equal(callsBefore, mini.Calls.Count);
    }

    [Fact]
    public async Task Over_the_per_day_limit_is_a_429_until_UTC_midnight()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 14, 22, 0, 0, TimeSpan.Zero));
        var limited = Functions(new AssistantLimitOptions(0, 1, 0), clock);
        Ok(await limited.Ask(Request("""{ "question": "One?" }"""), None));

        var request = Request("""{ "question": "Two?" }""");
        var result = Assert.IsType<ObjectResult>(await limited.Ask(request, None));

        Assert.Equal(StatusCodes.Status429TooManyRequests, result.StatusCode);
        var error = Assert.IsType<AssistantErrorResponse>(result.Value);
        Assert.Equal("rate_limited", error.Error);
        Assert.Contains("today", error.Message);
        Assert.Equal("7200", request.HttpContext.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task Over_the_token_budget_is_a_429_until_UTC_midnight_and_no_model_call()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 14, 23, 0, 0, TimeSpan.Zero));
        // One answer from the fake model is 1,100 tokens: the first crosses the budget.
        var limited = Functions(new AssistantLimitOptions(0, 0, 1_000), clock);
        Ok(await limited.Ask(Request("""{ "question": "One?" }"""), None));
        Assert.Equal(1_100, (await limitsTable.GetEntityAsync<AssistantTokenCounterEntity>(Oid, "tokens")).Value.Tokens);
        var callsBefore = mini.Calls.Count;

        var request = Request("""{ "question": "Two?" }""");
        var result = Assert.IsType<ObjectResult>(await limited.Ask(request, None));

        Assert.Equal(StatusCodes.Status429TooManyRequests, result.StatusCode);
        var error = Assert.IsType<AssistantErrorResponse>(result.Value);
        Assert.Equal("budget_exceeded", error.Error);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.Equal("3600", request.HttpContext.Response.Headers.RetryAfter.ToString());
        Assert.Equal(callsBefore, mini.Calls.Count);

        clock.Advance(TimeSpan.FromHours(1));
        Ok(await limited.Ask(Request("""{ "question": "Next day?" }"""), None));
    }

    [Fact]
    public async Task The_token_budget_counts_the_lead_and_every_sub_agent()
    {
        mini.ToolRounds.Enqueue([("ask_accounts_agent", """{"question":"How much on fruit?"}""")]);
        accounts.Answer = (_, _) => Task.FromResult(
            new SubAgentResult("€12.", new AssistantUsage("gpt-5.4-mini", 2, 2_000, 0, 200), "accounts-v1"));

        var response = Ok(await functions.Ask(Request("""{ "question": "How much on fruit?" }"""), None));

        var tokens = (await limitsTable.GetEntityAsync<AssistantTokenCounterEntity>(Oid, "tokens")).Value;
        Assert.Equal(4_400, response.Usage.TotalTokens);
        Assert.Equal(4_400, tokens.Tokens);
    }

    [Fact]
    public async Task The_same_request_id_again_is_a_409_without_a_model_call()
    {
        var id = Guid.NewGuid();
        Ok(await functions.Ask(Request($$"""{ "question": "Hi", "requestId": "{{id}}" }"""), None));
        var callsBefore = mini.Calls.Count;

        var result = Assert.IsType<ConflictObjectResult>(
            await functions.Ask(Request($$"""{ "question": "Hi", "requestId": "{{id}}" }"""), None));

        Assert.Equal("duplicate_request", Assert.IsType<AssistantErrorResponse>(result.Value).Error);
        Assert.Equal(callsBefore, mini.Calls.Count);
        // Another id, or none, is a new question.
        Ok(await functions.Ask(Request($$"""{ "question": "Hi", "requestId": "{{Guid.NewGuid()}}" }"""), None));
        Ok(await functions.Ask(Request("""{ "question": "Hi" }"""), None));
    }

    [Fact]
    public async Task A_failed_answer_frees_its_request_id_for_a_retry()
    {
        var id = Guid.NewGuid();
        mini.ToolRounds.Enqueue([("ask_stock_agent", """{"question":"Top 10?"}""")]);
        stock.Answer = (_, _) => throw FailingChatClient.HttpError(StatusCodes.Status429TooManyRequests);
        var busy = Assert.IsType<ObjectResult>(
            await functions.Ask(Request($$"""{ "question": "Top 10 stocks?", "requestId": "{{id}}" }"""), None));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, busy.StatusCode);

        Ok(await functions.Ask(Request($$"""{ "question": "Top 10 stocks?", "requestId": "{{id}}" }"""), None));
    }

    [Fact]
    public async Task A_request_id_that_isnt_a_GUID_is_a_bad_request()
    {
        var result = Assert.IsType<BadRequestObjectResult>(
            await functions.Ask(Request("""{ "question": "Hi", "requestId": "abc" }"""), None));

        Assert.Equal("invalid_request_id", Assert.IsType<AssistantErrorResponse>(result.Value).Error);
        Assert.Empty(mini.Calls);
    }

    [Fact]
    public async Task The_models_route_isnt_limited()
    {
        var limited = Functions(new AssistantLimitOptions(1, 1, 1), TimeProvider.System);
        Ok(await limited.Ask(Request("""{ "question": "One?" }"""), None));
        Assert.Equal(
            StatusCodes.Status429TooManyRequests,
            Assert.IsType<ObjectResult>(await limited.Ask(Request("""{ "question": "Two?" }"""), None)).StatusCode);

        Assert.IsType<OkObjectResult>(await limited.Models(Request()));
    }

    private static AssistantResponse Ok(IActionResult result) =>
        Assert.IsType<AssistantResponse>(Assert.IsType<OkObjectResult>(result).Value);

    private async Task<AssistantUsageEntity> SavedRow(string answerId) =>
        (await table.GetEntityAsync<AssistantUsageEntity>(Oid, answerId)).Value;

    private static HttpRequest Request(
        string? body = null, bool signedIn = true, string scope = CallerAuthentication.BalanceScope) =>
        FakeHttp.Request(body, signedIn ? Oid : null, scope);

}
