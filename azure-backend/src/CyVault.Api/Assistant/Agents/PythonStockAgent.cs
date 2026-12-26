using Microsoft.Extensions.Logging;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// The Python stand-in for <see cref="StockAgent"/>. Only the question is sent, nothing about the user.
/// </summary>
public sealed class PythonStockAgent(
    IHttpClientFactory httpClients, AssistantModels models, ILogger<PythonStockAgent> logger)
    : PythonAgent(StockAgent.AgentId, HttpClientName, "api/stock/ask", httpClients, models, logger)
{
    public const string HttpClientName = "python-stock-agent";

    /// <summary>The answer to <paramref name="question"/>. <paramref name="caller"/> stays here: market data isn't per user.</summary>
    public override Task<SubAgentResult> AskAsync(string question, AgentCaller caller, CancellationToken cancellationToken) =>
        PostAsync(new StockAskRequestDto(question), cancellationToken);
}
