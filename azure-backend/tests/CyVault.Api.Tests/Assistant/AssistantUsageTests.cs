using Azure.Data.Tables;
using CyVault.Api.Assistant;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CyVault.Api.Tests.Assistant;

public sealed class AssistantUsageTests
{
    private static readonly AssistantPricing Mini = new("USD", 0.75m, 0.075m, 4.50m);

    [Fact]
    public void Usage_adds_up_over_the_model_calls_of_one_answer()
    {
        var usage = AssistantUsage.None
            .Add("gpt-5.4-mini", 1_000, 0, 50)
            .Add("gpt-5.4-mini", 1_400, 1_000, 30)
            .Add("", 1_600, 1_280, 60);

        Assert.Equal(new AssistantUsage("gpt-5.4-mini", 3, 4_000, 2_280, 140), usage);
        Assert.Equal(4_140, usage.TotalTokens);
    }

    [Fact]
    public void Cached_input_is_charged_at_its_own_price()
    {
        var usage = new AssistantUsage("gpt-5.4-mini", 1, 1_000_000, 400_000, 100_000);

        // 600k uncached * 0.75 + 400k cached * 0.075 + 100k output * 4.50, per million.
        Assert.Equal(0.45m + 0.03m + 0.45m, Mini.CostOf(usage));
    }

    [Fact]
    public void Pricing_reads_from_the_settings_and_is_zero_when_unset()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Pricing:Currency"] = "USD",
            ["Pricing:InputPerMillion"] = "0.75",
            ["Pricing:CachedInputPerMillion"] = "0.075",
            ["Pricing:OutputPerMillion"] = "4.50",
        }).Build();

        Assert.Equal(Mini, AssistantPricing.From(config.GetSection("Pricing")));
        Assert.Equal(AssistantPricing.Unset, AssistantPricing.From(config.GetSection("Missing")));
    }

    [Fact]
    public void A_later_answer_gets_a_row_key_that_sorts_first()
    {
        var usage = new AssistantUsage("m", 1, 10, 0, 5);
        var earlier = AssistantUsageMapper.ToEntity("user-1", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), usage, "v1", 0.001m, "USD");
        var later = AssistantUsageMapper.ToEntity("user-1", new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), usage, "v1", 0.001m, "USD");

        Assert.Equal("user-1", later.PartitionKey);
        Assert.True(string.CompareOrdinal(later.RowKey, earlier.RowKey) < 0);
        Assert.Equal("0.001", later.Cost);
        Assert.Equal(15, later.TotalTokens);
        Assert.Equal("v1", later.PromptVersion);
    }

    [Fact]
    public void Every_prompt_version_keeps_its_fingerprint()
    {
        // Changed the instructions or a tool definition? Never edit a released version: add a new
        // one to AssistantPrompts.All and put its name and fingerprint here.
        var expected = new Dictionary<string, string>
        {
            ["v4"] = "34b5a811c40a1dc99c84ba8fe63cd8d4838216631f6cd0f59e48633592cefe18",
        };

        Assert.Equal(
            expected.OrderBy(e => e.Key),
            AssistantPrompts.All.ToDictionary(e => e.Key, e => e.Value.Fingerprint()).OrderBy(e => e.Key));
    }

    [Fact]
    public void Each_version_name_matches_its_key_and_the_default_and_overrides_are_registered()
    {
        Assert.All(AssistantPrompts.All, e => Assert.Equal(e.Key, e.Value.Version));
        Assert.Contains(AssistantPrompts.Default, AssistantPrompts.All.Keys);
        Assert.All(AssistantPrompts.Overrides.Values, version => Assert.Contains(version, AssistantPrompts.All.Keys));
    }

    [Fact]
    public void A_requested_version_wins_else_the_default()
    {
        Assert.Equal(AssistantPrompts.Default, AssistantPrompts.Resolve("gpt-5.4-mini").Version);
        Assert.Equal(AssistantPrompts.Default, AssistantPrompts.Resolve(null, "  ").Version);
        Assert.Equal("v4", AssistantPrompts.Resolve("any-model", "v4").Version);
    }

    [Fact]
    public void An_unknown_version_is_a_clear_error()
    {
        var error = Assert.Throws<ArgumentException>(() => AssistantPrompts.Resolve("gpt-5.4-mini", "v999"));
        Assert.Contains("v999", error.Message);
        Assert.Contains("v4", error.Message);
    }

    [Fact]
    public void The_chat_uses_and_reports_the_resolved_version()
    {
        var chat = new AssistantChat(null, "gpt-5.4-mini", new NoTools(), TimeProvider.System, NullLogger<AssistantChat>.Instance);

        Assert.Equal(AssistantPrompts.Default, chat.PromptVersion);
        Assert.Same(AssistantPrompts.All[AssistantPrompts.Default], chat.Prompt);
    }

    private sealed class NoTools : IAssistantToolRunner
    {
        public Task<string> RunAsync(string oid, OpenAI.Chat.ChatToolCall call, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}

/// <summary>Runs against Azurite, like the other table tests.</summary>
[Trait("Category", "Azurite")]
public sealed class AssistantUsageLogTests : IAsyncLifetime
{
    private readonly TableClient table = new(
        Environment.GetEnvironmentVariable("AZURITE_TABLES") ?? "UseDevelopmentStorage=true",
        "usage" + Guid.NewGuid().ToString("N")[..12]);

    public async Task InitializeAsync() => await table.CreateIfNotExistsAsync();

    public async Task DisposeAsync() => await table.DeleteAsync();

    [Fact]
    public async Task An_answer_saves_one_row_in_the_users_partition()
    {
        var log = new AssistantUsageLog(new AssistantUsageTable(table), NullLogger<AssistantUsageLog>.Instance);
        var at = new DateTimeOffset(2026, 12, 10, 15, 53, 0, TimeSpan.Zero);

        var answerId = await log.SaveAsync(
            "user-1", at, new AssistantUsage("gpt-5.4-mini", 2, 3_000, 1_000, 120), "v1", 0.0022m, "USD", CancellationToken.None);

        var rows = new List<AssistantUsageEntity>();
        await foreach (var row in table.QueryAsync<AssistantUsageEntity>(e => e.PartitionKey == "user-1")) rows.Add(row);
        var saved = Assert.Single(rows);
        Assert.Equal(at, saved.AnsweredAt);
        Assert.Equal(3_120, saved.TotalTokens);
        Assert.Equal("0.0022", saved.Cost);
        Assert.Equal("v1", saved.PromptVersion);
        Assert.Equal(saved.RowKey, answerId);
    }
}
