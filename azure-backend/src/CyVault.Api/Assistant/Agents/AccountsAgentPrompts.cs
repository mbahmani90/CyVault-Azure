using OpenAI.Chat;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// The accounts agent's prompt versions, kept like <see cref="AssistantPrompts"/>: the texts live in
/// <c>Assistant/Prompts/accounts/</c> (one <c>{version}.md</c> each, plus <c>prompts.json</c> naming each
/// version's tool set and the <see cref="Default"/>). A released version is never edited; a new prompt is
/// a new .md file plus its entry in prompts.json (and its fingerprint in the test), then the new
/// "default". accounts-v1 is the single-agent assistant's v4 banking rules, for one self-contained
/// question from the team lead (no conversation history).
/// </summary>
public static class AccountsAgentPrompts
{
    /// <summary>The tool-set keys prompts.json may name, and the tools each stands for.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<ChatTool>> ToolSets =
        new Dictionary<string, IReadOnlyList<ChatTool>>(StringComparer.Ordinal)
        {
            ["accounts-tools-v1"] = AssistantTools.All,
        };

    private static readonly Lazy<PromptCatalog> Catalog =
        new(() => PromptCatalog.LoadEmbedded("accounts", ToolSets));

    /// <summary>The version the accounts agent uses.</summary>
    public static string Default => Catalog.Value.Default;

    /// <summary>Every version, by name.</summary>
    public static IReadOnlyDictionary<string, AssistantPrompt> All => Catalog.Value.All;

    /// <summary>The prompt in use: <see cref="Default"/>.</summary>
    public static AssistantPrompt Current => All[Default];
}
