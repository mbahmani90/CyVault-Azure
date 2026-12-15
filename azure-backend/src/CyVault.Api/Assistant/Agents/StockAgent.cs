using System.Globalization;
using Microsoft.Extensions.Logging;
using OpenAI.Chat;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// The stock sub-agent: answers a question about S&amp;P 500 stocks from the nightly scores
/// (docs/azure/stock-data.md) with its own prompt (<see cref="StockAgentPrompts"/>), model and
/// tools (<see cref="StockAgentTools"/>), through the shared <see cref="AgentLoop{TCaller}"/>.
/// Stateless: one instance serves every request. The team lead calls it as its ask_stock_agent tool.
/// Diagram: docs/azure/stock-agent-loop.svg.
/// </summary>
/// <param name="client">The chat client for <paramref name="model"/>; null where no model is set up (local runs).</param>
/// <param name="model">The allowlist id the usage is recorded under (StockAgent:Model, else the assistant's default).</param>
/// <param name="forcedPrompt">A version of its prompt to use instead of the default; only the evals pass one.</param>
public sealed class StockAgent(
    ChatClient? client, string model, IStockToolRunner tools, TimeProvider clock, ILogger<StockAgent> logger,
    AssistantPrompt? forcedPrompt = null)
    : AgentLoop<AgentCaller>(logger), ISubAgent
{
    /// <summary>The name the team lead knows it by: its tool is ask_stock_agent.</summary>
    public const string AgentId = "stock";

    public string Name => AgentId;

    protected override string AgentName => "StockAgent";

    /// <summary>The model id the agent's usage is recorded under.</summary>
    public string Model => model;

    /// <summary>False where no model is set up, as in local runs against Azurite.</summary>
    public bool IsConfigured => client is not null;

    /// <summary>The prompt the agent sends: the one given (the evals' EVAL_PROMPT_VERSION), else <see cref="StockAgentPrompts.Current"/>.</summary>
    public AssistantPrompt Prompt => forcedPrompt ?? StockAgentPrompts.Current;

    /// <summary>The answer to <paramref name="question"/>, with the tokens all its model calls used.</summary>
    public Task<SubAgentResult> AskAsync(string question, CancellationToken cancellationToken) =>
        AskAsync(question, AgentCaller.None, cancellationToken);

    /// <summary>
    /// The answer to <paramref name="question"/> for <paramref name="caller"/>. The stock tools don't
    /// use the caller (market data isn't per user); it's here so the team lead calls every sub-agent alike.
    /// </summary>
    public async Task<SubAgentResult> AskAsync(string question, AgentCaller caller, CancellationToken cancellationToken)
    {
        if (client is null)
            throw new InvalidOperationException($"No client is configured for the stock agent's model \"{model}\".");

        var prompt = Prompt;
        var today = clock.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var setup = new AgentSetup(
            client, model, prompt.Version, string.Format(CultureInfo.InvariantCulture, prompt.Instructions, today), prompt.Tools);
        var result = await RunLoopAsync(setup, [new UserChatMessage(question)], caller, cancellationToken);
        return new SubAgentResult(result.Answer, result.Usage, prompt.Version);
    }

    protected override Task<string> RunToolAsync(AgentCaller caller, ChatToolCall call, CancellationToken cancellationToken) =>
        tools.RunAsync(call, cancellationToken);

    /// <summary>
    /// The model the stock agent runs on: <paramref name="configured"/> (the StockAgent:Model setting)
    /// when set, else the assistant's default. Null only when no model is set up at all.
    /// </summary>
    /// <exception cref="InvalidOperationException">The setting names a model that isn't on the assistant's list.</exception>
    public static AssistantModel? ResolveModel(AssistantModels models, string? configured) =>
        SubAgentModel.Resolve(models, configured, "StockAgent:Model");
}
