using Azure;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant;

/// <summary>Saves one row per answer to the assistant usage table.</summary>
public sealed class AssistantUsageLog(AssistantUsageTable table, ILogger<AssistantUsageLog> logger)
{
    /// <summary>
    /// Saves the row and returns the answer's id (its RowKey), or null when the save failed. A failed
    /// save is logged, not thrown: the user already has their answer, and the tokens are also in the
    /// logs; only rating that answer won't work.
    /// </summary>
    public Task<string?> SaveAsync(
        string oid, DateTimeOffset answeredAt, AssistantUsage usage, string promptVersion, decimal cost, string currency,
        CancellationToken cancellationToken) =>
        SaveAsync(oid, answeredAt, usage, promptVersion, cost, currency, null, cancellationToken);

    /// <summary>As above, with the per-agent breakdown (the lead and each sub-agent, priced by its own model).</summary>
    public async Task<string?> SaveAsync(
        string oid, DateTimeOffset answeredAt, AssistantUsage usage, string promptVersion, decimal cost, string currency,
        IReadOnlyList<PricedAgentUsage>? agents, CancellationToken cancellationToken)
    {
        var row = AssistantUsageMapper.ToEntity(oid, answeredAt, usage, promptVersion, cost, currency, agents);
        try
        {
            await table.Client.AddEntityAsync(row, cancellationToken);
            return row.RowKey;
        }
        catch (RequestFailedException e)
        {
            logger.LogError(e, "Couldn't save the assistant usage ({Tokens} tokens) for {ObjectId}", usage.TotalTokens, oid);
            return null;
        }
    }
}
