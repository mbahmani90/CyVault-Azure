using Azure.Data.Tables;
using CyVault.Api.Assistant;
using CyVault.Api.Tests.Fakes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CyVault.Api.Tests.Assistant;

/// <summary>The per-user question limits, token budget and request ids, against Azurite.</summary>
[Trait("Category", "Azurite")]
public sealed class AssistantLimitsTests : IAsyncLifetime
{
    private static readonly CancellationToken None = CancellationToken.None;
    private readonly string oid = Guid.NewGuid().ToString();
    private readonly ManualClock clock = new(new DateTimeOffset(2026, 12, 14, 10, 15, 0, TimeSpan.Zero));

    private readonly TableClient table = new(
        Environment.GetEnvironmentVariable("AZURITE_TABLES") ?? "UseDevelopmentStorage=true",
        "limits" + Guid.NewGuid().ToString("N")[..12]);

    public async Task InitializeAsync() => await table.CreateIfNotExistsAsync();

    public async Task DisposeAsync() => await table.DeleteAsync();

    private AssistantLimits Limits(int perMinute, int perDay, long tokensPerDay) => new(
        new AssistantLimitsTable(table), new AssistantLimitOptions(perMinute, perDay, tokensPerDay), clock,
        NullLogger<AssistantLimits>.Instance);

