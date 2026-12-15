using System.Text.Json;
using CyVault.Api.Assistant;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Tests.Assistant;

/// <summary>The nightly feedback intake, offline: an in-memory source and store, no Azurite.</summary>
public sealed class FeedbackIntakeTests
{
    private const string Oid = "6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b";
    private const string Salt = "test-salt-0123456789abcdef";
    private static readonly DateOnly Day = new(2026, 12, 14);
    private static readonly DateTimeOffset DayStart = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 2, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly FakeSource source = new();
    private readonly FakeStore store = new();
    private readonly RecordingLogger logger = new();

    private FeedbackIntake Intake(int max = 10, string? salt = Salt) =>
        new(source, store, new FeedbackIntakeOptions(salt, max), new FixedClock(Now), logger);

    private string AnswerId(int n) => $"{n:D19}_{Guid.NewGuid():N}";

    private string AddDislike(
        string question, DateTimeOffset ratedAt, bool shared = true, string rating = "down", string oid = Oid,
        string answer = "You spent 30 EUR.", IReadOnlyList<AssistantTurn>? history = null)
    {
        var answerId = AnswerId(source.Rows.Count);
        source.Rows.Add(new AssistantFeedbackEntity
        {
            PartitionKey = oid,
            RowKey = answerId,
            Rating = rating,
            RatedAt = ratedAt,
            AnsweredAt = ratedAt.AddMinutes(-1),
            Model = "gpt-5.4-mini",
            PromptVersion = "lead-v1",
            Shared = shared,
        });
        if (shared)
        {
            source.Chats[(oid, answerId)] = new SharedChatRecord(
                answerId, "lead-v1", "gpt-5.4-mini", ratedAt.AddMinutes(-1), ratedAt,
                history ?? [], question, answer);
        }
        return answerId;
    }

    private EvalCandidatesFile Written() =>
        JsonSerializer.Deserialize<EvalCandidatesFile>(store.Blobs[FeedbackIntake.BlobName(Day)], JsonSerializerOptions.Web)!;

    [Fact]
    public void A_run_covers_the_utc_day_before_it()
    {
        Assert.Equal(new DateOnly(2026, 12, 14), FeedbackIntake.DayBefore(Now));
        Assert.Equal(new DateOnly(2026, 12, 14), FeedbackIntake.DayBefore(new DateTimeOffset(2026, 12, 15, 23, 59, 0, TimeSpan.Zero)));
        // 00:30 at UTC+1 is still 12-14 in UTC, so the day before is 12-13.
        Assert.Equal(new DateOnly(2026, 12, 13), FeedbackIntake.DayBefore(new DateTimeOffset(2026, 12, 15, 0, 30, 0, TimeSpan.FromHours(1))));
        Assert.Equal("2026-12-14.json", FeedbackIntake.BlobName(Day));
    }

    [Fact]
    public async Task Only_dislikes_rated_within_the_day_are_taken_start_inclusive_end_exclusive()
    {
        AddDislike("At the start?", DayStart);
        AddDislike("In the middle?", DayStart.AddHours(12));
        AddDislike("Just before the end?", DayStart.AddDays(1).AddTicks(-1));
        AddDislike("At the end?", DayStart.AddDays(1));
        AddDislike("The day before?", DayStart.AddTicks(-1));

        var summary = await Intake().RunAsync(Day, None);

        Assert.Equal(3, summary.Found);
        Assert.Equal(
            ["Just before the end?", "In the middle?", "At the start?"],
            Written().Candidates.Select(c => c.Question));
    }

    [Fact]
    public async Task Only_shared_dislikes_become_candidates()
    {
        AddDislike("Shared dislike?", DayStart.AddHours(1));
        AddDislike("Unshared dislike?", DayStart.AddHours(2), shared: false);
        AddDislike("A like?", DayStart.AddHours(3), rating: "up");

        var summary = await Intake().RunAsync(Day, None);

        Assert.Equal(2, summary.Found);
        Assert.Equal(1, summary.Shared);
        Assert.Equal(["Shared dislike?"], Written().Candidates.Select(c => c.Question));
    }

