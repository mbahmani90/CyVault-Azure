using System.Collections.Concurrent;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using CyVault.Api.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Assistant;

public sealed class AgentLoopTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task The_tool_calls_of_one_round_run_at_once_and_come_back_in_call_order()
    {
        var model = new FakeChatClient("Done.");
        model.ToolRounds.Enqueue([("slow", "{}"), ("medium", "{}"), ("fast", "{}")]);
        // Each tool waits until all three have started: run one by one, the first would never finish.
        var started = 0;
        var allStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finished = new ConcurrentQueue<string>();
        var agent = new TestAgent(async (_, call) =>
        {
            if (Interlocked.Increment(ref started) == 3) allStarted.SetResult();
            await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // The first call finishes last.
            await Task.Delay(call.FunctionName switch { "slow" => 150, "medium" => 75, _ => 0 });
            finished.Enqueue(call.FunctionName);
            return $"{{\"tool\":\"{call.FunctionName}\"}}";
        });

        var result = await agent.AskAsync(model, "user-1", "Go");

        Assert.Equal("Done.", result.Answer);
        Assert.Equal(["fast", "medium", "slow"], finished);
        var second = model.Calls[1].Messages;
        var results = second.OfType<ToolChatMessage>().ToList();
        Assert.Equal(["call-1-0", "call-1-1", "call-1-2"], results.Select(r => r.ToolCallId));
        Assert.Equal(["{\"tool\":\"slow\"}", "{\"tool\":\"medium\"}", "{\"tool\":\"fast\"}"], results.Select(r => r.Content[0].Text));
        // The model's request comes right before its results.
        Assert.IsType<AssistantChatMessage>(second[^4]);
    }

    [Fact]
    public async Task The_last_round_turns_tools_off_so_the_model_must_answer()
    {
        var model = new FakeChatClient("With what I have.");
        for (var i = 0; i < 10; i++) model.ToolRounds.Enqueue([("search", "{}")]);
        var agent = new TestAgent((_, _) => Task.FromResult("{}"));

        var result = await agent.AskAsync(model, "user-1", "Go");

        Assert.Equal("With what I have.", result.Answer);
        Assert.Equal(AgentLoop<string>.MaxRounds, model.Calls.Count);
        Assert.Equal(AssistantChat.MaxRounds, AgentLoop<string>.MaxRounds);
        Assert.All(model.Calls.Take(AgentLoop<string>.MaxRounds - 1), call =>
        {
            Assert.Null(call.Options!.ToolChoice);
            Assert.Single(call.Options.Tools);
        });
        Assert.NotNull(model.Calls[^1].Options!.ToolChoice);
        Assert.Equal(AgentLoop<string>.MaxRounds - 1, agent.Calls.Count);
    }

    [Fact]
    public async Task Usage_adds_up_over_every_model_call_under_the_chosen_id()
    {
        var model = new FakeChatClient("Total.", inputTokens: 1_200, outputTokens: 80);
        model.ToolRounds.Enqueue([("search", "{}")]);
        model.ToolRounds.Enqueue([("sum", "{}"), ("search", "{}")]);
        var agent = new TestAgent((_, _) => Task.FromResult("{}"));

        var result = await agent.AskAsync(model, "user-1", "Go");

        Assert.Equal(new AssistantUsage("test-model", 3, 3_600, 0, 240), result.Usage);
        Assert.Equal(3, agent.Calls.Count);
    }

    [Fact]
    public async Task Every_tool_runs_for_the_caller_the_loop_was_given()
    {
        var model = new FakeChatClient("Ok.");
        model.ToolRounds.Enqueue([("a", "{}"), ("b", "{}")]);
        var agent = new TestAgent((_, _) => Task.FromResult("{}"));

        await agent.AskAsync(model, "user-7", "Go");

        Assert.All(agent.Calls, c => Assert.Equal("user-7", c.Caller));
        var first = model.Calls[0].Messages;
        Assert.Equal("You are a test.", Assert.IsType<SystemChatMessage>(first[0]).Content[0].Text);
        Assert.Equal("Go", Assert.IsType<UserChatMessage>(first[1]).Content[0].Text);
    }

    [Fact]
    public async Task The_accounts_agent_runs_its_tools_through_the_loop_for_the_signed_in_user()
    {
        var model = new FakeChatClient("€42.50 on fruit.");
        model.ToolRounds.Enqueue([("search_balances", """{"texts":["fruit"]}"""), ("search_balances", """{"texts":["banana"]}""")]);
        model.ToolRounds.Enqueue([("sum_balances", """{"ids":["b1"]}""")]);
        var tools = new RecordingTools();
        var agent = new AccountsAgent(model, "gpt-5.4-mini", tools, TimeProvider.System, NullLogger<AccountsAgent>.Instance);

        var reply = await agent.AskAsync("How much on fruit?", new AgentCaller("user-1"), None);

        Assert.Equal("€42.50 on fruit.", reply.Answer);
        Assert.Equal(new AssistantUsage("gpt-5.4-mini", 3, 3_000, 0, 300), reply.Usage);
        Assert.Equal(3, tools.Calls.Count);
        Assert.All(tools.Calls, c => Assert.Equal("user-1", c.Oid));
        Assert.Equal(["search_balances", "sum_balances"], tools.Calls.Select(c => c.Name).Distinct());
        Assert.All(model.Calls, c => Assert.Equal(AssistantTools.All.Count, c.Options!.Tools.Count));
    }

    /// <summary>The smallest agent: one tool definition, a fixed prompt, tools from a function.</summary>
    private sealed class TestAgent(Func<string, ChatToolCall, Task<string>> run)
        : AgentLoop<string>(NullLogger.Instance)
    {
        private static readonly ChatTool Tool = ChatTool.CreateFunctionTool("search", "Searches.");

        public ConcurrentBag<(string Caller, string Name)> Calls { get; } = [];

        protected override string AgentName => "Test";

        public Task<AgentLoopResult> AskAsync(ChatClient client, string caller, string question) =>
            RunLoopAsync(
                new AgentSetup(client, "test-model", "t1", "You are a test.", [Tool]),
                [new UserChatMessage(question)], caller, None);

        protected override Task<string> RunToolAsync(string caller, ChatToolCall call, CancellationToken cancellationToken)
        {
            Calls.Add((caller, call.FunctionName));
            return run(caller, call);
        }
    }

    private sealed class RecordingTools : IAssistantToolRunner
    {
        public ConcurrentQueue<(string Oid, string Name)> Calls { get; } = new();

        public Task<string> RunAsync(string oid, ChatToolCall call, CancellationToken cancellationToken)
        {
            Calls.Enqueue((oid, call.FunctionName));
            return Task.FromResult("{}");
        }
    }
}
