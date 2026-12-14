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
}

/// <summary>What the chat model charges per million tokens, from Assistant:Pricing in the settings.</summary>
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

    public static AssistantPricing From(IConfigurationSection config)
    {
        static decimal Price(IConfigurationSection section, string key) =>
            decimal.TryParse(section[key], System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0;

        return new AssistantPricing(
            string.IsNullOrEmpty(config["Currency"]) ? Unset.Currency : config["Currency"]!,
            Price(config, "InputPerMillion"),
            Price(config, "CachedInputPerMillion"),
            Price(config, "OutputPerMillion"));
    }
}

/// <summary>The model's answer, what it took to get it, and the prompt version that asked.</summary>
public sealed record AssistantReply(string Answer, AssistantUsage Usage, string PromptVersion);
