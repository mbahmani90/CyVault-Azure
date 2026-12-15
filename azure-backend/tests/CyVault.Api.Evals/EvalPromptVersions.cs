using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;

namespace CyVault.Api.Evals;

/// <summary>
/// EVAL_PROMPT_VERSION applied to the agent whose catalog has that version: a lead-* version forces the
/// team lead's prompt, an accounts-* or stock-* version that sub-agent's; every other agent keeps the
/// prompt the app would give it. So an accounts-only, stock-only, routing or e2e run can test a candidate
/// version of any agent (the prompt drafter's step 5, docs/azure/assistant-feedback-to-evals.svg).
/// </summary>
/// <param name="Lead">The lead version to force (passed to AssistantChat), or null for the app's choice.</param>
/// <param name="Accounts">The accounts agent's prompt to use, or null for its default.</param>
/// <param name="Stock">The stock agent's prompt to use, or null for its default.</param>
public sealed record EvalPromptVersions(string? Lead, AssistantPrompt? Accounts, AssistantPrompt? Stock)
{
    public static readonly EvalPromptVersions None = new(null, null, null);

    /// <summary>Which agent <paramref name="version"/> belongs to; empty or absent means none.</summary>
    /// <exception cref="ArgumentException">No agent's catalog has the version.</exception>
    public static EvalPromptVersions Resolve(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return None;
        var name = version.Trim();

        if (AssistantPrompts.All.ContainsKey(name)) return None with { Lead = name };
        if (AccountsAgentPrompts.All.TryGetValue(name, out var accounts)) return None with { Accounts = accounts };
        if (StockAgentPrompts.All.TryGetValue(name, out var stock)) return None with { Stock = stock };

        throw new ArgumentException(
            $"Unknown prompt version \"{name}\" (EVAL_PROMPT_VERSION); known: "
            + string.Join(", ", AssistantPrompts.All.Keys.Concat(AccountsAgentPrompts.All.Keys).Concat(StockAgentPrompts.All.Keys))
            + ".",
            nameof(version));
    }
}
