using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using CyVault.Api.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Assistant;

public sealed class AccountsAgentTests
{
    [Fact]
    public void The_prompt_has_the_banking_rules_the_balance_tools_and_a_pinned_fingerprint()
    {
        var prompt = AccountsAgentPrompts.Current;

        Assert.Contains("Never add numbers yourself", prompt.Instructions);
        Assert.Contains("only see the balances of the person asking", prompt.Instructions);
        Assert.Contains("can't make transfers", prompt.Instructions);
        Assert.Equal(["search_balances", "sum_balances"], prompt.Tools.Select(t => t.FunctionName));
        Assert.All(AccountsAgentPrompts.All, e => Assert.Equal(e.Key, e.Value.Version));

        // Changed the instructions or a tool? Never edit a released version: add a new one. New versions
        // get their fingerprint in Prompts/accounts/fingerprints.json (the prompt drafter's promote).
        PromptFingerprints.AssertPinned(
            "accounts",
            AccountsAgentPrompts.All,
            new Dictionary<string, string>
            {
                ["accounts-v1"] = "f599d0fd221d5861db9b8a5760a23977a5076c95357410e2f5631f36ee82b9df",
            });
    }

    [Fact]
    public void The_lead_prompt_holds_routing_only()
    {
        var lead = AssistantPrompts.All[AssistantPrompts.Default];

        Assert.Equal(["ask_accounts_agent", "ask_stock_agent"], lead.Tools.Select(t => t.FunctionName));
        Assert.Contains("same reply", lead.Instructions);
        Assert.Contains(StockAgentPrompts.NotAdviceLine, lead.Instructions);
        // The banking and stock details live in the sub-agents' prompts.
        Assert.DoesNotContain("search_balances", lead.Instructions);
        Assert.DoesNotContain("sum_balances", lead.Instructions);
        Assert.DoesNotContain("get_top_stocks", lead.Instructions);
    }

    [Fact]
    public void The_model_setting_falls_back_to_the_assistants_default()
    {
        var models = new AssistantModels(
            [
                new AssistantModel("gpt-5.4-mini", "mini", "mini-deployment", AssistantPricing.Unset),
                new AssistantModel("gpt-5.4", "5.4", "large-deployment", AssistantPricing.Unset),
            ],
            "gpt-5.4-mini");

        Assert.Equal("gpt-5.4-mini", AccountsAgent.ResolveModel(models, null)!.Id);
        Assert.Equal("gpt-5.4", AccountsAgent.ResolveModel(models, "GPT-5.4")!.Id);
        Assert.Null(AccountsAgent.ResolveModel(new AssistantModels([], null), ""));
        var error = Assert.Throws<InvalidOperationException>(() => AccountsAgent.ResolveModel(models, "o3"));
        Assert.Contains("AccountsAgent:Model", error.Message);
    }

    [Fact]
    public async Task The_agent_sends_its_own_prompt_with_todays_date_and_both_tools()
    {
        var model = new FakeChatClient("€12.");
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero));
        var agent = new AccountsAgent(model, "gpt-5.4-mini", new NoTools(), clock, NullLogger<AccountsAgent>.Instance);

        var result = await agent.AskAsync("How much on fruit?", new AgentCaller("user-1"), CancellationToken.None);

        Assert.Equal(AccountsAgentPrompts.Default, result.PromptVersion);
        Assert.Equal(new AssistantUsage("gpt-5.4-mini", 1, 1_000, 0, 100), result.Usage);
        var (messages, options) = Assert.Single(model.Calls);
        Assert.Contains("Today is 2026-12-14.", messages[0].Content[0].Text);
        Assert.Equal(2, options!.Tools.Count);
        Assert.True(agent.IsConfigured);
        Assert.False(new AccountsAgent(null, "", new NoTools(), clock, NullLogger<AccountsAgent>.Instance).IsConfigured);
    }

    private sealed class NoTools : IAssistantToolRunner
    {
        public Task<string> RunAsync(string oid, ChatToolCall call, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
