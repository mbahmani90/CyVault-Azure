using System.Globalization;

namespace CyVault.Api.Assistant;

/// <summary>Usage to its table row, and to what the API returns.</summary>
public static class AssistantUsageMapper
{
    public static AssistantUsageEntity ToEntity(
        string oid, DateTimeOffset answeredAt, AssistantUsage usage, string promptVersion, decimal cost, string currency) => new()
        {
            PartitionKey = oid,
            // Newest first: the ticks left until the end of time, padded so they sort as text.
            RowKey = $"{DateTimeOffset.MaxValue.UtcTicks - answeredAt.UtcTicks:D19}_{Guid.NewGuid():N}",
            AnsweredAt = answeredAt,
            Model = usage.Model,
            PromptVersion = promptVersion,
            ModelCalls = usage.ModelCalls,
            InputTokens = usage.InputTokens,
            CachedInputTokens = usage.CachedInputTokens,
            OutputTokens = usage.OutputTokens,
            TotalTokens = usage.TotalTokens,
            Cost = cost.ToString(CultureInfo.InvariantCulture),
            Currency = currency,
        };

    public static AssistantUsageResponse ToResponse(AssistantUsage usage, decimal cost, string currency) => new(
        usage.InputTokens, usage.CachedInputTokens, usage.OutputTokens, usage.TotalTokens, cost, currency);
}
