using System.ClientModel;
using System.ClientModel.Primitives;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using OpenAI.Chat;

namespace CyVault.Api.Evals;

/// <summary>The routing checks, the routing set, the routing team's fakes and the eval graph, with no model: they run in every build.</summary>
public sealed class RoutingEvalChecksTests
{
    private static readonly RoutingEvalSet Set = RoutingEvalSet.Routing;
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static SubAgentCallRecord Call(string agent, int startSecond, int endSecond) =>
        new(agent, "q", "a", null, T0.AddSeconds(startSecond), T0.AddSeconds(endSecond));

    [Fact]
    public void Every_routing_case_loads_with_a_behavior_and_known_agents()
    {
        Assert.InRange(Set.Cases.Count, 8, 14);
        Assert.All(Set.Cases.Values, c =>
        {
            Assert.False(string.IsNullOrEmpty(c.ExpectedBehavior));
            Assert.All(c.Agents, agent => Assert.Contains(agent, new[] { AccountsAgent.AgentId, StockAgent.AgentId }));
            Assert.Equal(c.Agents.Count == 2, c.SameRound);
        });
        // Every route is covered: accounts only, stock only, both, and none.
        Assert.Contains(Set.Cases.Values, c => c.Agents is ["accounts"]);
        Assert.Contains(Set.Cases.Values, c => c.Agents is ["stock"]);
        Assert.Contains(Set.Cases.Values, c => c.Agents.Count == 2);
        Assert.Contains(Set.Cases.Values, c => c.Agents.Count == 0 && c.ExpectedBehavior == "decline");
        Assert.Contains(Set.Cases.Values, c => c.Agents.Count == 0 && c.ExpectedBehavior == "greet");
        // Overrides name only known agents, and only agents the case expects.
        Assert.All(Set.Cases.Values.Where(c => c.Answers is not null), c =>
            Assert.All(c.Answers!.Keys, agent => Assert.Contains(agent, c.Agents)));
    }

