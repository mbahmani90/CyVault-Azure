using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Identity;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using CyVault.Api.Tests.Fakes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Assistant;

/// <summary>
/// The Python stock agent as the .NET app sees it: the setting that picks it, the request, the mapping,
/// the token, and that the team lead treats it like the C# agent. Registered as in Program, with a fake
/// server in place of the network.
/// </summary>
public sealed class PythonStockAgentTests
{
    private const string Oid = "user-a";
    private const string Question = "Which stock ranks best?";
    private const string SecretAnswer = "never log this answer";
    private const string LeadModel = "gpt-5.4";
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The sample both sides are tested against (test_contract.py in src/CyVault.Agents).</summary>
    private static readonly JsonNode Contract =
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "stock_ask_contract.json")))!;

    private static readonly AssistantModels Models = new(
    [
        new AssistantModel(LeadModel, "GPT-5.4", LeadModel, AssistantPricing.Unset),
        new AssistantModel("gpt-5.4-mini", "GPT-5.4 mini", "gpt-5.4-mini", AssistantPricing.Unset),
    ], LeadModel);

    private readonly FakeCredential credential = new();
    private readonly RecordingLogs logs = new();

    // ---- The setting ----

    private static PythonStockAgentOptions? Options(string? runtime, string? url = null, string? audience = null) =>
        PythonStockAgentOptions.From(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["StockAgent:Runtime"] = runtime,
                ["StockAgent:Url"] = url,
                ["StockAgent:Audience"] = audience,
            })
            .Build().GetSection("StockAgent"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("csharp")]
    [InlineData(" CSharp ")]
    public void The_csharp_agent_is_the_default_and_needs_no_url(string? runtime) =>
        Assert.Null(Options(runtime, url: "not a url"));

    [Theory]
    [InlineData("https://agents.example.com", "https://agents.example.com/")]
    [InlineData(" https://agents.example.com/api/stock/ask?code=key ", "https://agents.example.com/")]
    [InlineData("http://localhost:7072", "http://localhost:7072/")]
    [InlineData("http://127.0.0.1:7072/", "http://127.0.0.1:7072/")]
    [InlineData("http://[::1]:7072", "http://[::1]:7072/")]
    public void Python_takes_the_host_of_an_https_or_local_url(string url, string expected) =>
        Assert.Equal(new PythonStockAgentOptions(new Uri(expected), null), Options("Python", url, audience: " "));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("localhost:7072")]
    [InlineData("/api/stock/ask")]
    [InlineData("ftp://localhost")]
    [InlineData("file:///c:/agents")]
    [InlineData("http://agents.example.com?code=key")]
    [InlineData("http://localhost.example.com")]
    [InlineData("http://192.168.1.5:7072")]
    public void Python_without_an_https_or_local_url_fails(string? url)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Options("python", url));

        Assert.Contains("StockAgent:Url", error.Message);
        Assert.DoesNotContain("code=key", error.Message);
    }

    [Fact]
    public void An_unknown_runtime_fails_and_names_the_known_ones()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Options("pyhton", "http://localhost:7072"));

        Assert.Equal("StockAgent:Runtime \"pyhton\" must be csharp or python.", error.Message);
    }

    // ---- The request and the answer ----

    [Fact]
    public async Task It_sends_only_the_question_and_maps_the_answer()
    {
        var server = new FakeServer(Reply(Contract["response"]!.ToJsonString()));

        var result = await Agent(server).AskAsync((string)Contract["request"]!["question"]!, new AgentCaller(Oid), None);

        var request = Assert.Single(server.Requests);
        Assert.Equal("POST https://agents.example.com/api/stock/ask", request.Line);
        Assert.True(JsonNode.DeepEquals(Contract["request"], JsonNode.Parse(request.Body)), request.Body);
        Assert.DoesNotContain(Oid, request.Headers);
        // Without it the body goes in chunks, and a Python Function gets it empty.
        Assert.NotNull(request.ContentLength);
        Assert.Equal(
            new SubAgentResult(
                "Apple (AAPL) ranks first at $250.00 (€200.00).", new AssistantUsage("gpt-5.4-mini", 2, 3000, 800, 250), "stock-v3"),
            result);
        Assert.Empty(logs.Errors);
    }

    [Fact]
    public void Both_sides_allow_the_same_question_length() =>
        Assert.Equal(TeamLeadTools.MaxQuestionLength, (int)Contract["maxQuestionLength"]!);

    [Fact]
    public async Task A_model_that_isnt_on_the_list_keeps_its_tokens_and_is_logged_as_an_error()
    {
        var result = await Agent(new FakeServer(Reply(Answer(model: "gpt-other")))).AskAsync(Question, AgentCaller.None, None);

        // Not the default model's id: that would give it the wrong price without anybody noticing.
        Assert.Equal(new AssistantUsage("gpt-other", 1, 300, 0, 30), result.Usage);
        Assert.Contains("gpt-other", Assert.Single(logs.Errors));
    }

    [Fact]
    public async Task A_model_is_recorded_under_the_lists_own_id()
    {
        var result = await Agent(new FakeServer(Reply(Answer(model: "GPT-5.4-Mini")))).AskAsync(Question, AgentCaller.None, None);

        Assert.Equal("gpt-5.4-mini", result.Usage.Model);
        Assert.Empty(logs.Errors);
    }

    // ---- The token ----

    [Fact]
    public async Task Without_an_audience_no_token_is_sent()
    {
        var server = new FakeServer(Reply(Answer()));

        await Agent(server).AskAsync(Question, AgentCaller.None, None);

        Assert.DoesNotContain("Authorization", Assert.Single(server.Requests).Headers);
        Assert.Empty(credential.Scopes);
    }

    [Fact]
    public async Task With_an_audience_the_apps_own_token_is_sent()
    {
        var server = new FakeServer(Reply(Answer()));

        await Agent(server, audience: "api://stock-agent").AskAsync(Question, new AgentCaller(Oid), None);

        Assert.Contains("Authorization: Bearer app-token", Assert.Single(server.Requests).Headers);
        Assert.Equal("api://stock-agent/.default", Assert.Single(credential.Scopes));
    }

    [Fact]
    public void The_real_client_follows_no_redirects_and_waits_60_seconds()
    {
        using var services = Services(server: null).BuildServiceProvider();

        HttpMessageHandler handler = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(PythonStockAgent.HttpClientName);
        while (handler is DelegatingHandler { InnerHandler: { } inner }) handler = inner;

        Assert.False(Assert.IsType<SocketsHttpHandler>(handler).AllowAutoRedirect);
        var client = services.GetRequiredService<IHttpClientFactory>().CreateClient(PythonStockAgent.HttpClientName);
        Assert.Equal(TimeSpan.FromSeconds(60), client.Timeout);
    }

    // ---- Through the team lead ----

    [Fact]
    public async Task The_lead_gets_its_answer_and_counts_its_usage_like_the_csharp_agents()
    {
        var lead = LeadAsking(Question);

        var reply = await Lead(lead, Agent(new FakeServer(Reply(Contract["response"]!.ToJsonString()))))
            .AskAsync(LeadModel, Oid, "Best stock?", [], None);

        var result = ToolResult(lead);
        Assert.Equal("stock", result.GetProperty("agent").GetString());
        Assert.Equal("Apple (AAPL) ranks first at $250.00 (€200.00).", result.GetProperty("answer").GetString());
        Assert.Equal(["lead", "stock"], reply.Agents.Select(a => a.Agent));
        Assert.Equal(new AgentUsage("stock", "stock-v3", new AssistantUsage("gpt-5.4-mini", 2, 3000, 800, 250)), reply.Agents[1]);
        // The lead's 2 calls of 1,000 + 100 tokens, and the Python agent's.
        Assert.Equal(new AssistantUsage(LeadModel, 4, 5000, 800, 450), reply.Usage);
    }

    public static TheoryData<string> Failures =>
        ["400", "401", "429", "502", "503", "redirect", "unreachable", "timeout", "no token", "no body", "null", "{}", "html",
         "plain text", "null answer", "no usage", "no tokens", "blank model", "negative tokens", "no model calls"];

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task A_failure_is_unavailable_for_the_lead_and_leaks_nothing(string kind)
    {
        FakeServer.Respond respond = kind switch
        {
            "redirect" => Reply("", HttpStatusCode.TemporaryRedirect),
            "unreachable" => (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection refused")),
            "timeout" => NeverAnswer,
            "no token" => Reply(Answer()),
            "no body" => Reply(""),
            "null" => Reply("null"),
            "{}" => Reply("{}"),
            "html" => Reply($"<html>{SecretAnswer}</html>", contentType: "text/html"),
            // Starts like the JSON literal null: the JSON reader's own error would quote it.
            "plain text" => Reply(SecretAnswer),
            "null answer" => Reply("""{"answer":null,"promptVersion":"stock-v3","usage":{"model":"gpt-5.4-mini","modelCalls":1,"inputTokens":1,"cachedInputTokens":0,"outputTokens":1}}"""),
            "no usage" => Reply($$"""{"answer":"{{SecretAnswer}}","promptVersion":"stock-v3"}"""),
            "no tokens" => Reply($$"""{"answer":"{{SecretAnswer}}","promptVersion":"stock-v3","usage":{"model":"gpt-5.4-mini"} }"""),
            "blank model" => Reply(Answer(model: " ")),
            "negative tokens" => Reply(Answer(inputTokens: -300)),
            "no model calls" => Reply(Answer(modelCalls: 0)),
            _ => Reply($$"""{"error":"x","message":"{{SecretAnswer}}"}""", (HttpStatusCode)int.Parse(kind)),
        };
        if (kind == "no token") credential.Error = new CredentialUnavailableException("No Managed Identity here.");
        var agent = Agent(
            new FakeServer(respond), audience: kind == "no token" ? "api://stock-agent" : null,
            timeout: kind == "timeout" ? TimeSpan.FromMilliseconds(50) : null);
        var lead = LeadAsking(Question);

        var reply = await Lead(lead, agent).AskAsync(LeadModel, Oid, "Best stock?", [], None);

        // The same result as for the C# agent (TeamLeadTests), and nothing more.
        Assert.Equal($$"""{"agent":"stock","error":"{{AssistantChat.UnavailableError}}"}""", ToolResult(lead).GetRawText().Replace("\\u0027", "'"));
        Assert.Equal(["lead"], reply.Agents.Select(a => a.Agent));
        Assert.StartsWith("The stock agent couldn't answer", Assert.Single(logs.Errors));
        Assert.All(logs.All, line =>
        {
            Assert.DoesNotContain(SecretAnswer, line);
            Assert.DoesNotContain(Question, line);
        });
    }

    [Fact]
    public async Task The_user_hanging_up_cancels_the_call_and_isnt_an_agent_failure()
    {
        using var hangUp = new CancellationTokenSource();
        var server = new FakeServer((request, cancellationToken) =>
        {
            hangUp.Cancel();
            return NeverAnswer(request, cancellationToken);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Lead(LeadAsking(Question), Agent(server)).AskAsync(LeadModel, Oid, "Best stock?", [], hangUp.Token));

        Assert.Single(server.Requests);
        Assert.Empty(logs.Errors);
    }

    // ---- Helpers ----

    private static string Answer(string model = "gpt-5.4-mini", int inputTokens = 300, int modelCalls = 1) => JsonSerializer.Serialize(new
    {
        answer = SecretAnswer,
        promptVersion = "stock-v3",
        usage = new { model, modelCalls, inputTokens, cachedInputTokens = 0, outputTokens = 30 },
    });

    private static FakeServer.Respond Reply(
        string body, HttpStatusCode status = HttpStatusCode.OK, string contentType = "application/json") =>
        (_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, contentType),
        });

    private static async Task<HttpResponseMessage> NeverAnswer(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new InvalidOperationException("Not reached.");
    }

    /// <summary>The registrations Program makes for python; with a <paramref name="server"/>, it replaces the network.</summary>
    private IServiceCollection Services(FakeServer? server, string? audience = null, TimeSpan? timeout = null)
    {
        var services = new ServiceCollection()
            .AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .AddSingleton(Models)
            .AddPythonStockAgent(new PythonStockAgentOptions(new Uri("https://agents.example.com"), audience), credential);
        var http = services.AddHttpClient(PythonStockAgent.HttpClientName);
        if (server is not null) http.ConfigurePrimaryHttpMessageHandler(() => server);
        if (timeout is { } limit) http.ConfigureHttpClient(client => client.Timeout = limit);
        return services;
    }

    private ISubAgent Agent(FakeServer server, string? audience = null, TimeSpan? timeout = null) =>
        Services(server, audience, timeout).BuildServiceProvider().GetRequiredKeyedService<ISubAgent>(StockAgent.AgentId);

    private static FakeChatClient LeadAsking(string question)
    {
        var lead = new FakeChatClient("The lead's answer.");
        lead.ToolRounds.Enqueue([("ask_stock_agent", JsonSerializer.Serialize(new { question }))]);
        return lead;
    }

    private AssistantChat Lead(FakeChatClient lead, ISubAgent stock) => new(
        new Dictionary<string, ChatClient> { [LeadModel] = lead }, [FakeSubAgent.Accounts(), stock], TimeProvider.System,
        new LoggerFactory([logs]).CreateLogger<AssistantChat>());

    private static JsonElement ToolResult(FakeChatClient lead) =>
        JsonDocument.Parse(Assert.Single(lead.Calls[1].Messages.OfType<ToolChatMessage>()).Content[0].Text).RootElement.Clone();

    /// <summary>The Python app: answers from a function, and keeps what it was sent (read here, before the client disposes it).</summary>
    private sealed class FakeServer(FakeServer.Respond respond) : HttpMessageHandler
    {
        public delegate Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken cancellationToken);

        public List<(string Line, string Headers, long? ContentLength, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            // First: reading the body here would give it a length.
            var contentLength = request.Content!.Headers.ContentLength;
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Requests.Add(($"{request.Method} {request.RequestUri}", $"{request.Headers}{request.Content.Headers}", contentLength, body));
            return await respond(request, cancellationToken);
        }
    }

    /// <summary>The app's Managed Identity: a fixed token, or <see cref="Error"/>.</summary>
    private sealed class FakeCredential : TokenCredential
    {
        public Exception? Error { get; set; }
        public List<string> Scopes { get; } = [];

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken cancellationToken)
        {
            Scopes.AddRange(context.Scopes);
            return Error is null
                ? ValueTask.FromResult(new AccessToken("app-token", DateTimeOffset.MaxValue))
                : ValueTask.FromException<AccessToken>(Error);
        }

        public override AccessToken GetToken(TokenRequestContext context, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>Every log line of every class, HttpClient's own included, with the exception's full text.</summary>
    private sealed class RecordingLogs : ILoggerProvider, ILogger
    {
        private readonly List<(LogLevel Level, string Text)> lines = [];

        public IEnumerable<string> All => lines.Select(l => l.Text);
        public IEnumerable<string> Errors => lines.Where(l => l.Level >= LogLevel.Error).Select(l => l.Text);

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Dispose() { }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add((logLevel, $"{formatter(state, exception)} {exception}"));
    }
}
