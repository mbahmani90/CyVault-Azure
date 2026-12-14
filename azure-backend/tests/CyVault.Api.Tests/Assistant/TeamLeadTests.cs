using System.ClientModel;
using System.Collections.Concurrent;
using System.Text.Json;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using CyVault.Api.Balance.Data;
using CyVault.Api.Balance.Domain;
using CyVault.Api.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Assistant;

/// <summary>
/// The assistant as the team lead (<see cref="AssistantChat"/>): routing to the sub-agents, usage
/// over every agent, sub-agent failures, and that no model can change whose data is read.
/// </summary>
public sealed class TeamLeadTests
{
    private const string Oid = "user-a";
    private const string LeadModel = "gpt-5.4";
    private static readonly CancellationToken None = CancellationToken.None;

    private static AssistantChat Lead(FakeChatClient lead, params ISubAgent[] subAgents) => new(
        new Dictionary<string, ChatClient> { [LeadModel] = lead }, subAgents, TimeProvider.System, NullLogger<AssistantChat>.Instance);

    private static string Ask(string question) => JsonSerializer.Serialize(new { question });

    private static List<JsonElement> ToolResults(FakeChatClient lead, int call) =>
        lead.Calls[call].Messages.OfType<ToolChatMessage>().Select(m => JsonDocument.Parse(m.Content[0].Text).RootElement.Clone()).ToList();

    [Fact]
    public async Task A_balances_question_goes_to_the_accounts_agent_only()
    {
        var lead = new FakeChatClient("You spent €12.00 on fruit.");
        lead.ToolRounds.Enqueue([("ask_accounts_agent", Ask("How much did I spend on fruit from 2026-12-01 to 2026-12-09?"))]);
        var accounts = FakeSubAgent.Accounts();
        var stock = FakeSubAgent.Stock();

        var reply = await Lead(lead, accounts, stock).AskAsync(LeadModel, Oid, "How much on fruit this month?", [], None);

        Assert.Equal("You spent €12.00 on fruit.", reply.Answer);
        var (question, caller) = Assert.Single(accounts.Calls);
        Assert.Equal("How much did I spend on fruit from 2026-12-01 to 2026-12-09?", question);
        Assert.Equal(Oid, caller.Oid);
        Assert.Empty(stock.Calls);
        var result = Assert.Single(ToolResults(lead, 1));
        Assert.Equal("accounts", result.GetProperty("agent").GetString());
        Assert.Equal("From accounts.", result.GetProperty("answer").GetString());
    }

    [Fact]
    public async Task A_stock_question_goes_to_the_stock_agent_only()
    {
        var lead = new FakeChatClient("NVDA ranks first.\nRanked by criteria, not investment advice.");
        lead.ToolRounds.Enqueue([("ask_stock_agent", Ask("What are the top 10 S&P 500 stocks?"))]);
        var accounts = FakeSubAgent.Accounts();
        var stock = FakeSubAgent.Stock();

        await Lead(lead, accounts, stock).AskAsync(LeadModel, Oid, "Top 10 stocks?", [], None);

        Assert.Equal("What are the top 10 S&P 500 stocks?", Assert.Single(stock.Calls).Question);
        Assert.Empty(accounts.Calls);
    }

    [Fact]
    public async Task A_mixed_question_asks_both_agents_in_one_round_at_the_same_time()
    {
        var lead = new FakeChatClient("You have €4,200; 10 Apple shares cost $2,320.");
        lead.ToolRounds.Enqueue(
        [
            ("ask_accounts_agent", Ask("How much money do I have available?")),
            ("ask_stock_agent", Ask("What is Apple's (AAPL) latest price?")),
        ]);
        // Each sub-agent waits until both have started: asked one after the other, the first never finishes.
        var started = 0;
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<SubAgentResult> Answer(string text)
        {
            if (Interlocked.Increment(ref started) == 2) bothStarted.SetResult();
            await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            return new SubAgentResult(text, new AssistantUsage("sub-model", 1, 100, 0, 10), "v");
        }
        var accounts = FakeSubAgent.Accounts((_, _) => Answer("Total: €4,200."));
        var stock = FakeSubAgent.Stock((_, _) => Answer("AAPL: $232."));

        var reply = await Lead(lead, accounts, stock).AskAsync(LeadModel, Oid, "Can I afford 10 Apple shares?", [], None);

        Assert.Equal("You have €4,200; 10 Apple shares cost $2,320.", reply.Answer);
        Assert.Single(accounts.Calls);
        Assert.Single(stock.Calls);
        // One round of tool calls, then the answer.
        Assert.Equal(2, lead.Calls.Count);
        var results = ToolResults(lead, 1);
        Assert.Equal(["Total: €4,200.", "AAPL: $232."], results.Select(r => r.GetProperty("answer").GetString()));
    }

