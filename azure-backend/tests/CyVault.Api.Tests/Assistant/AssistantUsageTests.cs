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
    public void The_prompt_version_changes_with_the_prompt()
    {
        // Changed the instructions or a tool definition? Bump AssistantChat.PromptVersion, then put
        // the new version and fingerprint here.
        Assert.Equal(
            ("v4", "34b5a811c40a1dc99c84ba8fe63cd8d4838216631f6cd0f59e48633592cefe18"),
            (AssistantChat.PromptVersion, AssistantChat.PromptFingerprint()));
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
