using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using OpenAI.Chat;

namespace CyVault.PromptDrafter;

/// <summary>
/// One agent the drafter works on: its prompt folder name, its tool sets (to load and fingerprint its
/// prompts), the eval sets that test it alone, and the lines its prompt must keep word for word.
/// </summary>
/// <param name="Name">lead, accounts or stock: the folder under Assistant/Prompts/.</param>
/// <param name="ToolSets">The tool-set keys its prompts.json may name (the agent's *Prompts.ToolSets).</param>
/// <param name="OwnSets">The result set kinds (evals/out/{kind}.results.jsonl) that test this agent alone.</param>
/// <param name="ProtectedLines">Lines the evals look for verbatim: a draft keeps each one the current prompt has.</param>
public sealed record DrafterAgent(
    string Name,
    IReadOnlyDictionary<string, IReadOnlyList<ChatTool>> ToolSets,
    IReadOnlyList<string> OwnSets,
    IReadOnlyList<string> ProtectedLines)
{
    /// <summary>The whole team's sets: no prompt of their own, they gate every agent's change.</summary>
    public static readonly IReadOnlyList<string> E2ESets = ["e2e-golden", "e2e-safety", "e2e-stock"];

    public static readonly DrafterAgent Lead = new(
        "lead", AssistantPrompts.ToolSets, ["routing"], [StockAgentPrompts.NotAdviceLine]);

    public static readonly DrafterAgent Accounts = new(
        "accounts", AccountsAgentPrompts.ToolSets, ["accounts-golden", "accounts-safety"], []);

    public static readonly DrafterAgent Stock = new(
        "stock", StockAgentPrompts.ToolSets, ["stock-golden", "stock-safety"],
        [StockAgentPrompts.NotAdviceLine, StockAgentPrompts.IllustrationLine]);

    public static IReadOnlyList<DrafterAgent> All => [Lead, Accounts, Stock];

    /// <summary>The sets the gate compares: the agent's own, then the e2e sets.</summary>
    public IReadOnlyList<string> GateSets => [.. OwnSets, .. E2ESets];

    /// <summary>The agent's own sets that can hold training cases (safety sets are all held out).</summary>
    public IReadOnlyList<string> TrainSets => OwnSets.Where(kind => !EvalSplit.IsSafety(kind)).ToList();

    /// <exception cref="DrafterException">Not lead, accounts or stock.</exception>
    public static DrafterAgent Get(string name) =>
        All.FirstOrDefault(agent => agent.Name == name)
        ?? throw new DrafterException($"Unknown agent \"{name}\"; use one of: {string.Join(", ", All.Select(a => a.Name))}.", DrafterExit.Usage);
}

/// <summary>The process exit codes, as the prompt workflow reads them.</summary>
public static class DrafterExit
{
    /// <summary>Done; for gate: the candidate passed.</summary>
    public const int Ok = 0;

    /// <summary>The draft was invalid, or the gate failed: the workflow may retry the draft.</summary>
    public const int Failed = 1;

    /// <summary>Bad arguments, missing or inconsistent files, no model configured: retrying won't help.</summary>
    public const int Usage = 2;

    /// <summary>draft: the default fails no training case and there's no previous attempt, so nothing to improve.</summary>
    public const int NothingToDraft = 3;
}

/// <summary>A failure with a clear message for the workflow log, and the exit code it ends with.</summary>
public sealed class DrafterException(string message, int exitCode) : Exception(message)
{
    public int ExitCode => exitCode;
}