    [Fact]
    public async Task The_per_minute_limit_allows_exactly_the_limit_then_the_next_minute()
    {
        var limits = Limits(3, 0, 0);
        clock.Advance(TimeSpan.FromSeconds(45));

        for (var i = 0; i < 3; i++)
            Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(oid, null, None)).Outcome);
        var refused = await limits.TryStartAsync(oid, null, None);

        Assert.Equal(AssistantLimitOutcome.RateLimited, refused.Outcome);
        Assert.Equal(AssistantLimits.PerMinuteLimit, refused.Limit);
        Assert.Equal(15, refused.RetryAfterSeconds);
        // The refused one wasn't counted, and a new minute starts again from 0.
        Assert.Equal(3, (await Requests()).MinuteCount);
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(oid, null, None)).Outcome);
        Assert.Equal(1, (await Requests()).MinuteCount);
    }

    [Fact]
    public async Task The_per_day_limit_allows_exactly_the_limit_then_the_next_UTC_day()
    {
        var limits = Limits(0, 3, 0);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(oid, null, None)).Outcome);
            clock.Advance(TimeSpan.FromHours(1));
        }
        // 13:15 UTC.
        var refused = await limits.TryStartAsync(oid, null, None);

        Assert.Equal(AssistantLimitOutcome.RateLimited, refused.Outcome);
        Assert.Equal(AssistantLimits.PerDayLimit, refused.Limit);
        Assert.Equal(TimeSpan.FromMinutes(10 * 60 + 45), refused.RetryAfter);
        clock.Advance(refused.RetryAfter);
        Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(oid, null, None)).Outcome);
    }

    [Fact]
    public async Task When_both_are_used_up_the_day_decides_Retry_After()
    {
        var limits = Limits(1, 1, 0);
        await limits.TryStartAsync(oid, null, None);

        var refused = await limits.TryStartAsync(oid, null, None);

        Assert.Equal(AssistantLimits.PerDayLimit, refused.Limit);
        Assert.Equal(TimeSpan.FromMinutes(13 * 60 + 45), refused.RetryAfter);
    }

    [Fact]
    public async Task Parallel_requests_cant_get_past_the_limit()
    {
        var limits = Limits(5, 0, 0);

        var decisions = await Task.WhenAll(Enumerable.Range(0, 15).Select(_ => Task.Run(() => limits.TryStartAsync(oid, null, None))));

        Assert.Equal(5, decisions.Count(d => d.Outcome == AssistantLimitOutcome.Allowed));
        Assert.Equal(10, decisions.Count(d => d.Outcome == AssistantLimitOutcome.RateLimited));
        Assert.Equal(5, (await Requests()).MinuteCount);
    }

    [Fact]
    public async Task Parallel_answers_all_add_their_tokens()
    {
        var limits = Limits(0, 0, 1_000_000);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => limits.AddTokensAsync(oid, 100, None))));

        Assert.Equal(800, (await Tokens()).Tokens);
    }

    [Fact]
    public async Task The_budget_refuses_at_or_over_it_and_resets_the_next_UTC_day()
    {
        var limits = Limits(0, 0, 1_000);

        await limits.AddTokensAsync(oid, 999, None);
        Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(oid, null, None)).Outcome);
        await limits.AddTokensAsync(oid, 1, None);
        var atBudget = await limits.TryStartAsync(oid, null, None);
        await limits.AddTokensAsync(oid, 500, None);
        var overBudget = await limits.TryStartAsync(oid, null, None);

        Assert.Equal(AssistantLimitOutcome.BudgetExceeded, atBudget.Outcome);
        Assert.Equal(AssistantLimitOutcome.BudgetExceeded, overBudget.Outcome);
        // 10:15 UTC: until midnight.
        Assert.Equal(TimeSpan.FromMinutes(13 * 60 + 45), overBudget.RetryAfter);

        clock.Advance(overBudget.RetryAfter);
        Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(oid, null, None)).Outcome);
        await limits.AddTokensAsync(oid, 10, None);
        var tokens = await Tokens();
        Assert.Equal(10, tokens.Tokens);
        Assert.Equal("20261215", tokens.DayBucket);
    }

    [Fact]
    public async Task Zero_turns_each_check_off()
    {
        var off = Limits(0, 0, 0);
        for (var i = 0; i < 50; i++)
            Assert.Equal(AssistantLimitOutcome.Allowed, (await off.TryStartAsync(oid, null, None)).Outcome);
        await off.AddTokensAsync(oid, 1_000_000, None);
        // Nothing to count, so nothing is read or written.
        Assert.Empty(table.Query<TableEntity>().ToList());

        // Per minute off, per day on.
        var dayOnly = Limits(0, 20, 0);
        for (var i = 0; i < 20; i++)
            Assert.Equal(AssistantLimitOutcome.Allowed, (await dayOnly.TryStartAsync(oid, null, None)).Outcome);
        Assert.Equal(AssistantLimits.PerDayLimit, (await dayOnly.TryStartAsync(oid, null, None)).Limit);

        // Per day off, per minute on: a new minute is allowed again whatever the day's count.
        var minuteOnly = Limits(20, 0, 0);
        Assert.Equal(AssistantLimits.PerMinuteLimit, (await minuteOnly.TryStartAsync(oid, null, None)).Limit);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(AssistantLimitOutcome.Allowed, (await minuteOnly.TryStartAsync(oid, null, None)).Outcome);

        // The budget off: tokens far over any budget don't refuse.
        await Limits(0, 0, 1).AddTokensAsync(oid, 5_000, None);
        Assert.Equal(AssistantLimitOutcome.Allowed, (await Limits(0, 0, 0).TryStartAsync(oid, null, None)).Outcome);
    }

    [Fact]
    public async Task The_same_request_id_within_10_minutes_is_a_duplicate_and_isnt_counted()
    {
        var limits = Limits(5, 0, 0);
        var id = Guid.NewGuid();

        Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(oid, id, None)).Outcome);
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(AssistantLimitOutcome.Duplicate, (await limits.TryStartAsync(oid, id, None)).Outcome);
        Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(oid, Guid.NewGuid(), None)).Outcome);
        Assert.Equal(1, (await Requests()).MinuteCount);

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(oid, id, None)).Outcome);
    }

    [Fact]
    public async Task A_released_request_id_may_be_sent_again()
    {
        var limits = Limits(0, 0, 0);
        var id = Guid.NewGuid();
        await limits.TryStartAsync(oid, id, None);

        await limits.ReleaseAsync(oid, id, None);

        Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(oid, id, None)).Outcome);
        Assert.Equal(AssistantLimitOutcome.Duplicate, (await limits.TryStartAsync(oid, id, None)).Outcome);
    }

    [Fact]
    public async Task Parallel_requests_with_the_same_id_get_one_through()
    {
        var limits = Limits(0, 0, 0);
        var id = Guid.NewGuid();

        var decisions = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => limits.TryStartAsync(oid, id, None))));

        Assert.Single(decisions, d => d.Outcome == AssistantLimitOutcome.Allowed);
        Assert.Equal(5, decisions.Count(d => d.Outcome == AssistantLimitOutcome.Duplicate));
    }

    [Fact]
    public async Task Users_are_counted_apart()
    {
        var limits = Limits(1, 0, 0);
        await limits.TryStartAsync(oid, null, None);

        Assert.Equal(AssistantLimitOutcome.RateLimited, (await limits.TryStartAsync(oid, null, None)).Outcome);
        Assert.Equal(AssistantLimitOutcome.Allowed, (await limits.TryStartAsync(Guid.NewGuid().ToString(), null, None)).Outcome);
    }

    [Fact]
    public void Settings_default_to_10_a_minute_200_a_day_and_300k_tokens()
    {
        var empty = new ConfigurationBuilder().Build().GetSection("Assistant:Limits");
        Assert.Equal(new AssistantLimitOptions(10, 200, 300_000), AssistantLimitOptions.From(empty));

        var set = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Assistant:Limits:PerMinute"] = "0",
            ["Assistant:Limits:PerDay"] = "50",
            ["Assistant:Limits:TokensPerDay"] = "0",
        }).Build().GetSection("Assistant:Limits");
        Assert.Equal(new AssistantLimitOptions(0, 50, 0), AssistantLimitOptions.From(set));

        var negative = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Assistant:Limits:PerMinute"] = "-1",
        }).Build().GetSection("Assistant:Limits");
        Assert.Throws<InvalidOperationException>(() => AssistantLimitOptions.From(negative));
    }

    private async Task<AssistantRequestCounterEntity> Requests() =>
        (await table.GetEntityAsync<AssistantRequestCounterEntity>(oid, AssistantRequestCounterEntity.Row)).Value;

    private async Task<AssistantTokenCounterEntity> Tokens() =>
        (await table.GetEntityAsync<AssistantTokenCounterEntity>(oid, AssistantTokenCounterEntity.Row)).Value;
}
