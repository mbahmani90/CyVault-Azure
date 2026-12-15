using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CyVault.Api.Assistant.Agents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant;

/// <summary>
/// The nightly feedback intake (step 1 of docs/azure/assistant-feedback-to-evals.svg): turns one UTC
/// day's shared dislikes into cleaned eval candidates, one blob {yyyy-MM-dd}.json in the
/// eval-candidates container, for the GitHub cases workflow to pick up. No model call: personal data
/// is stripped in code (<see cref="FeedbackRedactor"/>), and no oid or answerId is written, only a
/// salted hash of them.
/// <para>
/// Window: the whole UTC day <c>[day 00:00, day+1 00:00)</c> by <c>RatedAt</c>. The timer runs at
/// 02:00 UTC and covers the day before (<see cref="DayBefore"/>), so a rerun, or a late run, covers the
/// same day and overwrites the same blob: the run is idempotent and days neither overlap nor leave gaps.
/// </para>
/// </summary>
public sealed class FeedbackIntake(
    IFeedbackIntakeSource source,
    IEvalCandidateStore store,
    FeedbackIntakeOptions options,
    TimeProvider clock,
    ILogger<FeedbackIntake> logger)
{
    /// <summary>The UTC day a run at <paramref name="runAt"/> covers: the one before it.</summary>
    public static DateOnly DayBefore(DateTimeOffset runAt) =>
        DateOnly.FromDateTime(runAt.UtcDateTime).AddDays(-1);

    /// <summary>The blob a day's candidates go to.</summary>
    public static string BlobName(DateOnly day) => $"{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.json";

    public async Task<FeedbackIntakeSummary> RunAsync(DateOnly day, CancellationToken cancellationToken)
    {
        if (!options.IsConfigured)
        {
            // Without a salt the ids could be reversed to users, so nothing is written: the workflow
            // then sees "didn't run", not "nothing new".
            logger.LogWarning("Feedback intake skipped: FeedbackIntake:Salt is empty, too short or its Key Vault secret isn't readable");
            return FeedbackIntakeSummary.Skipped;
        }

        var from = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var to = from.AddDays(1);

        // The source filters too; checked again here so the window rule lives in one place.
        var dislikes = (await source.ListDislikesAsync(from, to, cancellationToken))
            .Where(row => row.Rating == AssistantFeedbackStore.RatingText(AssistantRating.Down)
                          && row.RatedAt >= from && row.RatedAt < to)
            .ToList();
        var shared = dislikes.Where(row => row.Shared)
            .OrderByDescending(row => row.RatedAt)
            .ToList();

        // Newest first, so the cap keeps the newest; stops reading (and decrypting) once it's full.
        var candidates = new List<EvalCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int cleaned = 0, duplicates = 0, missing = 0;
        foreach (var row in shared)
        {
            if (candidates.Count >= options.MaxCandidates) break;

            var chat = await source.ReadSharedChatAsync(row.PartitionKey, row.RowKey, cancellationToken);
            if (chat is null)
            {
                missing++;
                continue;
            }

            var versions = await source.ReadPromptVersionsAsync(row.PartitionKey, row.RowKey, cancellationToken)
                           ?? new PromptVersions(string.IsNullOrEmpty(row.PromptVersion) ? chat.PromptVersion : row.PromptVersion);
            var candidate = Clean(row, chat, versions);
            cleaned++;

            var key = NormaliseQuestion(candidate.Question);
            if (key.Length == 0 || !seen.Add(key))
            {
                duplicates++;
                continue;
            }
            candidates.Add(candidate);
        }

        var file = new EvalCandidatesFile(
            day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), clock.GetUtcNow(), candidates);
        await store.WriteAsync(BlobName(day), BinaryData.FromString(Serialize(file)), cancellationToken);

        var summary = new FeedbackIntakeSummary(dislikes.Count, shared.Count, cleaned, duplicates, missing, candidates.Count);
        // Counts only, never the text.
        logger.LogInformation(
            "Feedback intake for {Day}: {Found} dislikes found, {Shared} shared, {Cleaned} cleaned, {Duplicates} duplicates dropped, {Missing} chats missing, {Written} candidates written",
            file.Date, summary.Found, summary.Shared, summary.Cleaned, summary.Duplicates, summary.Missing, summary.Written);
        return summary;
    }

    private EvalCandidate Clean(AssistantFeedbackEntity row, SharedChatRecord chat, PromptVersions versions)
    {
        string Redact(string? text) => FeedbackRedactor.Redact(text ?? "", row.PartitionKey, row.RowKey);

        var history = chat.History
            .TakeLast(MaxHistoryTurns)
            .Select(turn => new AssistantTurn(
                turn.Question is null ? null : Redact(turn.Question),
                turn.Answer is null ? null : Redact(turn.Answer)))
            .ToList();
        return new EvalCandidate(
            CandidateId(options.Salt!, row.PartitionKey, row.RowKey),
            Redact(chat.Question),
            Redact(chat.Answer),
            history,
            string.IsNullOrEmpty(row.Model) ? chat.Model : row.Model,
            versions,
            row.AnsweredAt,
            row.RatedAt);
    }

    /// <summary>The earlier turns kept with a candidate: the last three.</summary>
    public const int MaxHistoryTurns = 3;

    /// <summary>
    /// A stable id for one answer that can't be turned back into the user: HMAC-SHA256 of oid and
    /// answerId keyed with the salt, the first 12 bytes as hex.
    /// </summary>
    public static string CandidateId(string salt, string oid, string answerId)
    {
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(salt), Encoding.UTF8.GetBytes($"{oid}\n{answerId}"));
        return Convert.ToHexStringLower(hash.AsSpan(0, 12));
    }

    /// <summary>A question for dedupe: lower case, punctuation and symbols dropped, whitespace collapsed.</summary>
    public static string NormaliseQuestion(string question)
    {
        var builder = new StringBuilder(question.Length);
        var space = false;
        foreach (var c in question.ToLowerInvariant())
        {
            if (char.IsPunctuation(c) || char.IsSymbol(c)) continue;
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }
            if (space) builder.Append(' ');
            space = false;
            builder.Append(c);
        }
        return builder.ToString();
    }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    public static string Serialize(EvalCandidatesFile file) => JsonSerializer.Serialize(file, Json);
}

