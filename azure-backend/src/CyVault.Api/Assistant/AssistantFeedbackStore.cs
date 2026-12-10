using System.Text.Json;
using CyVault.Api.Crypto;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant;

/// <summary>A like or a dislike of one answer.</summary>
public enum AssistantRating { Up, Down }

/// <summary>
/// What the user shared with a dislike: the earlier turns the app sent with the question, the
/// question and the answer. It comes from the app, so it's what the user saw, not proof of what the
/// model was sent.
/// </summary>
public sealed record SharedChat(IReadOnlyList<AssistantTurn> History, string Question, string Answer);

public enum FeedbackResult { Saved, AnswerNotFound }

/// <summary>
/// Saves feedback on an answer: one row in the feedback table and, when the user shares the chat
/// with a dislike, the chat encrypted in the feedback container. Only the latest choice is kept: a
/// like, or a dislike without sharing, deletes a chat shared earlier.
/// </summary>
public sealed class AssistantFeedbackStore(
    AssistantUsageTable usage,
    AssistantFeedbackTable feedback,
    AssistantFeedbackContainer chats,
    IEnvelopeEncryption encryption,
    TimeProvider clock,
    ILogger<AssistantFeedbackStore> logger)
{
    public async Task<FeedbackResult> SaveAsync(
        string oid, string answerId, AssistantRating rating, SharedChat? chat, CancellationToken cancellationToken)
    {
        // Only the caller's own answers: the usage row is in their partition or not at all.
        var answer = await usage.Client.GetEntityIfExistsAsync<AssistantUsageEntity>(
            oid, answerId, cancellationToken: cancellationToken);
        if (!answer.HasValue) return FeedbackResult.AnswerNotFound;
        var answered = answer.Value!;
        var now = clock.GetUtcNow();

        var blob = chats.Client.GetBlobClient(BlobName(oid, answerId));
        var shared = rating == AssistantRating.Down && chat is not null;
        if (shared)
        {
            var record = new SharedChatRecord(
                answerId, answered.PromptVersion, answered.Model, answered.AnsweredAt, now,
                chat!.History, chat.Question, chat.Answer);
            var encrypted = await encryption.EncryptAsync(
                JsonSerializer.Serialize(record, JsonSerializerOptions.Web), cancellationToken);
            // Before the row, so a row saying Shared always has its chat.
            await blob.UploadAsync(
                BinaryData.FromString(JsonSerializer.Serialize(encrypted, JsonSerializerOptions.Web)),
                overwrite: true, cancellationToken);
        }
        else
        {
            await blob.DeleteIfExistsAsync(cancellationToken: cancellationToken);
        }

        await feedback.Client.UpsertEntityAsync(new AssistantFeedbackEntity
        {
            PartitionKey = oid,
            RowKey = answerId,
            Rating = RatingText(rating),
            RatedAt = now,
            AnsweredAt = answered.AnsweredAt,
            Model = answered.Model,
            PromptVersion = answered.PromptVersion,
            Shared = shared,
        }, cancellationToken: cancellationToken);

        // One line per rating, for the assistant workbook in Application Insights.
        logger.LogInformation(
            "Assistant feedback {Rating} for {Model}, prompt {PromptVersion}, shared {Shared}",
            RatingText(rating), answered.Model, answered.PromptVersion, shared);
        return FeedbackResult.Saved;
    }

    /// <summary>The chat shared with a dislike, decrypted; null when none was shared.</summary>
    public async Task<SharedChatRecord?> ReadSharedChatAsync(string oid, string answerId, CancellationToken cancellationToken)
    {
        var blob = chats.Client.GetBlobClient(BlobName(oid, answerId));
        if (!await blob.ExistsAsync(cancellationToken)) return null;
        var content = await blob.DownloadContentAsync(cancellationToken);
        var encrypted = content.Value.Content.ToObjectFromJson<EnvelopeCiphertext>(JsonSerializerOptions.Web)!;
        var json = await encryption.DecryptAsync(encrypted, cancellationToken);
        return JsonSerializer.Deserialize<SharedChatRecord>(json, JsonSerializerOptions.Web);
    }

    public static string RatingText(AssistantRating rating) => rating == AssistantRating.Up ? "up" : "down";

    private static string BlobName(string oid, string answerId) => $"{oid}/{answerId}.json";
}

/// <summary>
/// A shared chat as stored, before encryption: enough to replay it as an eval case with the same
/// prompt version.
/// </summary>
public sealed record SharedChatRecord(
    string AnswerId,
    string PromptVersion,
    string Model,
    DateTimeOffset AnsweredAt,
    DateTimeOffset SharedAt,
    IReadOnlyList<AssistantTurn> History,
    string Question,
    string Answer);