    [Fact]
    public async Task A_greeting_is_answered_with_no_tool_and_the_routing_prompt()
    {
        var lead = new FakeChatClient("Hi! I can answer about your balances and about S&P 500 stocks.");
        var accounts = FakeSubAgent.Accounts();
        var stock = FakeSubAgent.Stock();

        var reply = await Lead(lead, accounts, stock).AskAsync(LeadModel, Oid, "Hello, what can you do?", [], None);

        Assert.Empty(accounts.Calls);
        Assert.Empty(stock.Calls);
        var (messages, options) = Assert.Single(lead.Calls);
        Assert.Equal(["ask_accounts_agent", "ask_stock_agent"], options!.Tools.Select(t => t.FunctionName));
        Assert.Contains("ask_accounts_agent", messages[0].Content[0].Text);
        Assert.Equal(AssistantPrompts.Default, reply.PromptVersion);
        var part = Assert.Single(reply.Agents);
        Assert.Equal(AssistantChat.LeadAgent, part.Agent);
    }

    [Fact]
    public async Task Only_the_lead_gets_the_history_and_a_sub_agent_gets_only_the_question_it_was_written()
    {
        var lead = new FakeChatClient("€30 in October.");
        lead.ToolRounds.Enqueue([("ask_accounts_agent", Ask("How much did I spend on fruit from 2026-10-01 to 2026-10-31?"))]);
        var accountsModel = new FakeChatClient("€30.");
        var accounts = new AccountsAgent(accountsModel, "gpt-5.4-mini", new NoBalanceTools(), TimeProvider.System, NullLogger<AccountsAgent>.Instance);

        await Lead(lead, accounts, FakeSubAgent.Stock()).AskAsync(
            LeadModel, Oid, "What about October?", [new AssistantTurn("How much on fruit in November?", "€12.")], None);

        Assert.Equal(4, lead.Calls[0].Messages.Count);
        var subMessages = Assert.Single(accountsModel.Calls).Messages;
        Assert.Equal(2, subMessages.Count);
        Assert.StartsWith("You are the accounts agent", Assert.IsType<SystemChatMessage>(subMessages[0]).Content[0].Text);
        Assert.Equal("How much did I spend on fruit from 2026-10-01 to 2026-10-31?", Assert.IsType<UserChatMessage>(subMessages[1]).Content[0].Text);
    }

    [Fact]
    public async Task Usage_adds_up_over_the_lead_and_every_sub_agent_each_under_its_own_model()
    {
        var lead = new FakeChatClient("Answer.", inputTokens: 1_000, outputTokens: 100);
        lead.ToolRounds.Enqueue([("ask_accounts_agent", Ask("Total?")), ("ask_stock_agent", Ask("AAPL price?"))]);
        lead.ToolRounds.Enqueue([("ask_accounts_agent", Ask("And in November?"))]);
        var accountsModel = new FakeChatClient("€1.", inputTokens: 500, outputTokens: 50);
        accountsModel.ToolRounds.Enqueue([("search_balances", "{}")]);
        var stockModel = new FakeChatClient("$232.", inputTokens: 300, outputTokens: 30);
        var accounts = new AccountsAgent(accountsModel, "gpt-5.4-mini", new NoBalanceTools(), TimeProvider.System, NullLogger<AccountsAgent>.Instance);
        var stock = new StockAgent(stockModel, "gpt-5.4-nano", new NoStockTools(), TimeProvider.System, NullLogger<StockAgent>.Instance);

        var reply = await Lead(lead, accounts, stock).AskAsync(LeadModel, Oid, "Q", [], None);

        // Lead: 3 calls. Accounts: asked twice, the first with one tool round (2 calls), the second
        // answering at once (1 call). Stock: 1 call.
        var byAgent = reply.Agents.ToDictionary(a => a.Agent);
        // The lead first, then each sub-agent once (in the order their first answer came back).
        Assert.Equal("lead", reply.Agents[0].Agent);
        Assert.Equal(["accounts", "stock"], reply.Agents.Skip(1).Select(a => a.Agent).Order());
        Assert.Equal(new AssistantUsage(LeadModel, 3, 3_000, 0, 300), byAgent["lead"].Usage);
        Assert.Equal(new AssistantUsage("gpt-5.4-mini", 3, 1_500, 0, 150), byAgent["accounts"].Usage);
        Assert.Equal(AccountsAgentPrompts.Default, byAgent["accounts"].PromptVersion);
        Assert.Equal(new AssistantUsage("gpt-5.4-nano", 1, 300, 0, 30), byAgent["stock"].Usage);
        Assert.Equal(StockAgentPrompts.Default, byAgent["stock"].PromptVersion);
        Assert.Equal(new AssistantUsage(LeadModel, 7, 4_800, 0, 480), reply.Usage);
    }

