using System.Globalization;
using System.Text.Json;
using Azure;
using Azure.Data.Tables;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant;

public enum AssistantLimitOutcome { Allowed, RateLimited, BudgetExceeded, Duplicate }

/// <summary>Whether a question may go to the model, and if not, why and when to try again.</summary>
public sealed record AssistantLimitDecision(AssistantLimitOutcome Outcome, TimeSpan RetryAfter, string? Limit = null)
{
    public static readonly AssistantLimitDecision Allowed = new(AssistantLimitOutcome.Allowed, TimeSpan.Zero);

    /// <summary>Whole seconds for the Retry-After header, at least 1.</summary>
    public int RetryAfterSeconds => Math.Max(1, (int)Math.Ceiling(RetryAfter.TotalSeconds));
}

/// <summary>
/// Abuse and cost protection for <c>POST /me/assistant</c>, per user (the token's oid), in the
/// assistantlimits table:
/// <list type="bullet">
/// <item>Questions per UTC minute and per UTC day, checked and counted before any model call.</item>
/// <item>Total tokens per UTC day: added after each answer, and the next question refused once the
/// day's total is at or over the budget. The total is kept in its own row, never recomputed from the
/// usage log.</item>
/// <item>An optional request id: the same one again within <see cref="DuplicateWindow"/> is refused.</item>
/// </list>
/// Every update is guarded by the row's ETag and retried when another request wrote first, so
/// parallel requests can't slip past a limit. If the retries run out the request is refused (fail
/// closed): it is the model calls that cost money.
/// </summary>
public sealed class AssistantLimits(
    AssistantLimitsTable table,
    AssistantLimitOptions options,
    TimeProvider clock,
    ILogger<AssistantLimits> logger)
{
    /// <summary>How long a request id is remembered.</summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Tries per update. Each failed try means another request wrote the row first, and every write
    /// that counts a question uses up the limit, so contention ends at the limit.
    /// </summary>
    public const int MaxAttempts = 10;

    public const string PerMinuteLimit = "per_minute";
    public const string PerDayLimit = "per_day";

    public AssistantLimitOptions Options => options;

    /// <summary>
    /// Checks the token budget, then the request id and the question counters, and counts this
    /// question when it may go ahead. Call it before any model call.
    /// </summary>
    public async Task<AssistantLimitDecision> TryStartAsync(string oid, Guid? requestId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();

        if (options.TokensPerDay > 0)
        {
            var tokens = await table.Client.GetEntityIfExistsAsync<AssistantTokenCounterEntity>(
                oid, AssistantTokenCounterEntity.Row, cancellationToken: cancellationToken);
            if (tokens.HasValue && tokens.Value!.DayBucket == DayBucket(now) && tokens.Value.Tokens >= options.TokensPerDay)
                return new AssistantLimitDecision(AssistantLimitOutcome.BudgetExceeded, UntilNextDay(now));
        }

        if (!options.CountsQuestions && requestId is null) return AssistantLimitDecision.Allowed;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var existing = await table.Client.GetEntityIfExistsAsync<AssistantRequestCounterEntity>(
                oid, AssistantRequestCounterEntity.Row, cancellationToken: cancellationToken);
            var row = existing.HasValue
                ? existing.Value!
                : new AssistantRequestCounterEntity { PartitionKey = oid };

            var decision = Decide(row, now, requestId);
            if (decision.Outcome != AssistantLimitOutcome.Allowed) return decision;

            if (await TryWriteAsync(row, existing.HasValue, cancellationToken)) return decision;
            await Backoff(cancellationToken);
        }

        logger.LogWarning("Couldn't count an assistant question for {ObjectId} after {Attempts} tries", oid, MaxAttempts);
        return new AssistantLimitDecision(AssistantLimitOutcome.RateLimited, TimeSpan.FromSeconds(1), PerMinuteLimit);
    }

    /// <summary>
    /// Forgets <paramref name="requestId"/> after the question failed (model busy, timeout), so the app
    /// can retry it with the same id. The question still counts towards the limits.
    /// </summary>
    public async Task ReleaseAsync(string oid, Guid requestId, CancellationToken cancellationToken)
    {
        try
        {
            for (var attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                var existing = await table.Client.GetEntityIfExistsAsync<AssistantRequestCounterEntity>(
                    oid, AssistantRequestCounterEntity.Row, cancellationToken: cancellationToken);
                if (!existing.HasValue) return;
                var row = existing.Value!;
                var recent = Recent(row);
                if (recent.RemoveAll(r => r.Id == requestId) == 0) return;
                row.RecentRequests = JsonSerializer.Serialize(recent, JsonSerializerOptions.Web);
                if (await TryWriteAsync(row, exists: true, cancellationToken)) return;
                await Backoff(cancellationToken);
            }
            logger.LogWarning("Couldn't release request {RequestId} for {ObjectId}", requestId, oid);
        }
        catch (RequestFailedException e)
        {
            logger.LogWarning(e, "Couldn't release request {RequestId} for {ObjectId}", requestId, oid);
        }
    }

    /// <summary>
    /// Adds one answer's total tokens (the lead and every sub-agent) to the caller's count for today.
    /// A failure is logged, not thrown: the user already has their answer.
    /// </summary>
    public async Task AddTokensAsync(string oid, int tokens, CancellationToken cancellationToken)
    {
        if (options.TokensPerDay <= 0 || tokens <= 0) return;
        var today = DayBucket(clock.GetUtcNow());
        try
        {
            for (var attempt = 1; attempt <= MaxAttempts; attempt++)
            {
                var existing = await table.Client.GetEntityIfExistsAsync<AssistantTokenCounterEntity>(
                    oid, AssistantTokenCounterEntity.Row, cancellationToken: cancellationToken);
                var row = existing.HasValue
                    ? existing.Value!
                    : new AssistantTokenCounterEntity { PartitionKey = oid };
                if (row.DayBucket != today)
                {
                    row.DayBucket = today;
                    row.Tokens = 0;
                }
                row.Tokens += tokens;

                if (await TryWriteAsync(row, existing.HasValue, cancellationToken)) return;
                await Backoff(cancellationToken);
            }
            logger.LogWarning("Couldn't add {Tokens} assistant tokens for {ObjectId} after {Attempts} tries", tokens, oid, MaxAttempts);
        }
        catch (RequestFailedException e)
        {
            logger.LogWarning(e, "Couldn't add {Tokens} assistant tokens for {ObjectId}", tokens, oid);
        }
    }

    /// <summary>The decision for this row; when allowed, the row is changed to count the question.</summary>
    private AssistantLimitDecision Decide(AssistantRequestCounterEntity row, DateTimeOffset now, Guid? requestId)
    {
        var recent = Recent(row);
        recent.RemoveAll(r => now - r.At >= DuplicateWindow);
        if (requestId is { } id && recent.Any(r => r.Id == id))
            return new AssistantLimitDecision(AssistantLimitOutcome.Duplicate, TimeSpan.Zero);

        var minute = MinuteBucket(now);
        var day = DayBucket(now);
        var minuteCount = row.MinuteBucket == minute ? row.MinuteCount : 0;
        var dayCount = row.DayBucket == day ? row.DayCount : 0;

        // The day first: when both are used up, the day's Retry-After is the one that matters.
        if (options.PerDay > 0 && dayCount >= options.PerDay)
            return new AssistantLimitDecision(AssistantLimitOutcome.RateLimited, UntilNextDay(now), PerDayLimit);
        if (options.PerMinute > 0 && minuteCount >= options.PerMinute)
            return new AssistantLimitDecision(AssistantLimitOutcome.RateLimited, UntilNextMinute(now), PerMinuteLimit);

        row.MinuteBucket = minute;
        row.MinuteCount = minuteCount + 1;
        row.DayBucket = day;
        row.DayCount = dayCount + 1;
        if (requestId is { } newId) recent.Add(new RecentRequest(newId, now));
        row.RecentRequests = JsonSerializer.Serialize(recent, JsonSerializerOptions.Web);
        return AssistantLimitDecision.Allowed;
    }

    /// <summary>Inserts or replaces the row if nobody else wrote it since it was read; false if someone did.</summary>
    private async Task<bool> TryWriteAsync<T>(T row, bool exists, CancellationToken cancellationToken)
        where T : class, ITableEntity
    {
        try
        {
            if (exists)
                await table.Client.UpdateEntityAsync(row, row.ETag, TableUpdateMode.Replace, cancellationToken);
            else
                await table.Client.AddEntityAsync(row, cancellationToken);
            return true;
        }
        // 412: the row changed since it was read; 409: another request created it first.
        catch (RequestFailedException e) when (e.Status is 409 or 412)
        {
            return false;
        }
    }

    // A short random wait, so requests that collided don't collide again.
    private static Task Backoff(CancellationToken cancellationToken) =>
        Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(5, 30)), cancellationToken);

    private static List<RecentRequest> Recent(AssistantRequestCounterEntity row)
    {
        if (string.IsNullOrEmpty(row.RecentRequests)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<RecentRequest>>(row.RecentRequests, JsonSerializerOptions.Web) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string MinuteBucket(DateTimeOffset now) =>
        now.UtcDateTime.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);

    public static string DayBucket(DateTimeOffset now) =>
        now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    private static TimeSpan UntilNextMinute(DateTimeOffset now)
    {
        var utc = now.UtcDateTime;
        var start = new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, utc.Minute, 0, DateTimeKind.Utc);
        return start.AddMinutes(1) - utc;
    }

    private static TimeSpan UntilNextDay(DateTimeOffset now) => now.UtcDateTime.Date.AddDays(1) - now.UtcDateTime;

    private sealed record RecentRequest(Guid Id, DateTimeOffset At);
}
