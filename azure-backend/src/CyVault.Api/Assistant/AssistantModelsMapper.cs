namespace CyVault.Api.Assistant;

/// <summary>What <c>GET /me/assistant/models</c> returns: the default model's id and every allowed model.</summary>
public sealed record AssistantModelsResponse(string? Default, IReadOnlyList<AssistantModelResponse> Models);

/// <summary>One model the user may pick: the id to send as <c>model</c>, and the name to show.</summary>
public sealed record AssistantModelResponse(string Id, string Label);

/// <summary>The allowlist to what the API returns: ids and labels only, never deployments or prices.</summary>
public static class AssistantModelsMapper
{
    public static AssistantModelsResponse ToResponse(AssistantModels models) => new(
        models.Default?.Id,
        models.All.Select(model => new AssistantModelResponse(model.Id, model.Label)).ToList());
}