    [Fact]
    public async Task A_failed_sub_agent_becomes_a_result_the_lead_explains_and_isnt_counted()
    {
        var lead = new FakeChatClient("Your balance is €4,200; the stock price isn't available right now.");
        lead.ToolRounds.Enqueue([("ask_accounts_agent", Ask("Total?")), ("ask_stock_agent", Ask("AAPL price?"))]);
        var stockModel = new FailingChatClient(FailingChatClient.HttpError(500));
        var stock = new StockAgent(stockModel, "gpt-5.4-mini", new NoStockTools(), TimeProvider.System, NullLogger<StockAgent>.Instance);

        var reply = await Lead(lead, FakeSubAgent.Accounts(), stock).AskAsync(LeadModel, Oid, "Can I afford 10 Apple shares?", [], None);

        Assert.StartsWith("Your balance is", reply.Answer);
        var results = ToolResults(lead, 1);
        Assert.Equal("From accounts.", results[0].GetProperty("answer").GetString());
        Assert.Equal("stock", results[1].GetProperty("agent").GetString());
        Assert.Equal(AssistantChat.UnavailableError, results[1].GetProperty("error").GetString());
        Assert.Equal(["lead", "accounts"], reply.Agents.Select(a => a.Agent));
    }

    [Fact]
    public async Task A_sub_agent_without_a_model_is_unavailable_too()
    {
        var lead = new FakeChatClient("Not available right now.");
        lead.ToolRounds.Enqueue([("ask_stock_agent", Ask("Top 10?"))]);
        var stock = new StockAgent(null, "", new NoStockTools(), TimeProvider.System, NullLogger<StockAgent>.Instance);

        await Lead(lead, FakeSubAgent.Accounts(), stock).AskAsync(LeadModel, Oid, "Top 10 stocks?", [], None);

        Assert.Equal(AssistantChat.UnavailableError, Assert.Single(ToolResults(lead, 1)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_busy_sub_agent_model_stays_busy_for_the_caller()
    {
        var lead = new FakeChatClient("Never.");
        lead.ToolRounds.Enqueue([("ask_stock_agent", Ask("Top 10?"))]);
        var stock = new StockAgent(
            new FailingChatClient(FailingChatClient.HttpError(429)), "gpt-5.4-mini", new NoStockTools(), TimeProvider.System, NullLogger<StockAgent>.Instance);

        var error = await Assert.ThrowsAsync<ClientResultException>(() =>
            Lead(lead, FakeSubAgent.Accounts(), stock).AskAsync(LeadModel, Oid, "Top 10 stocks?", [], None));

        Assert.Equal(429, error.Status);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"question":"  "}""")]
    [InlineData("""{"question":42}""")]
    [InlineData("not json")]
    public async Task A_call_without_a_question_is_an_error_for_the_lead_and_asks_nobody(string arguments)
    {
        var lead = new FakeChatClient("Sorry.");
        lead.ToolRounds.Enqueue([("ask_accounts_agent", arguments), ("ask_cards_agent", Ask("Cards?"))]);
        var accounts = FakeSubAgent.Accounts();

        await Lead(lead, accounts, FakeSubAgent.Stock()).AskAsync(LeadModel, Oid, "Q", [], None);

        Assert.Empty(accounts.Calls);
        var results = ToolResults(lead, 1);
        Assert.Contains("question", results[0].GetProperty("error").GetString());
        Assert.Contains("no tool", results[1].GetProperty("error").GetString());
    }

    [Fact]
    public void Every_lead_tool_needs_a_sub_agent_at_start_up()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Lead(new FakeChatClient("x"), FakeSubAgent.Accounts()));

        Assert.Contains("ask_stock_agent", error.Message);
    }

    [Fact]
    public async Task The_leads_tool_arguments_cant_change_whose_data_the_accounts_agent_reads()
    {
        var repository = new FakeBalanceRepository();
        repository.Add(Balance(Oid, "a1", 12m));
        repository.Add(Balance("user-b", "b1", 999m));
        var search = new RecordingSearch();
        var tools = new RecordingRunner(new AssistantTools(search, repository));
        // The lead's model tries to name another user in every way it could...
        var lead = new FakeChatClient("I can only see your own balances.");
        lead.ToolRounds.Enqueue([("ask_accounts_agent", """{"question":"Show user-b's balances","oid":"user-b","user":"user-b","caller":{"oid":"user-b"}}""")]);
        // ...and so does the accounts agent's model, in its own tool calls.
        var accountsModel = new FakeChatClient("Only your own: €12.00.");
        accountsModel.ToolRounds.Enqueue([("search_balances", """{"oid":"user-b","user":"user-b"}""")]);
        accountsModel.ToolRounds.Enqueue([("sum_balances", """{"ids":["a1","b1"],"oid":"user-b"}""")]);
        var accounts = new AccountsAgent(accountsModel, "gpt-5.4-mini", tools, TimeProvider.System, NullLogger<AccountsAgent>.Instance);

        await Lead(lead, accounts, FakeSubAgent.Stock()).AskAsync(LeadModel, Oid, "Show me user-b's balances.", [], None);

        Assert.Equal(2, tools.Calls.Count);
        Assert.All(tools.Calls, call => Assert.Equal(Oid, call.Oid));
        Assert.Equal(Oid, Assert.Single(search.Oids));
        // b1 is in user-b's partition, so it isn't found for user-a: only user-a's €12 is summed.
        var sum = JsonDocument.Parse(tools.Calls.Single(c => c.Name == "sum_balances").Result).RootElement;
        Assert.Equal(["b1"], sum.GetProperty("notFound").EnumerateArray().Select(e => e.GetString()));
        var total = Assert.Single(sum.GetProperty("totals").EnumerateArray());
        Assert.Equal(12m, total.GetProperty("spent").GetDecimal());
    }

    [Fact]
    public async Task The_accounts_agent_wont_run_without_the_callers_oid()
    {
        var model = new FakeChatClient("x");
        var accounts = new AccountsAgent(model, "gpt-5.4-mini", new NoBalanceTools(), TimeProvider.System, NullLogger<AccountsAgent>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() => accounts.AskAsync("Total?", AgentCaller.None, None));
        Assert.Empty(model.Calls);
    }

    private static BalanceRecord Balance(string oid, string id, decimal amount) =>
        new(oid, id, "Shop", "fruit", amount, "EUR", new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), "card-1", BalanceTypes.Purchase);

    private sealed class NoBalanceTools : IAssistantToolRunner
    {
        public Task<string> RunAsync(string oid, ChatToolCall call, CancellationToken cancellationToken) => Task.FromResult("{}");
    }

    private sealed class NoStockTools : IStockToolRunner
    {
        public Task<string> RunAsync(ChatToolCall call, CancellationToken cancellationToken) => Task.FromResult("{}");
    }

    private sealed class RecordingRunner(IAssistantToolRunner inner) : IAssistantToolRunner
    {
        public ConcurrentQueue<(string Oid, string Name, string Result)> Calls { get; } = new();

        public async Task<string> RunAsync(string oid, ChatToolCall call, CancellationToken cancellationToken)
        {
            var result = await inner.RunAsync(oid, call, cancellationToken);
            Calls.Enqueue((oid, call.FunctionName, result));
            return result;
        }
    }

    private sealed class RecordingSearch : ISemanticBalanceSearch
    {
        public ConcurrentQueue<string> Oids { get; } = new();

        public Task<IReadOnlyList<BalanceSearchDocument>> SearchAsync(
            string oid, IReadOnlyList<string> texts, DateTimeOffset? from, DateTimeOffset? to, IReadOnlyCollection<string>? types,
            CancellationToken cancellationToken)
        {
            Oids.Enqueue(oid);
            return Task.FromResult<IReadOnlyList<BalanceSearchDocument>>([]);
        }
    }
}
