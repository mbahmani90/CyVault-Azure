using System.Globalization;
using System.Text.Json;

namespace CyVault.Api.Assistant;

/// <summary>Usage to its table row, and to what the API returns.</summary>
public static class AssistantUsageMapper
{
    public static AssistantUsageEntity ToEntity(
        string oid, DateTimeOffset answeredAt, AssistantUsage usage, string promptVersion, decimal cost, string currency,
        IReadOnlyList<PricedAgentUsage>? agents = null) => new()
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
            Agents = agents is { Count: > 0 } ? AgentsJson(agents) : "",
        };

    /// <summary>The per-agent breakdown as the row keeps it; costs as invariant text, like <see cref="AssistantUsageEntity.Cost"/>.</summary>
    public static string AgentsJson(IReadOnlyList<PricedAgentUsage> agents) => JsonSerializer.Serialize(
        agents.Select(a => new
        {
            agent = a.Part.Agent,
            model = a.Part.Usage.Model,
            promptVersion = a.Part.PromptVersion,
            modelCalls = a.Part.Usage.ModelCalls,
            inputTokens = a.Part.Usage.InputTokens,
            cachedInputTokens = a.Part.Usage.CachedInputTokens,
            outputTokens = a.Part.Usage.OutputTokens,
            cost = a.Cost.ToString(CultureInfo.InvariantCulture),
        }),
        JsonSerializerOptions.Web);

    public static AssistantUsageResponse ToResponse(AssistantUsage usage, decimal cost, string currency) => new(
        usage.InputTokens, usage.CachedInputTokens, usage.OutputTokens, usage.TotalTokens, cost, currency);
}

/// <summary>One agent's part of an answer and what it cost at its own model's prices.</summary>
public sealed record PricedAgentUsage(AgentUsage Part, decimal Cost);
