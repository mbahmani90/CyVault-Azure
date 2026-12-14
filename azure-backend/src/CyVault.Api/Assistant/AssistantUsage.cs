using Microsoft.Extensions.Configuration;
using OpenAI.Chat;

namespace CyVault.Api.Assistant;

/// <summary>
/// The tokens one answer used, summed over all its model calls. Cached input tokens are part of
/// <see cref="InputTokens"/>, and reasoning tokens part of <see cref="OutputTokens"/>, as the API counts them.
/// </summary>
public sealed record AssistantUsage(
    string Model, int ModelCalls, int InputTokens, int CachedInputTokens, int OutputTokens)
{
    public static readonly AssistantUsage None = new("", 0, 0, 0, 0);

    public int TotalTokens => InputTokens + OutputTokens;

    /// <summary>This usage plus one more model call that used <paramref name="usage"/>.</summary>
    public AssistantUsage Add(string model, ChatTokenUsage? usage) => Add(
        model,
        usage?.InputTokenCount ?? 0,
        usage?.InputTokenDetails?.CachedTokenCount ?? 0,
        usage?.OutputTokenCount ?? 0);

    public AssistantUsage Add(string model, int inputTokens, int cachedInputTokens, int outputTokens) => new(
        string.IsNullOrEmpty(model) ? Model : model,
        ModelCalls + 1,
        InputTokens + inputTokens,
        CachedInputTokens + cachedInputTokens,
        OutputTokens + outputTokens);

    /// <summary>This usage and <paramref name="other"/> together, still recorded under this usage's model.</summary>
    public AssistantUsage Plus(AssistantUsage other) => new(
        string.IsNullOrEmpty(Model) ? other.Model : Model,
        ModelCalls + other.ModelCalls,
        InputTokens + other.InputTokens,
        CachedInputTokens + other.CachedInputTokens,
        OutputTokens + other.OutputTokens);
}

/// <summary>What one chat model charges per million tokens, from Assistant:Models:{n}:Pricing (else Assistant:Pricing) in the settings.</summary>
public sealed record AssistantPricing(
    string Currency, decimal InputPerMillion, decimal CachedInputPerMillion, decimal OutputPerMillion)
{
    /// <summary>No prices set: every answer costs 0, but its tokens are still recorded.</summary>
    public static readonly AssistantPricing Unset = new("USD", 0, 0, 0);

    /// <summary>What <paramref name="usage"/> cost: cached input at its own (lower) price, the rest at the full ones.</summary>
    public decimal CostOf(AssistantUsage usage)
    {
        var uncachedInput = Math.Max(0, usage.InputTokens - usage.CachedInputTokens);
        return (uncachedInput * InputPerMillion
                + usage.CachedInputTokens * CachedInputPerMillion
                + usage.OutputTokens * OutputPerMillion) / 1_000_000m;
    }

    /// <summary>
    /// The prices in <paramref name="config"/> (Currency, InputPerMillion, CachedInputPerMillion,
    /// OutputPerMillion); each one missing there is taken from <paramref name="fallback"/>, else 0.
    /// </summary>
    public static AssistantPricing From(IConfigurationSection config, AssistantPricing? fallback = null)
    {
        fallback ??= Unset;

        static decimal Price(IConfigurationSection section, string key, decimal otherwise) =>
            decimal.TryParse(section[key], System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : otherwise;

        return new AssistantPricing(
            string.IsNullOrEmpty(config["Currency"]) ? fallback.Currency : config["Currency"]!,
            Price(config, "InputPerMillion", fallback.InputPerMillion),
            Price(config, "CachedInputPerMillion", fallback.CachedInputPerMillion),
            Price(config, "OutputPerMillion", fallback.OutputPerMillion));
    }
}

/// <summary>
/// What one agent used for one answer: the team lead ("lead") or a sub-agent ("accounts", "stock"),
/// on its own model (<see cref="AssistantUsage.Model"/>) with its own prompt version.
/// </summary>
public sealed record AgentUsage(string Agent, string PromptVersion, AssistantUsage Usage);

/// <summary>
/// The assistant's answer, what it took to get it and the lead's prompt version. <see cref="Usage"/>
/// is the total over the lead and every sub-agent call, recorded under the lead's model;
/// <see cref="Agents"/> is the same per agent (the lead first), each on its own model, for pricing.
/// </summary>
public sealed record AssistantReply(
    string Answer, AssistantUsage Usage, string PromptVersion, IReadOnlyList<AgentUsage> Agents);
