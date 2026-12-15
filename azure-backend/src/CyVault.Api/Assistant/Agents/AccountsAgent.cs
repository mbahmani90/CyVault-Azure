using System.Globalization;
using Microsoft.Extensions.Logging;
using OpenAI.Chat;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// The accounts sub-agent: answers a question about the signed-in user's own balances with its own
/// prompt (<see cref="AccountsAgentPrompts"/>), model and the balance tools (<see cref="AssistantTools"/>:
/// search_balances, sum_balances), through the shared <see cref="AgentLoop{TCaller}"/>. Every tool runs
/// for <see cref="AgentCaller.Oid"/>, which the team lead sets from the token; nothing the models write
/// can change it. Stateless: one instance serves every request. The team lead calls it as its
/// ask_accounts_agent tool. Diagram: docs/azure/assistant-multi-agent.svg.
/// </summary>
/// <param name="client">The chat client for <paramref name="model"/>; null where no model is set up (local runs).</param>
/// <param name="model">The allowlist id the usage is recorded under (AccountsAgent:Model, else the assistant's default).</param>
/// <param name="forcedPrompt">A version of its prompt to use instead of the default; only the evals pass one.</param>
public sealed class AccountsAgent(
    ChatClient? client, string model, IAssistantToolRunner tools, TimeProvider clock, ILogger<AccountsAgent> logger,
    AssistantPrompt? forcedPrompt = null)
    : AgentLoop<AgentCaller>(logger), ISubAgent
{
    /// <summary>The name the team lead knows it by: its tool is ask_accounts_agent.</summary>
    public const string AgentId = "accounts";

    public string Name => AgentId;

    protected override string AgentName => "AccountsAgent";

    /// <summary>The model id the agent's usage is recorded under.</summary>
    public string Model => model;

    /// <summary>False where no model is set up, as in local runs against Azurite.</summary>
    public bool IsConfigured => client is not null;

    /// <summary>The prompt the agent sends: the one given (the evals' EVAL_PROMPT_VERSION), else <see cref="AccountsAgentPrompts.Current"/>.</summary>
    public AssistantPrompt Prompt => forcedPrompt ?? AccountsAgentPrompts.Current;

    /// <summary>
    /// The answer to <paramref name="question"/> from <paramref name="caller"/>'s balances only, with
    /// the tokens all its model calls used.
    /// </summary>
    /// <exception cref="InvalidOperationException">No model is set up, or the caller has no oid.</exception>
    public async Task<SubAgentResult> AskAsync(string question, AgentCaller caller, CancellationToken cancellationToken)
    {
        if (client is null)
            throw new InvalidOperationException($"No client is configured for the accounts agent's model \"{model}\".");
        // The user's own data needs the user: never run the balance tools for nobody.
        if (string.IsNullOrWhiteSpace(caller.Oid))
            throw new InvalidOperationException("The accounts agent needs the signed-in user's oid.");

        var prompt = Prompt;
        var today = clock.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var setup = new AgentSetup(
            client, model, prompt.Version, string.Format(CultureInfo.InvariantCulture, prompt.Instructions, today), prompt.Tools);
        var result = await RunLoopAsync(setup, [new UserChatMessage(question)], caller, cancellationToken);
        return new SubAgentResult(result.Answer, result.Usage, prompt.Version);
    }

    // The oid is the caller's, set in code; the tools take no user from the model's arguments.
    protected override Task<string> RunToolAsync(AgentCaller caller, ChatToolCall call, CancellationToken cancellationToken) =>
        tools.RunAsync(caller.Oid!, call, cancellationToken);

    /// <summary>
    /// The model the accounts agent runs on: <paramref name="configured"/> (the AccountsAgent:Model
    /// setting) when set, else the assistant's default. Null only when no model is set up at all.
    /// </summary>
    /// <exception cref="InvalidOperationException">The setting names a model that isn't on the assistant's list.</exception>
    public static AssistantModel? ResolveModel(AssistantModels models, string? configured) =>
        SubAgentModel.Resolve(models, configured, "AccountsAgent:Model");
}
