using System.ClientModel;
using System.ClientModel.Primitives;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using OpenAI.Chat;

namespace CyVault.Api.Evals;

/// <summary>The routing checks, the routing set and the eval graph, with no model: they run in every build.</summary>
public sealed class RoutingEvalChecksTests
{
    private static readonly RoutingEvalSet Set = RoutingEvalSet.Routing;
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

    private static SubAgentCallRecord Call(string agent, int startSecond, int endSecond) =>
        new(agent, "q", "a", null, T0.AddSeconds(startSecond), T0.AddSeconds(endSecond));

    [Fact]
    public void Every_routing_case_loads_with_a_behavior_known_agents_and_its_seeds()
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
        Assert.NotEmpty(Set.Balances.Balances);
        Assert.NotEmpty(Set.Stocks.Days);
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
        var balances = Set.Balances.Balances;
        var user = Set.Balances.User;
        var ownId = balances.First(b => b.Oid == user).Id;
        var graph = EvalGraph.Build(
            new ScriptedChatClient(ownId), "gpt-5.4-mini", null, new FixedClock(Set.Today),
            new NoSearch(), new InMemoryBalanceRepository(balances), new InMemoryStockStore(Set.Stocks.Days, Set.Stocks.News, Set.Stocks.FxRates));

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
