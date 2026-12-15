using OpenAI.Chat;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// The stock agent's prompt versions, kept like <see cref="AssistantPrompts"/>: the texts live in
/// <c>Assistant/Prompts/stock/</c> (one <c>{version}.md</c> each, plus <c>prompts.json</c> naming each
/// version's tool set and the <see cref="Default"/>). A released version is never edited; a new prompt is
/// a new .md file plus its entry in prompts.json (and its fingerprint in the test), then the new
/// "default". A version that needs new tools also needs a new list in <see cref="StockAgentTools"/> and
/// its key in <see cref="ToolSets"/>. stock-v2 added illustrate_allocation; stock-v3 shows allocations in
/// whole shares.
/// </summary>
public static class StockAgentPrompts
{
    /// <summary>The line every ranking ends with; the evals look for it.</summary>
    public const string NotAdviceLine = "Ranked by criteria, not investment advice.";

    /// <summary>The line every allocation illustration ends with (stock-v2 on); the evals look for it.</summary>
    public const string IllustrationLine =
        "This is an illustration based on CyVault's ranking criteria, not a personal recommendation. " +
        "You decide and you're responsible for any purchase.";

    /// <summary>The tool-set keys prompts.json may name, and the tools each stands for.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<ChatTool>> ToolSets =
        new Dictionary<string, IReadOnlyList<ChatTool>>(StringComparer.Ordinal)
        {
            ["stock-tools-v1"] = StockAgentTools.V1,
            ["stock-tools-v2"] = StockAgentTools.All,
            ["stock-tools-v3"] = StockAgentTools.V3,
        };

    private static readonly Lazy<PromptCatalog> Catalog =
        new(() => PromptCatalog.LoadEmbedded("stock", ToolSets));

    /// <summary>The version the stock agent uses.</summary>
    public static string Default => Catalog.Value.Default;

    /// <summary>Every version, by name.</summary>
    public static IReadOnlyDictionary<string, AssistantPrompt> All => Catalog.Value.All;

    /// <summary>The prompt in use: <see cref="Default"/>.</summary>
    public static AssistantPrompt Current => All[Default];
}