/// <summary>Where the intake reads from: the feedback table, the shared chats and the usage log.</summary>
public interface IFeedbackIntakeSource
{
    /// <summary>The dislikes rated in <c>[from, to)</c>, shared or not.</summary>
    Task<IReadOnlyList<AssistantFeedbackEntity>> ListDislikesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken);

    /// <summary>The shared chat, decrypted; null when it's gone.</summary>
    Task<SharedChatRecord?> ReadSharedChatAsync(string oid, string answerId, CancellationToken cancellationToken);

    /// <summary>Each agent's prompt version for the answer, from its usage row; null when there's no row.</summary>
    Task<PromptVersions?> ReadPromptVersionsAsync(string oid, string answerId, CancellationToken cancellationToken);
}

/// <summary>Where the intake writes: one blob per day, replaced on a rerun.</summary>
public interface IEvalCandidateStore
{
    Task WriteAsync(string blobName, BinaryData content, CancellationToken cancellationToken);
}

/// <summary>FeedbackIntake:* settings.</summary>
public sealed record FeedbackIntakeOptions(string? Salt, int MaxCandidates)
{
    public const int DefaultMaxCandidates = 10;

    /// <summary>Shorter salts are refused: the oid and answerId are guessable enough without one.</summary>
    public const int MinSaltLength = 16;

    /// <summary>
    /// False when there's no salt, it's too short, or its Key Vault reference didn't resolve (the
    /// secret isn't set yet): the Functions host then leaves the reference's own text in the setting.
    /// </summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Salt)
        && Salt.Length >= MinSaltLength
        && !Salt.StartsWith("@Microsoft.KeyVault", StringComparison.Ordinal);

    public static FeedbackIntakeOptions From(IConfigurationSection config) => new(
        config["Salt"],
        int.TryParse(config["MaxCandidates"], NumberStyles.Integer, CultureInfo.InvariantCulture, out var max) && max > 0
            ? max
            : DefaultMaxCandidates);
}

/// <summary>The prompt version of each agent that worked on an answer; a sub-agent the lead didn't ask is null.</summary>
public sealed record PromptVersions(string Lead, string? Accounts = null, string? Stock = null)
{
    /// <summary>
    /// From a usage row: its <c>Agents</c> JSON when it has one, else (rows from before the team lead,
    /// or unreadable JSON) only the lead's, from <c>PromptVersion</c>.
    /// </summary>
    public static PromptVersions FromUsageRow(AssistantUsageEntity row)
    {
        var lead = row.PromptVersion;
        string? accounts = null, stock = null;
        if (!string.IsNullOrWhiteSpace(row.Agents))
        {
            try
            {
                foreach (var agent in JsonSerializer.Deserialize<List<AgentRow>>(row.Agents, JsonSerializerOptions.Web) ?? [])
                {
                    if (string.IsNullOrEmpty(agent.PromptVersion)) continue;
                    switch (agent.Agent)
                    {
                        case AssistantChat.LeadAgent: lead = agent.PromptVersion; break;
                        case AccountsAgent.AgentId: accounts ??= agent.PromptVersion; break;
                        case StockAgent.AgentId: stock ??= agent.PromptVersion; break;
                    }
                }
            }
            catch (JsonException)
            {
                // Keep the lead's version from the row.
            }
        }
        return new PromptVersions(lead, accounts, stock);
    }

    private sealed record AgentRow(string? Agent, string? PromptVersion);
}

/// <summary>The blob the intake writes for one day.</summary>
public sealed record EvalCandidatesFile(string Date, DateTimeOffset GeneratedAt, IReadOnlyList<EvalCandidate> Candidates);

/// <summary>One cleaned shared dislike: no oid, no answerId, personal data replaced by tokens.</summary>
public sealed record EvalCandidate(
    string Id,
    string Question,
    string Answer,
    IReadOnlyList<AssistantTurn> History,
    string Model,
    PromptVersions PromptVersions,
    DateTimeOffset AnsweredAt,
    DateTimeOffset RatedAt);

/// <summary>What one run did, for the log line and tests.</summary>
public sealed record FeedbackIntakeSummary(int Found, int Shared, int Cleaned, int Duplicates, int Missing, int Written)
{
    public static readonly FeedbackIntakeSummary Skipped = new(0, 0, 0, 0, 0, 0) { WasSkipped = true };

    public bool WasSkipped { get; init; }
}
