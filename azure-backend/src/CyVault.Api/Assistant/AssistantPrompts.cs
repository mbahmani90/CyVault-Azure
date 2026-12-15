using System.Security.Cryptography;
using System.Text;
using OpenAI.Chat;

namespace CyVault.Api.Assistant;

/// <summary>
/// One named version of what we write for the model: its standing instructions (with {0} for
/// today's date) and the tool definitions it gets. Saved with every answer, so feedback and costs
/// can be compared per version.
/// </summary>
public sealed record AssistantPrompt(string Version, string Instructions, IReadOnlyList<ChatTool> Tools)
{
    /// <summary>
    /// A SHA-256 of the instructions and every tool's name, description and parameters: it changes
    /// exactly when the prompt does, so a test can catch a version edited in place.
    /// </summary>
    public string Fingerprint()
    {
        var text = new StringBuilder(Instructions);
        foreach (var tool in Tools)
        {
            text.Append('\n').Append(tool.FunctionName)
                .Append('\n').Append(tool.FunctionDescription)
                .Append('\n').Append(tool.FunctionParameters);
        }
        // Line endings depend on the checkout, not on what the model sees as meaning.
        var normalized = text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }
}

/// <summary>
/// The assistant's (the team lead's) prompt versions by name, and which one each model gets. The texts
/// live in <c>Assistant/Prompts/lead/</c> (embedded in the assembly): one <c>{version}.md</c> per version
/// and <c>prompts.json</c> naming each version's tool set, the <see cref="Default"/> and the
/// <see cref="Overrides"/> (see <see cref="PromptCatalog"/>). A released version is never edited: a new
/// prompt is a new .md file plus its entry in prompts.json (and its fingerprint in the test), then either
/// the new "default" or an entry in "overrides". A version that needs new tools also needs a new list in
/// <see cref="Agents.TeamLeadTools"/> and its key in <see cref="ToolSets"/>. The lead's prompt holds
/// routing rules only; the banking and stock rules live in the sub-agents' prompts
/// (<see cref="Agents.AccountsAgentPrompts"/>, <see cref="Agents.StockAgentPrompts"/>). v1 to v4 were
/// the single-agent prompts; v4's banking rules carry on as accounts-v1.
/// </summary>
public static class AssistantPrompts
{
    /// <summary>The tool-set keys prompts.json may name, and the tools each stands for.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<ChatTool>> ToolSets =
        new Dictionary<string, IReadOnlyList<ChatTool>>(StringComparer.Ordinal)
        {
            ["lead-tools-v1"] = Agents.TeamLeadTools.All,
            ["lead-tools-v2"] = Agents.TeamLeadTools.V2,
            ["lead-tools-v3"] = Agents.TeamLeadTools.V3,
        };

    private static readonly Lazy<PromptCatalog> Catalog = new(() => PromptCatalog.LoadEmbedded("lead", ToolSets));

    /// <summary>The version every model gets unless <see cref="Overrides"/> names it.</summary>
    public static string Default => Catalog.Value.Default;

    /// <summary>
    /// Model (the allowlist id in Assistant:Models, which the app sends, or the evals' EVAL_CHAT_*)
    /// → the version it gets instead of <see cref="Default"/>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Overrides => Catalog.Value.Overrides;

    /// <summary>Every version, by name.</summary>
    public static IReadOnlyDictionary<string, AssistantPrompt> All => Catalog.Value.All;

    /// <summary>
    /// The prompt for <paramref name="model"/>: <paramref name="requestedVersion"/> when given, else the
    /// model's override, else <see cref="Default"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The requested (or configured) version isn't registered.</exception>
    public static AssistantPrompt Resolve(string? model, string? requestedVersion = null)
    {
        var version = !string.IsNullOrWhiteSpace(requestedVersion)
            ? requestedVersion.Trim()
            : !string.IsNullOrEmpty(model) && Overrides.TryGetValue(model, out var overridden)
                ? overridden
                : Default;

        return All.TryGetValue(version, out var prompt)
            ? prompt
            : throw new ArgumentException(
                $"Unknown assistant prompt version \"{version}\"; known: {string.Join(", ", All.Keys)}.",
                nameof(requestedVersion));
    }
}
