namespace CyVault.Api.Assistant.Agents;

/// <summary>A Python agent's response to the result every sub-agent gives.</summary>
public static class PythonAgentMapper
{
    /// <param name="modelId">The model to record the usage under: the key for its price.</param>
    public static SubAgentResult ToResult(AgentAskResponseDto response, string modelId) => new(
        response.Answer,
        new AssistantUsage(
            modelId, response.Usage.ModelCalls, response.Usage.InputTokens, response.Usage.CachedInputTokens, response.Usage.OutputTokens),
        response.PromptVersion);
}
