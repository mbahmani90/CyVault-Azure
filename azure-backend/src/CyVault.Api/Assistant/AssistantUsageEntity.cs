using Azure;
using Azure.Data.Tables;

namespace CyVault.Api.Assistant;

/// <summary>
/// One row of the assistant usage table: the tokens and cost of one answer, totalled over the team
/// lead and every sub-agent it asked, with the breakdown in <see cref="Agents"/>. PartitionKey is the
/// user's oid; RowKey, the answer's id, starts with the time counted backwards, so a user's newest
/// answers come first. The question and answer aren't stored: they are about the user's money.
/// </summary>
public sealed class AssistantUsageEntity : ITableEntity
{
    public string PartitionKey { get; set; } = "";
    public string RowKey { get; set; } = "";
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }

    public DateTimeOffset AnsweredAt { get; set; }

    /// <summary>The team lead's model, the one the user picked: its allowlist id, such as "gpt-5.4-mini".</summary>
    public string Model { get; set; } = "";

    /// <summary>The lead's prompt version (<see cref="AssistantPrompts"/>) that answered, such as "lead-v1".</summary>
    public string PromptVersion { get; set; } = "";

    public int ModelCalls { get; set; }
    public int InputTokens { get; set; }
    public int CachedInputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int TotalTokens { get; set; }

    /// <summary>The cost at the prices of the day, as invariant text so no decimal is lost to a double.</summary>
    public string Cost { get; set; } = "0";

    public string Currency { get; set; } = "";

    /// <summary>
    /// Per agent, as JSON: <c>[{ agent, model, promptVersion, modelCalls, inputTokens,
    /// cachedInputTokens, outputTokens, cost }]</c>, the lead first, each priced by its own model.
    /// Empty on rows from before the team lead.
    /// </summary>
    public string Agents { get; set; } = "";
}

/// <summary>The assistant usage table, so DI can tell it from the other tables.</summary>
public sealed record AssistantUsageTable(TableClient Client);
