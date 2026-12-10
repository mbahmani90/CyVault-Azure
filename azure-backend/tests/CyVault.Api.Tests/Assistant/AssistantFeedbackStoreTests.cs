using Azure.Data.Tables;
using Azure.Storage.Blobs;
using CyVault.Api.Assistant;
using CyVault.Api.Crypto;
using Microsoft.Extensions.Logging.Abstractions;

namespace CyVault.Api.Tests.Assistant;

/// <summary>Runs against Azurite (tables and blobs), like the other storage tests.</summary>
[Trait("Category", "Azurite")]
public sealed class AssistantFeedbackStoreTests : IAsyncLifetime
{
    private static readonly string Storage = Environment.GetEnvironmentVariable("AZURITE") ?? "UseDevelopmentStorage=true";
    private static readonly DateTimeOffset AnsweredAt = new(2026, 12, 10, 15, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly string suffix = Guid.NewGuid().ToString("N")[..12];
    private readonly TableClient usageTable;
    private readonly TableClient feedbackTable;
    private readonly BlobContainerClient container;
    private readonly FakeEncryption encryption = new();
    private readonly AssistantFeedbackStore store;
    private string answerId = "";

    public AssistantFeedbackStoreTests()
    {
        usageTable = new TableClient(Storage, "usage" + suffix);
        feedbackTable = new TableClient(Storage, "feedback" + suffix);
        container = new BlobContainerClient(Storage, "feedback" + suffix);
        store = new AssistantFeedbackStore(
            new AssistantUsageTable(usageTable),
            new AssistantFeedbackTable(feedbackTable),
            new AssistantFeedbackContainer(container),
            encryption,
            TimeProvider.System,
            NullLogger<AssistantFeedbackStore>.Instance);
    }

    public async Task InitializeAsync()
    {
        await usageTable.CreateIfNotExistsAsync();
        await feedbackTable.CreateIfNotExistsAsync();
        await container.CreateIfNotExistsAsync();
        answerId = (await new AssistantUsageLog(new AssistantUsageTable(usageTable), NullLogger<AssistantUsageLog>.Instance)
            .SaveAsync("user-1", AnsweredAt, new AssistantUsage("gpt-5.4-mini", 2, 3_000, 0, 100), "v1", 0.002m, "USD", None))!;
    }

    public async Task DisposeAsync()
    {
        await usageTable.DeleteAsync();
        await feedbackTable.DeleteAsync();
        await container.DeleteIfExistsAsync();
    }

    private static SharedChat Chat => new(
        [new AssistantTurn("How much on fruit in November?", "12.50 EUR.")],
        "What about October?",
        "You spent 30 EUR.");

    [Fact]
    public async Task A_like_saves_one_row_with_the_answers_model_and_prompt_version()
    {
        Assert.Equal(FeedbackResult.Saved, await store.SaveAsync("user-1", answerId, AssistantRating.Up, null, None));

        var row = (await feedbackTable.GetEntityAsync<AssistantFeedbackEntity>("user-1", answerId)).Value;
        Assert.Equal("up", row.Rating);
        Assert.Equal("gpt-5.4-mini", row.Model);
        Assert.Equal("v1", row.PromptVersion);
        Assert.Equal(AnsweredAt, row.AnsweredAt);
        Assert.False(row.Shared);
        Assert.Null(await store.ReadSharedChatAsync("user-1", answerId, None));
    }

    [Fact]
    public async Task A_shared_dislike_keeps_the_chat_encrypted()
    {
        await store.SaveAsync("user-1", answerId, AssistantRating.Down, Chat, None);

        var row = (await feedbackTable.GetEntityAsync<AssistantFeedbackEntity>("user-1", answerId)).Value;
        Assert.Equal("down", row.Rating);
        Assert.True(row.Shared);

        // Stored only as ciphertext.
        var stored = (await container.GetBlobClient($"user-1/{answerId}.json").DownloadContentAsync()).Value.Content.ToString();
        Assert.DoesNotContain("October", stored);

        var chat = await store.ReadSharedChatAsync("user-1", answerId, None);
        Assert.NotNull(chat);
        Assert.Equal("What about October?", chat.Question);
        Assert.Equal("You spent 30 EUR.", chat.Answer);
        Assert.Equal("v1", chat.PromptVersion);
        Assert.Equal("12.50 EUR.", Assert.Single(chat.History).Answer);
    }

    [Fact]
    public async Task A_later_like_replaces_the_dislike_and_deletes_the_shared_chat()
    {
        await store.SaveAsync("user-1", answerId, AssistantRating.Down, Chat, None);
        await store.SaveAsync("user-1", answerId, AssistantRating.Up, null, None);

        var rows = new List<AssistantFeedbackEntity>();
        await foreach (var row in feedbackTable.QueryAsync<AssistantFeedbackEntity>(e => e.PartitionKey == "user-1")) rows.Add(row);
        Assert.Equal("up", Assert.Single(rows).Rating);
        Assert.Null(await store.ReadSharedChatAsync("user-1", answerId, None));
    }

    [Fact]
    public async Task Another_users_answer_is_not_found()
    {
        Assert.Equal(FeedbackResult.AnswerNotFound, await store.SaveAsync("user-2", answerId, AssistantRating.Down, Chat, None));

        Assert.False(await container.GetBlobClient($"user-2/{answerId}.json").ExistsAsync());
    }

    /// <summary>Reversible without Key Vault: base64 with a marker, so tests can see it's not the plaintext.</summary>
    private sealed class FakeEncryption : IEnvelopeEncryption
    {
        public Task<EnvelopeCiphertext> EncryptAsync(string plaintext, CancellationToken cancellationToken) =>
            Task.FromResult(new EnvelopeCiphertext(
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext)), "wrapped", "https://vault/keys/feedback-key/1"));

        public Task<string> DecryptAsync(EnvelopeCiphertext encrypted, CancellationToken cancellationToken) =>
            Task.FromResult(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encrypted.Ciphertext)));
    }
}