    [Fact]
    public async Task A_shared_row_whose_chat_is_gone_is_skipped_and_counted()
    {
        var answerId = AddDislike("Gone?", DayStart.AddHours(1));
        source.Chats.Remove((Oid, answerId));
        AddDislike("Still here?", DayStart.AddHours(2));

        var summary = await Intake().RunAsync(Day, None);

        Assert.Equal(1, summary.Missing);
        Assert.Equal(["Still here?"], Written().Candidates.Select(c => c.Question));
    }

    [Theory]
    [InlineData("Mail me at jane.doe+bank@mail.example.co.uk please", "Mail me at [email] please")]
    [InlineData("Call +351 912 345 678 now", "Call [phone] now")]
    [InlineData("Call (021) 555-1234-99 now", "Call [phone] now")]
    [InlineData("Call 912345678", "Call [phone]")]
    [InlineData("Send to PT50 0002 0123 1234 5678 9015 4 today", "Send to [iban] today")]
    [InlineData("Send to DE89370400440532013000", "Send to [iban]")]
    [InlineData("Card 4111 1111 1111 1111 is mine", "Card [card] is mine")]
    [InlineData("Card 4111-1111-1111-1111", "Card [card]")]
    [InlineData("Card 4111111111111", "Card [card]")]
    [InlineData("Ref 0b7d2c4e-1a2b-4c3d-9e8f-001122334455 failed", "Ref [id] failed")]
    [InlineData("Ref 0B7D2C4E1A2B4C3D9E8F001122334455 failed", "Ref [id] failed")]
    public void Each_kind_of_personal_data_is_replaced_by_its_token(string text, string expected) =>
        Assert.Equal(expected, FeedbackRedactor.Redact(text, Oid, "answer-1"));

    [Theory]
    [InlineData("How much did I spend on 2026-12-01?")]
    [InlineData("Between 2026-11-01 - 2026-11-30, over 12.50 EUR")]
    [InlineData("I paid 1,234.56 EUR at 10:30 on 14.12.2026")]
    [InlineData("Top 5 stocks by score in the S&P 500")]
    public void Dates_amounts_and_plain_text_are_kept(string text) =>
        Assert.Equal(text, FeedbackRedactor.Redact(text, Oid, "answer-1"));

