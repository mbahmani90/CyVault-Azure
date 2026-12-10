using Azure;
using Azure.Data.Tables;
using Azure.Storage.Blobs;

namespace CyVault.Api.Assistant;

/// <summary>
/// One row of the assistant feedback table: the user's like or dislike of one answer.
/// PartitionKey is the user's oid; RowKey is the answer's id, the RowKey of its usage row, so a
/// second tap on the same answer replaces the first.
/// </summary>
public sealed class AssistantFeedbackEntity : ITableEntity
{
    public string PartitionKey { get; set; } = "";
    public string RowKey { get; set; } = "";
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    /// <summary>"up" or "down".</summary>
    public string Rating { get; set; } = "";

    public DateTimeOffset RatedAt { get; set; }

    /// <summary>When the answer was given, from its usage row.</summary>
    public DateTimeOffset AnsweredAt { get; set; }

    /// <summary>The model and prompt version that answered, copied from the usage row so the two needn't be joined.</summary>
    public string Model { get; set; } = "";

    public string PromptVersion { get; set; } = "";

    /// <summary>True when the user shared the chat: it's in the feedback container, encrypted.</summary>
    public bool Shared { get; set; }
}

/// <summary>The assistant feedback table, so DI can tell it from the other tables.</summary>
public sealed record AssistantFeedbackTable(TableClient Client);

/// <summary>
/// The container of chats users shared with a dislike, one blob per answer at {oid}/{answerId}.json.
/// A lifecycle rule deletes each after 90 days.
/// </summary>
public sealed record AssistantFeedbackContainer(BlobContainerClient Client);