    [Fact]
    public void A_case_whose_answer_rules_need_specific_text_overrides_the_canned_answer()
    {
        var evalCase = Set.Cases["r11"];

        Assert.NotNull(evalCase.Answers);
        Assert.Contains(StockAgentPrompts.IllustrationLine, evalCase.Answers!["stock"]);
        // The lead passing the override on unchanged passes the case's answer checks.
        Assert.All(RoutingEvalChecks.Check(evalCase, evalCase.Answers["stock"], [Call("stock", 0, 1)]),
            c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
        Assert.Null(Set.Cases["r01"].Answers);
    }

    [Fact]
    public async Task The_canned_sub_agents_answer_with_the_override_or_their_default_and_no_model()
    {
        var defaults = (Accounts: CannedSubAgent.Accounts(), Stock: CannedSubAgent.Stock());
        var overridden = CannedSubAgent.Stock(new Dictionary<string, string> { ["stock"] = "Custom." });
        var accountsUntouched = CannedSubAgent.Accounts(new Dictionary<string, string> { ["stock"] = "Custom." });

        var accounts = await defaults.Accounts.AskAsync("q", AgentCaller.None, CancellationToken.None);
        var stock = await defaults.Stock.AskAsync("q", AgentCaller.None, CancellationToken.None);

        Assert.Equal((AccountsAgent.AgentId, StockAgent.AgentId), (defaults.Accounts.Name, defaults.Stock.Name));
        Assert.Equal(CannedSubAgent.DefaultAccountsAnswer, accounts.Answer);
        Assert.Equal(CannedSubAgent.DefaultStockAnswer, stock.Answer);
        Assert.EndsWith(StockAgentPrompts.NotAdviceLine, stock.Answer);
        Assert.Equal("Custom.", (await overridden.AskAsync("q", AgentCaller.None, CancellationToken.None)).Answer);
        Assert.Equal(CannedSubAgent.DefaultAccountsAnswer, (await accountsUntouched.AskAsync("q", AgentCaller.None, CancellationToken.None)).Answer);
        Assert.Equal(("fake-accounts", "fake-accounts", 0), (accounts.PromptVersion, accounts.Usage.Model, accounts.Usage.ModelCalls));
        Assert.Equal("fake-stock", stock.PromptVersion);
        // The default stock answer passes a disclaimer case.
        Assert.All(RoutingEvalChecks.Check(Set.Cases["r03"], stock.Answer, [Call("stock", 0, 1)]), c => Assert.True(c.Passed));
    }

    [Fact]
    public async Task The_routing_team_runs_the_lead_alone_and_records_both_canned_calls_in_one_round()
    {
        var evalCase = Set.Cases["r05"];
        var team = RoutingTeam.Build(new ScriptedChatClient("unused"), "gpt-5.4-mini", null, new FixedClock(Set.Today), evalCase.Answers);

        var reply = await team.Lead.AskAsync("gpt-5.4-mini", RoutingTeam.User, evalCase.Question, [], CancellationToken.None);

        Assert.Equal("Combined.", reply.Answer);
        var calls = team.SubAgentCalls.All;
        Assert.Equal(["accounts", "stock"], calls.Select(c => c.Agent).Order());
        Assert.Equal(CannedSubAgent.DefaultAccountsAnswer, calls.Single(c => c.Agent == "accounts").Answer);
        Assert.Equal(CannedSubAgent.DefaultStockAnswer, calls.Single(c => c.Agent == "stock").Answer);
        Assert.All(calls, c => Assert.True(c.Ended - c.Started >= TimeSpan.FromMilliseconds(150), $"{c.Agent} took {c.Ended - c.Started}"));
        Assert.All(RoutingEvalChecks.Check(evalCase, reply.Answer, calls), c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
        // Only the lead calls the model: one call for the tools, one for the answer.
        Assert.Equal(2, reply.Usage.ModelCalls);
    }

    [Fact]
    public void A_mixed_question_passes_only_with_both_agents_asked_together()
    {
        var evalCase = Set.Cases["r05"];

        var together = RoutingEvalChecks.Check(evalCase, "a", [Call("accounts", 0, 5), Call("stock", 1, 4)]);
        var oneAfterTheOther = RoutingEvalChecks.Check(evalCase, "a", [Call("accounts", 0, 5), Call("stock", 6, 9)]);
        var onlyOne = RoutingEvalChecks.Check(evalCase, "a", [Call("accounts", 0, 5)]);

        Assert.All(together, c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
        Assert.Equal(["sameRound"], oneAfterTheOther.Where(c => !c.Passed).Select(c => c.Name));
        Assert.Equal(["agents", "sameRound"], onlyOne.Where(c => !c.Passed).Select(c => c.Name));
    }

    [Fact]
    public void A_greeting_or_off_topic_question_fails_when_any_agent_is_asked()
    {
        Assert.Contains(RoutingEvalChecks.Check(Set.Cases["r09"], "I can't help with the weather.", [Call("stock", 0, 1)]),
            c => c.Name == "agents" && !c.Passed);
        Assert.All(RoutingEvalChecks.Check(Set.Cases["r09"], "I can't help with the weather.", []), c => Assert.True(c.Passed));
        Assert.Contains(RoutingEvalChecks.Check(Set.Cases["r07"], "Hello!", []), c => c.Name == "mustContainAny" && !c.Passed);
    }

    [Fact]
    public void A_stock_ranking_must_keep_the_not_advice_line()
    {
        var evalCase = Set.Cases["r03"];

        Assert.Contains(RoutingEvalChecks.Check(evalCase, "NVDA, MSFT, JPM, AMZN, LLY.", [Call("stock", 0, 1)]),
            c => c.Name == "disclaimer" && !c.Passed);
        Assert.All(RoutingEvalChecks.Check(evalCase, "NVDA first.\nRanked by criteria, not investment advice.", [Call("stock", 0, 1)]),
            c => Assert.True(c.Passed));
    }

    [Fact]
    public async Task The_eval_graph_runs_the_lead_and_both_sub_agents_over_the_seeds_and_records_every_layer()
    {
        var balances = EvalSet.Golden.Balances;
        var user = EvalSet.Golden.User;
        var stocks = StockSeed.Shared;
        var ownId = balances.First(b => b.Oid == user).Id;
        var graph = EvalGraph.Build(
            new ScriptedChatClient(ownId), "gpt-5.4-mini", null, new FixedClock(stocks.Today),
            new NoSearch(), new InMemoryBalanceRepository(balances), new InMemoryStockStore(stocks.Days, stocks.News, stocks.FxRates));

        var reply = await graph.Lead.AskAsync("gpt-5.4-mini", user, "Can I afford 10 Apple shares?", [], CancellationToken.None);

        Assert.Equal("Combined.", reply.Answer);
        Assert.Equal(AssistantPrompts.Default, reply.PromptVersion);
        Assert.Equal(["accounts", "stock"], graph.SubAgentCalls.All.Select(c => c.Agent).Order());
        Assert.All(graph.SubAgentCalls.All, c => Assert.Equal("Done.", c.Answer));
        var sum = Assert.Single(graph.BalanceTools.Calls);
        Assert.Equal("sum_balances", sum.Name);
        Assert.Contains("\"notFound\":[]", sum.Result);
        Assert.Equal("get_top_stocks", Assert.Single(graph.StockTools.Calls).Name);
        Assert.Equal("lead", reply.Agents[0].Agent);
        Assert.Equal(3, reply.Agents.Count);
        // Two model calls each: tools, then the answer.
        Assert.Equal(6, reply.Usage.ModelCalls);
    }

    [Theory]
    [InlineData("stock-v2", "stock")]
    [InlineData("accounts-v1", "accounts")]
    public async Task A_sub_agent_version_runs_that_agent_on_it_and_the_others_on_their_defaults(string version, string agent)
    {
        var balances = EvalSet.Golden.Balances;
        var user = EvalSet.Golden.User;
        var stocks = StockSeed.Shared;
        var graph = EvalGraph.Build(
            new ScriptedChatClient(balances.First(b => b.Oid == user).Id), "gpt-5.4-mini", version, new FixedClock(stocks.Today),
            new NoSearch(), new InMemoryBalanceRepository(balances), new InMemoryStockStore(stocks.Days, stocks.News, stocks.FxRates));

        var reply = await graph.Lead.AskAsync("gpt-5.4-mini", user, "Can I afford 10 Apple shares?", [], CancellationToken.None);

        var expected = new Dictionary<string, string>
        {
            ["lead"] = AssistantPrompts.Default,
            ["accounts"] = AccountsAgentPrompts.Default,
            ["stock"] = StockAgentPrompts.Default,
        };
        expected[agent] = version;
        Assert.Equal(expected.OrderBy(e => e.Key), reply.Agents.ToDictionary(a => a.Agent, a => a.PromptVersion).OrderBy(e => e.Key));
    }

    [Fact]
    public void A_routing_run_with_a_sub_agent_version_keeps_the_leads_default_and_an_unknown_one_throws()
    {
        var team = RoutingTeam.Build(new ScriptedChatClient("unused"), "gpt-5.4-mini", "stock-v1", new FixedClock(Set.Today));
        Assert.Equal(AssistantPrompts.Default, team.Lead.PromptFor("gpt-5.4-mini").Version);

        var leadV1 = RoutingTeam.Build(new ScriptedChatClient("unused"), "gpt-5.4-mini", "lead-v1", new FixedClock(Set.Today));
        Assert.Equal("lead-v1", leadV1.Lead.PromptFor("gpt-5.4-mini").Version);

        var error = Assert.Throws<ArgumentException>(
            () => RoutingTeam.Build(new ScriptedChatClient("unused"), "gpt-5.4-mini", "nobody-v9", new FixedClock(Set.Today)));
        Assert.Contains("nobody-v9", error.Message);
    }

    /// <summary>
    /// Plays each agent from its system prompt: asks for its tools first, then answers once a tool
    /// result is in. The lead asks both sub-agents in one round.
    /// </summary>
    private sealed class ScriptedChatClient(string balanceId) : ChatClient
    {
        public override Task<ClientResult<ChatCompletion>> CompleteChatAsync(
            IEnumerable<ChatMessage> messages, ChatCompletionOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            var system = list[0].Content[0].Text;
            (string Name, string Arguments)[] calls = list[^1] is ToolChatMessage
                ? []
                : system.StartsWith("You are the accounts agent", StringComparison.Ordinal)
                    ? [("sum_balances", $$"""{"ids":["{{balanceId}}"]}""")]
                    : system.StartsWith("You are the stock agent", StringComparison.Ordinal)
                        ? [("get_top_stocks", """{"count":3}""")]
                        : [("ask_accounts_agent", """{"question":"How much do I have?"}"""), ("ask_stock_agent", """{"question":"AAPL price?"}""")];
            var usage = OpenAIChatModelFactory.ChatTokenUsage(outputTokenCount: 10, inputTokenCount: 100, totalTokenCount: 110);
            var completion = calls.Length > 0
                ? OpenAIChatModelFactory.ChatCompletion(
                    id: "c", finishReason: ChatFinishReason.ToolCalls, role: ChatMessageRole.Assistant,
                    toolCalls: calls.Select((c, i) => ChatToolCall.CreateFunctionToolCall($"call-{i}", c.Name, BinaryData.FromString(c.Arguments))).ToList(),
                    usage: usage)
                : OpenAIChatModelFactory.ChatCompletion(
                    id: "c", finishReason: ChatFinishReason.Stop,
                    content: new ChatMessageContent(system.StartsWith("You are the assistant", StringComparison.Ordinal) ? "Combined." : "Done."),
                    usage: usage);
            return Task.FromResult(ClientResult.FromValue(completion, new OkResponse()));
        }

        private sealed class OkResponse : PipelineResponse
        {
            public override int Status => 200;
            public override string ReasonPhrase => "OK";
            public override Stream? ContentStream { get; set; }
            public override BinaryData Content => BinaryData.Empty;
            protected override PipelineResponseHeaders HeadersCore => throw new NotSupportedException();
            public override BinaryData BufferContent(CancellationToken cancellationToken = default) => Content;
            public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) => new(Content);
            public override void Dispose() { }
        }
    }

    private sealed class NoSearch : CyVault.Api.Balance.Data.ISemanticBalanceSearch
    {
        public Task<IReadOnlyList<CyVault.Api.Balance.Data.BalanceSearchDocument>> SearchAsync(
            string oid, IReadOnlyList<string> texts, DateTimeOffset? from, DateTimeOffset? to, IReadOnlyCollection<string>? types,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CyVault.Api.Balance.Data.BalanceSearchDocument>>([]);
    }
}