    [Fact]
    public async Task The_users_oid_and_answer_id_never_reach_the_output()
    {
        var answerId = AddDislike(
            $"Why does {Oid.ToUpperInvariant()} show for me?",
            DayStart.AddHours(1),
            history: [new AssistantTurn($"My id {Oid}?", "Yes.")]);
        // The answer quotes its own id too.
        var chat = source.Chats[(Oid, answerId)];
        source.Chats[(Oid, answerId)] = chat with { Answer = $"Your id is {Oid}, answer {answerId}." };

        await Intake().RunAsync(Day, None);

        var json = store.Blobs[FeedbackIntake.BlobName(Day)];
        Assert.DoesNotContain(Oid, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(answerId, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(answerId.Split('_')[1], json, StringComparison.OrdinalIgnoreCase);
        var candidate = Assert.Single(Written().Candidates);
        Assert.Equal("Why does [id] show for me?", candidate.Question);
        Assert.Equal("Your id is [id], answer [id].", candidate.Answer);
        Assert.Equal("My id [id]?", candidate.History[0].Question);
    }

    [Fact]
    public async Task The_id_is_a_stable_salted_hash_that_changes_with_the_salt()
    {
        var answerId = AddDislike("Same answer?", DayStart.AddHours(1));

        await Intake().RunAsync(Day, None);
        var first = Assert.Single(Written().Candidates).Id;
        await Intake().RunAsync(Day, None);
        var second = Assert.Single(Written().Candidates).Id;

        Assert.Equal(first, second);
        Assert.Equal(FeedbackIntake.CandidateId(Salt, Oid, answerId), first);
        Assert.NotEqual(first, FeedbackIntake.CandidateId("another-salt-0123456789", Oid, answerId));
        Assert.Matches("^[0-9a-f]{24}$", first);
    }

    [Fact]
    public async Task Questions_that_differ_only_in_case_whitespace_or_punctuation_are_kept_once_the_newest()
    {
        AddDislike("How much on fruit?", DayStart.AddHours(1), answer: "older");
        AddDislike("  how MUCH   on fruit!! ", DayStart.AddHours(3), answer: "newest");
        AddDislike("How much, on fruit", DayStart.AddHours(2), answer: "middle");
        AddDislike("How much on fuel?", DayStart.AddHours(2));

        var summary = await Intake().RunAsync(Day, None);

        Assert.Equal(2, summary.Duplicates);
        var candidates = Written().Candidates;
        Assert.Equal(2, candidates.Count);
        Assert.Equal("newest", candidates[0].Answer);
        Assert.Equal("How much on fuel?", candidates[1].Question);
    }

    [Fact]
    public void Normalising_drops_case_punctuation_and_extra_whitespace() =>
        Assert.Equal("how much on fruit in nov", FeedbackIntake.NormaliseQuestion("  How MUCH,\ton fruit — in Nov.?! "));

    [Fact]
    public async Task At_most_max_candidates_are_written_newest_first()
    {
        for (var i = 0; i < 15; i++) AddDislike($"Question {i}?", DayStart.AddMinutes(i));

        var summary = await Intake(max: 10).RunAsync(Day, None);

        Assert.Equal(15, summary.Shared);
        Assert.Equal(10, summary.Written);
        Assert.Equal(
            Enumerable.Range(5, 10).Reverse().Select(i => $"Question {i}?"),
            Written().Candidates.Select(c => c.Question));
    }

    [Fact]
    public void Max_candidates_defaults_to_10()
    {
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build().GetSection("FeedbackIntake");
        Assert.Equal(10, FeedbackIntakeOptions.From(config).MaxCandidates);
    }

    [Fact]
    public async Task A_day_without_shared_dislikes_writes_an_empty_list()
    {
        AddDislike("Not shared?", DayStart.AddHours(1), shared: false);

        var summary = await Intake().RunAsync(Day, None);

        Assert.Equal(0, summary.Written);
        var file = Written();
        Assert.Equal("2026-12-14", file.Date);
        Assert.Empty(file.Candidates);
        Assert.Contains("\"candidates\": []", store.Blobs[FeedbackIntake.BlobName(Day)]);
    }

    [Fact]
    public async Task A_rerun_overwrites_the_same_blob()
    {
        AddDislike("First?", DayStart.AddHours(1));
        await Intake().RunAsync(Day, None);
        AddDislike("Second?", DayStart.AddHours(2));
        await Intake().RunAsync(Day, None);

        Assert.Single(store.Blobs);
        Assert.Equal(2, store.Writes);
        Assert.Equal(["Second?", "First?"], Written().Candidates.Select(c => c.Question));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("too-short")]
    [InlineData("@Microsoft.KeyVault(VaultName=kv;SecretName=feedback-intake-salt)")]
    public async Task Without_a_usable_salt_nothing_is_written(string? salt)
    {
        AddDislike("Anything?", DayStart.AddHours(1));

        var summary = await Intake(salt: salt).RunAsync(Day, None);

        Assert.True(summary.WasSkipped);
        Assert.Empty(store.Blobs);
    }

    [Fact]
    public async Task History_keeps_the_last_three_turns_cleaned()
    {
        AddDislike("Now?", DayStart.AddHours(1), history:
        [
            new AssistantTurn("Turn 1 a@b.io", "A1"),
            new AssistantTurn("Turn 2", "A2"),
            new AssistantTurn("Turn 3 call 912345678", "A3"),
            new AssistantTurn("Turn 4", null),
        ]);

        await Intake().RunAsync(Day, None);

        var history = Assert.Single(Written().Candidates).History;
        Assert.Equal(["Turn 2", "Turn 3 call [phone]", "Turn 4"], history.Select(t => t.Question));
        Assert.Null(history[2].Answer);
    }

    [Fact]
    public async Task Every_agents_prompt_version_comes_from_the_usage_row()
    {
        var withAll = AddDislike("Both agents?", DayStart.AddHours(2));
        source.Usage[(Oid, withAll)] = new AssistantUsageEntity
        {
            PromptVersion = "lead-v1",
            Agents = """[{"agent":"lead","promptVersion":"lead-v2"},{"agent":"accounts","promptVersion":"accounts-v1"},{"agent":"stock","promptVersion":"stock-v3"}]""",
        };
        var leadOnly = AddDislike("Old row?", DayStart.AddHours(1));
        source.Usage[(Oid, leadOnly)] = new AssistantUsageEntity { PromptVersion = "v4", Agents = "" };
        AddDislike("No usage row?", DayStart);

        await Intake().RunAsync(Day, None);

        var candidates = Written().Candidates;
        Assert.Equal(new PromptVersions("lead-v2", "accounts-v1", "stock-v3"), candidates[0].PromptVersions);
        Assert.Equal(new PromptVersions("v4"), candidates[1].PromptVersions);
        Assert.Equal(new PromptVersions("lead-v1"), candidates[2].PromptVersions);
    }

    [Fact]
    public async Task The_blob_has_the_agreed_json_shape()
    {
        var answerId = AddDislike("Shape?", DayStart.AddHours(5), history: [new AssistantTurn("Before?", "Yes.")]);
        source.Usage[(Oid, answerId)] = new AssistantUsageEntity
        {
            PromptVersion = "lead-v1",
            Agents = """[{"agent":"lead","promptVersion":"lead-v1"},{"agent":"accounts","promptVersion":"accounts-v1"}]""",
        };

        await Intake().RunAsync(Day, None);

        using var doc = JsonDocument.Parse(store.Blobs[FeedbackIntake.BlobName(Day)]);
        var root = doc.RootElement;
        Assert.Equal(["date", "generatedAt", "candidates"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("2026-12-14", root.GetProperty("date").GetString());
        Assert.Equal(Now, root.GetProperty("generatedAt").GetDateTimeOffset());
        var candidate = Assert.Single(root.GetProperty("candidates").EnumerateArray());
        Assert.Equal(
            ["id", "question", "answer", "history", "model", "promptVersions", "answeredAt", "ratedAt"],
            candidate.EnumerateObject().Select(p => p.Name));
        Assert.Equal("gpt-5.4-mini", candidate.GetProperty("model").GetString());
        Assert.Equal(DayStart.AddHours(5), candidate.GetProperty("ratedAt").GetDateTimeOffset());
        Assert.Equal(DayStart.AddHours(5).AddMinutes(-1), candidate.GetProperty("answeredAt").GetDateTimeOffset());
        var turn = Assert.Single(candidate.GetProperty("history").EnumerateArray());
        Assert.Equal("Before?", turn.GetProperty("question").GetString());
        Assert.Equal("Yes.", turn.GetProperty("answer").GetString());
        // Sub-agents the lead didn't ask are left out, not null.
        Assert.Equal(["lead", "accounts"], candidate.GetProperty("promptVersions").EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task The_log_has_counts_but_never_the_text()
    {
        AddDislike("Secret question jane@x.io?", DayStart.AddHours(1), answer: "Secret answer");

        await Intake().RunAsync(Day, None);

        var line = Assert.Single(logger.Messages);
        Assert.Contains("1 dislikes found, 1 shared, 1 cleaned, 0 duplicates dropped, 0 chats missing, 1 candidates written", line);
        Assert.DoesNotContain("Secret", line);
        Assert.DoesNotContain(Oid, line);
    }

    private sealed class FakeSource : IFeedbackIntakeSource
    {
        public List<AssistantFeedbackEntity> Rows { get; } = [];
        public Dictionary<(string, string), SharedChatRecord> Chats { get; } = [];
        public Dictionary<(string, string), AssistantUsageEntity> Usage { get; } = [];

        // Returns every dislike, whatever the window, so the intake's own window check is tested.
        public Task<IReadOnlyList<AssistantFeedbackEntity>> ListDislikesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AssistantFeedbackEntity>>(Rows.Where(r => r.Rating == "down").ToList());

        public Task<SharedChatRecord?> ReadSharedChatAsync(string oid, string answerId, CancellationToken cancellationToken) =>
            Task.FromResult(Chats.GetValueOrDefault((oid, answerId)));

        public Task<PromptVersions?> ReadPromptVersionsAsync(string oid, string answerId, CancellationToken cancellationToken) =>
            Task.FromResult(Usage.TryGetValue((oid, answerId), out var row) ? PromptVersions.FromUsageRow(row) : null);
    }

    private sealed class FakeStore : IEvalCandidateStore
    {
        public Dictionary<string, string> Blobs { get; } = [];
        public int Writes { get; private set; }

        public Task WriteAsync(string blobName, BinaryData content, CancellationToken cancellationToken)
        {
            Blobs[blobName] = content.ToString();
            Writes++;
            return Task.CompletedTask;
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class RecordingLogger : ILogger<FeedbackIntake>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
