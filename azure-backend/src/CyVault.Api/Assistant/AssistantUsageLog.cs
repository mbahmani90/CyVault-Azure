using Azure;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant;

/// <summary>Saves one row per answer to the assistant usage table.</summary>
public sealed class AssistantUsageLog(AssistantUsageTable table, ILogger<AssistantUsageLog> logger)
{
    /// <summary>
    /// Saves the row. A failed save is logged, not thrown: the user already has their answer, and
    /// the tokens are also in the logs.
    /// </summary>
    public async Task SaveAsync(
        string oid, DateTimeOffset answeredAt, AssistantUsage usage, decimal cost, string currency,
        CancellationToken cancellationToken)
    {
        try
        {
            await table.Client.AddEntityAsync(
                AssistantUsageMapper.ToEntity(oid, answeredAt, usage, cost, currency), cancellationToken);
        }
        catch (RequestFailedException e)
        {
            logger.LogError(e, "Couldn't save the assistant usage ({Tokens} tokens) for {ObjectId}", usage.TotalTokens, oid);
        }
    }
}
