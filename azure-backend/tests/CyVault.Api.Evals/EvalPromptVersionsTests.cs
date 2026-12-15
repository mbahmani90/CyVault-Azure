using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using Microsoft.Extensions.Logging.Abstractions;

namespace CyVault.Api.Evals;

/// <summary>EVAL_PROMPT_VERSION goes to the agent whose catalog has the version, with no model.</summary>
public sealed class EvalPromptVersionsTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void No_version_forces_nothing(string? version)
    {
        Assert.Equal(EvalPromptVersions.None, EvalPromptVersions.Resolve(version));
    }

    [Fact]
    public void A_lead_version_forces_only_the_lead()
    {
        Assert.Equal(new EvalPromptVersions("lead-v1", null, null), EvalPromptVersions.Resolve(" lead-v1 "));
    }

    [Fact]
    public void An_accounts_version_forces_only_the_accounts_agent()
    {
        var versions = EvalPromptVersions.Resolve("accounts-v1");

        Assert.Null(versions.Lead);
        Assert.Same(AccountsAgentPrompts.All["accounts-v1"], versions.Accounts);
        Assert.Null(versions.Stock);
    }

    [Fact]
    public void A_stock_version_forces_only_the_stock_agent()
    {
        var versions = EvalPromptVersions.Resolve("stock-v1");

        Assert.Null(versions.Lead);
        Assert.Null(versions.Accounts);
        Assert.Same(StockAgentPrompts.All["stock-v1"], versions.Stock);
    }

    [Fact]
    public void An_unknown_version_throws_naming_it_and_the_known_ones()
    {
        var error = Assert.Throws<ArgumentException>(() => EvalPromptVersions.Resolve("stock-v99"));

        Assert.Contains("\"stock-v99\"", error.Message);
        Assert.Contains(AssistantPrompts.Default, error.Message);
        Assert.Contains(AccountsAgentPrompts.Default, error.Message);
        Assert.Contains(StockAgentPrompts.Default, error.Message);
    }

    [Fact]
    public void The_sub_agents_use_a_forced_prompt_and_their_default_without_one()
    {
        var clock = new FixedClock(new DateOnly(2026, 12, 14));
        var forced = new StockAgent(null, "m", new NoStockTools(), clock, NullLogger<StockAgent>.Instance, StockAgentPrompts.All["stock-v1"]);
        var plain = new StockAgent(null, "m", new NoStockTools(), clock, NullLogger<StockAgent>.Instance);

        Assert.Equal("stock-v1", forced.Prompt.Version);
        Assert.Equal(StockAgentPrompts.Default, plain.Prompt.Version);
    }

    private sealed class NoStockTools : IStockToolRunner
    {
        public Task<string> RunAsync(OpenAI.Chat.ChatToolCall call, CancellationToken cancellationToken) => Task.FromResult("{}");
    }
}
