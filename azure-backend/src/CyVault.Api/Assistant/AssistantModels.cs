using Microsoft.Extensions.Configuration;

namespace CyVault.Api.Assistant;

/// <summary>
/// One chat model the user may pick: the id the app sends, the name it shows, the deployment (on
/// Foundry) or model name (on the OpenAI API) it's called by, and what it costs.
/// </summary>
public sealed record AssistantModel(string Id, string Label, string Deployment, AssistantPricing Pricing);

/// <summary>
/// The allowlist of chat models, from the settings (Bicep's assistantModels):
/// <c>Assistant:Models:{n}:Id</c>, <c>:Label</c>, <c>:Deployment</c> and <c>:Pricing:*</c>, and
/// <c>Assistant:DefaultModel</c>. Label and deployment default to the id, and each price to
/// <c>Assistant:Pricing:*</c>. Without a list, the single <c>Assistant:Deployment</c> is the list, as
/// before models could be picked.
/// </summary>
public sealed class AssistantModels
{
    private readonly Dictionary<string, AssistantModel> byId;

    public AssistantModels(IReadOnlyList<AssistantModel> models, string? defaultId)
    {
        byId = new Dictionary<string, AssistantModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in models)
        {
            if (!byId.TryAdd(model.Id, model))
                throw new InvalidOperationException($"The assistant model \"{model.Id}\" is listed twice.");
        }
        All = models;

        if (string.IsNullOrWhiteSpace(defaultId))
        {
            Default = models.Count > 0 ? models[0] : null;
        }
        else
        {
            Default = byId.TryGetValue(defaultId.Trim(), out var model)
                ? model
                : throw new InvalidOperationException(
                    $"Assistant:DefaultModel \"{defaultId}\" isn't in Assistant:Models ({string.Join(", ", byId.Keys)}).");
        }
    }

    /// <summary>Every allowed model, in the settings' order.</summary>
    public IReadOnlyList<AssistantModel> All { get; }

    /// <summary>The model used when the request names none; null only when no model is set up.</summary>
    public AssistantModel? Default { get; }

    /// <summary>
    /// The model for <paramref name="id"/>: the default when it's null or blank, null when it isn't
    /// on the list (or no model is set up at all).
    /// </summary>
    public AssistantModel? Find(string? id) =>
        string.IsNullOrWhiteSpace(id) ? Default : byId.GetValueOrDefault(id.Trim());

    public static AssistantModels From(IConfigurationSection assistant)
    {
        var fallbackPricing = AssistantPricing.From(assistant.GetSection("Pricing"));

        var models = new List<AssistantModel>();
        foreach (var entry in assistant.GetSection("Models").GetChildren().OrderBy(e => int.TryParse(e.Key, out var i) ? i : int.MaxValue))
        {
            var id = entry["Id"]?.Trim();
            if (string.IsNullOrEmpty(id))
                throw new InvalidOperationException($"Set {entry.Path}:Id.");
            models.Add(new AssistantModel(
                id,
                NonEmpty(entry["Label"]) ?? id,
                NonEmpty(entry["Deployment"]) ?? id,
                AssistantPricing.From(entry.GetSection("Pricing"), fallbackPricing)));
        }

        // Before the list: one model, named by Assistant:Deployment.
        var single = NonEmpty(assistant["Deployment"]);
        if (models.Count == 0 && single is not null)
            models.Add(new AssistantModel(single, single, single, fallbackPricing));

        return new AssistantModels(models, NonEmpty(assistant["DefaultModel"]) ?? single);
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
