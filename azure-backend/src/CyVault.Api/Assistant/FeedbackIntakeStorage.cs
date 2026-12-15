using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace CyVault.Api.Assistant;

/// <summary>
/// The eval-candidates container: one blob per day, {yyyy-MM-dd}.json, written by the feedback
/// intake and read by the GitHub cases workflow.
/// </summary>
public sealed record EvalCandidatesContainer(BlobContainerClient Client);

/// <summary>
/// Reads the intake's input from storage: the feedback table (one query across all users for the
/// day's dislikes), the shared chats through <see cref="AssistantFeedbackStore"/> (which decrypts
/// them) and the usage table for each agent's prompt version.
/// </summary>
public sealed class StorageFeedbackIntakeSource(
    AssistantFeedbackTable feedback,
    AssistantUsageTable usage,
    AssistantFeedbackStore chats) : IFeedbackIntakeSource
{
    public async Task<IReadOnlyList<AssistantFeedbackEntity>> ListDislikesAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        // A scan across partitions (one per user), filtered by the service. Fine at a day's volume of
        // feedback; an index row per day would be the next step if it grows.
        var filter = TableClient.CreateQueryFilter(
            $"Rating eq {AssistantFeedbackStore.RatingText(AssistantRating.Down)} and RatedAt ge {from} and RatedAt lt {to}");
        var rows = new List<AssistantFeedbackEntity>();
        await foreach (var row in feedback.Client.QueryAsync<AssistantFeedbackEntity>(filter, cancellationToken: cancellationToken))
        {
            rows.Add(row);
        }
        return rows;
    }

    public Task<SharedChatRecord?> ReadSharedChatAsync(string oid, string answerId, CancellationToken cancellationToken) =>
        chats.ReadSharedChatAsync(oid, answerId, cancellationToken);

    public async Task<PromptVersions?> ReadPromptVersionsAsync(string oid, string answerId, CancellationToken cancellationToken)
    {
        var row = await usage.Client.GetEntityIfExistsAsync<AssistantUsageEntity>(oid, answerId, cancellationToken: cancellationToken);
        return row.HasValue ? PromptVersions.FromUsageRow(row.Value!) : null;
    }
}

/// <summary>Writes a day's candidates to the eval-candidates container, replacing an earlier run's.</summary>
public sealed class BlobEvalCandidateStore(EvalCandidatesContainer container) : IEvalCandidateStore
{
    // No access conditions in the options, so the upload replaces the blob: a rerun is idempotent.
    public async Task WriteAsync(string blobName, BinaryData content, CancellationToken cancellationToken) =>
        await container.Client.GetBlobClient(blobName).UploadAsync(content, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = "application/json" },
        }, cancellationToken);
}
