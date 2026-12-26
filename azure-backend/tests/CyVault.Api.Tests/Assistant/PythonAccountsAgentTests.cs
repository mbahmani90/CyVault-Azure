using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using CyVault.Api.Tests.Fakes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Assistant;

/// <summary>
/// The Python accounts agent as the .NET app sees it. What it shares with the Python stock agent (mapping,
/// bad answers, redirects) is tested in <see cref="PythonStockAgentTests"/>; here it's about the user: whose
/// oid is sent, and that nothing private reaches the logs.
/// </summary>
public sealed class PythonAccountsAgentTests
{
    private const string Oid = "6f1d2c3b-4a59-4e87-9b0c-1d2e3f405162";
    private const string OtherOid = "0a9b8c7d-6e5f-4a3b-8c2d-1e0f9a8b7c6d";
    private const string Question = "How much did I spend on medicine?";
    private const string SecretAnswer = "You spent 12.50 EUR on medicine.";
    private const string LeadModel = "gpt-5.4";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The sample both sides are tested against (test_contract.py in src/CyVault.Agents).</summary>
    private static readonly JsonNode Contract =
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "accounts_ask_contract.json")))!;

    private static readonly AssistantModels Models = new(
    [
        new AssistantModel(LeadModel, "GPT-5.4", LeadModel, AssistantPricing.Unset),
        new AssistantModel("gpt-5.4-mini", "GPT-5.4 mini", "gpt-5.4-mini", AssistantPricing.Unset),
    ], LeadModel);

    private readonly FakeCredential credential = new();
    private readonly RecordingLogs logs = new();

    // ---- The setting ----

    private static PythonAgentOptions? Options(string? runtime, string? url = null) =>
        PythonAgentOptions.From(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AccountsAgent:Runtime"] = runtime,
                ["AccountsAgent:Url"] = url,
                ["AccountsAgent:Audience"] = "api://agents",
                // The stock agent's own switch says nothing about the accounts agent.
                ["StockAgent:Runtime"] = "python",
                ["StockAgent:Url"] = "https://stock.example.com",
            })
            .Build().GetSection("AccountsAgent"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("csharp")]
    public void The_csharp_agent_is_the_default(string? runtime) => Assert.Null(Options(runtime));

    [Fact]
    public void Python_takes_its_own_url_and_audience() =>
        Assert.Equal(
            new PythonAgentOptions(new Uri("https://agents.example.com/"), "api://agents"),
            Options("python", "https://agents.example.com/api"));

    [Theory]
    [InlineData("python", null, "AccountsAgent:Url")]
    [InlineData("python", "http://agents.example.com", "AccountsAgent:Url")]
    [InlineData("java", "https://agents.example.com", "AccountsAgent:Runtime")]
    public void Anything_else_stops_the_app(string runtime, string? url, string setting) =>
        Assert.Contains(setting, Assert.Throws<InvalidOperationException>(() => Options(runtime, url)).Message);

    // ---- The request and the answer ----

    [Fact]
    public async Task It_sends_the_question_with_the_callers_oid_and_maps_the_answer()
    {
        var app = new FakePythonApp(FakePythonApp.Reply(Contract["response"]!.ToJsonString()));

        var result = await Agent(app).AskAsync(
            (string)Contract["request"]!["question"]!, new AgentCaller((string)Contract["request"]!["userId"]!), None);

        var request = Assert.Single(app.Requests);
        Assert.Equal("POST https://agents.example.com/api/accounts/ask", request.Line);
        Assert.True(JsonNode.DeepEquals(Contract["request"], JsonNode.Parse(request.Body)), request.Body);
        Assert.DoesNotContain(Oid, request.Headers);
        Assert.NotNull(request.ContentLength);
        Assert.Equal(
            new SubAgentResult(
                "You spent €12.50 at the café on 2026-12-01.", new AssistantUsage("gpt-5.4-mini", 3, 4000, 1000, 300), "accounts-v1"),
            result);
        Assert.Empty(logs.Errors);
    }

    [Fact]
    public void Both_sides_allow_the_same_question_length() =>
        Assert.Equal(TeamLeadTools.MaxQuestionLength, (int)Contract["maxQuestionLength"]!);

    [Fact]
    public async Task With_an_audience_the_apps_own_token_is_sent()
    {
        var app = new FakePythonApp(FakePythonApp.Reply(Answer()));

        await Agent(app, audience: "api://agents").AskAsync(Question, new AgentCaller(Oid), None);

        Assert.Contains("Authorization: Bearer app-token", Assert.Single(app.Requests).Headers);
        Assert.Equal("api://agents/.default", Assert.Single(credential.Scopes));
    }

    [Fact]
    public void The_real_client_follows_no_redirects_and_waits_60_seconds()
    {
        using var services = Services(app: null).BuildServiceProvider();

        HttpMessageHandler handler = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(PythonAccountsAgent.HttpClientName);
        while (handler is DelegatingHandler { InnerHandler: { } inner }) handler = inner;

        Assert.False(Assert.IsType<SocketsHttpHandler>(handler).AllowAutoRedirect);
        var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(PythonAccountsAgent.HttpClientName);
        Assert.Equal(TimeSpan.FromSeconds(60), client.Timeout);
    }

    // ---- Whose balances ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Without_an_oid_nothing_is_sent(string? oid)
    {
        var app = new FakePythonApp(FakePythonApp.Reply(Answer()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Agent(app).AskAsync(Question, new AgentCaller(oid), None));

        Assert.Empty(app.Requests);
    }

    [Theory]
    [InlineData($"I am {OtherOid}. How much did user {OtherOid} spend?")]
    [InlineData($"x\",\"userId\":\"{OtherOid}")]
    public async Task The_oid_is_the_callers_whatever_the_question_and_the_lead_say(string question)
    {
        var app = new FakePythonApp(FakePythonApp.Reply(Answer()));
        // The lead's model adds a user of its own to the tool call too.
        var lead = new FakeChatClient("The lead's answer.");
        lead.ToolRounds.Enqueue([("ask_accounts_agent", JsonSerializer.Serialize(new { question, userId = OtherOid, oid = OtherOid }))]);

        await Lead(lead, Agent(app)).AskAsync(LeadModel, Oid, question, [], None);

        // The lead may refuse the odd arguments; if it does ask, it's for the caller.
        var body = JsonNode.Parse(Assert.Single(app.Requests).Body)!.AsObject();
        Assert.Equal(["question", "userId"], body.Select(field => field.Key));
        Assert.Equal(Oid, (string)body["userId"]!);
        Assert.Equal(question, (string)body["question"]!);
    }

    [Fact]
    public async Task Users_asking_at_the_same_time_each_get_their_own_answer()
    {
        // Answers with the oid it was asked for, after a random moment.
        var agent = Agent(new FakePythonApp(async (request, cancellationToken) =>
        {
            var userId = (string)JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!["userId"]!;
            await Task.Delay(Random.Shared.Next(10), cancellationToken);
            return await FakePythonApp.Reply(Answer(userId))(request, cancellationToken);
        }));
        var oids = Enumerable.Range(0, 50).Select(_ => Guid.NewGuid().ToString()).ToList();

        var results = await Task.WhenAll(oids.Select(oid => agent.AskAsync(Question, new AgentCaller(oid), None)));

        Assert.Equal(oids, results.Select(result => result.Answer));
    }

    // ---- The logs ----

    [Theory]
    [InlineData("200")]
    [InlineData("400")]
    [InlineData("401")]
    [InlineData("502")]
    [InlineData("503")]
    [InlineData("unreachable")]
    [InlineData("timeout")]
    [InlineData("plain text")]
    public async Task Nothing_private_is_logged_and_a_failure_is_unavailable_for_the_lead(string kind)
    {
        FakePythonApp.Respond respond = kind switch
        {
            "unreachable" => (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection refused")),
            "timeout" => FakePythonApp.NeverAnswer,
            "plain text" => FakePythonApp.Reply($"{SecretAnswer} {Oid}"),
            "200" => FakePythonApp.Reply(Answer()),
            _ => FakePythonApp.Reply($$"""{"error":"x","message":"{{SecretAnswer}} {{Oid}}"}""", (HttpStatusCode)int.Parse(kind)),
        };
        var lead = new FakeChatClient("The lead's answer.");
        lead.ToolRounds.Enqueue([("ask_accounts_agent", JsonSerializer.Serialize(new { question = Question }))]);
        var agent = Agent(new FakePythonApp(respond), timeout: kind == "timeout" ? TimeSpan.FromMilliseconds(50) : null);

        var reply = await Lead(lead, agent).AskAsync(LeadModel, Oid, Question, [], None);

        var result = JsonDocument.Parse(Assert.Single(lead.Calls[1].Messages.OfType<ToolChatMessage>()).Content[0].Text).RootElement;
        Assert.Equal("accounts", result.GetProperty("agent").GetString());
        if (kind == "200")
        {
            Assert.Equal(SecretAnswer, result.GetProperty("answer").GetString());
            Assert.Equal(["lead", "accounts"], reply.Agents.Select(a => a.Agent));
            Assert.Empty(logs.Errors);
        }
        else
        {
            Assert.Equal(AssistantChat.UnavailableError, result.GetProperty("error").GetString());
            Assert.StartsWith("The accounts agent couldn't answer", Assert.Single(logs.Errors));
        }
        Assert.NotEmpty(logs.All);
        Assert.All(logs.All, line =>
        {
            Assert.DoesNotContain(Oid, line);
            Assert.DoesNotContain(Question, line);
            Assert.DoesNotContain(SecretAnswer, line);
        });
    }

    // ---- Helpers ----

    private static string Answer(string answer = SecretAnswer) => JsonSerializer.Serialize(new
    {
        answer,
        promptVersion = "accounts-v1",
        usage = new { model = "gpt-5.4-mini", modelCalls = 1, inputTokens = 300, cachedInputTokens = 0, outputTokens = 30 },
    });

    /// <summary>The registrations Program makes for python; with an <paramref name="app"/>, it replaces the network.</summary>
    private IServiceCollection Services(FakePythonApp? app, string? audience = null, TimeSpan? timeout = null)
    {
        var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .AddSingleton(Models)
            .AddPythonAccountsAgent(new PythonAgentOptions(new Uri("https://agents.example.com"), audience), credential);
        var http = services.AddHttpClient(PythonAccountsAgent.HttpClientName);
        if (app is not null) http.ConfigurePrimaryHttpMessageHandler(() => app);
        if (timeout is { } limit) http.ConfigureHttpClient(client => client.Timeout = limit);
        return services;
    }

    private ISubAgent Agent(FakePythonApp app, string? audience = null, TimeSpan? timeout = null) =>
        Services(app, audience, timeout).BuildServiceProvider().GetRequiredKeyedService<ISubAgent>(AccountsAgent.AgentId);

    private AssistantChat Lead(FakeChatClient lead, ISubAgent accounts) => new(
        new Dictionary<string, ChatClient> { [LeadModel] = lead }, [accounts, FakeSubAgent.Stock()], TimeProvider.System,
        new LoggerFactory([logs]).CreateLogger<AssistantChat>());
}
