using Microsoft.Extensions.Logging;
using OpenAI.Chat;

namespace CyVault.Api.Assistant.Agents;

/// <summary>
/// What one agent sends for one question: the chat client and the model id it's recorded under,
/// the prompt version, its standing instructions (already filled in, e.g. with today's date) and
/// the tool definitions the model may ask for.
/// </summary>
public sealed record AgentSetup(
    ChatClient Client, string Model, string PromptVersion, string Instructions, IReadOnlyList<ChatTool> Tools);

/// <summary>What the loop ended with: the model's answer and the tokens all its model calls used.</summary>
public sealed record AgentLoopResult(string Answer, AssistantUsage Usage);

/// <summary>
/// The tool loop every agent shares: asks the model with the tool list, runs the tool calls it asks
/// for (all calls of one round at once), sends the results back in the order of the calls, and
/// repeats until the model answers, at most <see cref="MaxRounds"/> model calls. Subclasses say
/// what to send (<see cref="AgentSetup"/>) and how a tool call runs (<see cref="RunToolAsync"/>).
/// Diagrams: docs/azure/stock-agent-loop.svg, docs/azure/team-lead-loop.svg.
/// </summary>
/// <typeparam name="TCaller">
/// Who the tools run for: the signed-in user's oid for the assistant, <see cref="AgentCaller"/> for
/// the sub-agents. It comes from the request, never from the model.
/// </typeparam>
public abstract class AgentLoop<TCaller>(ILogger logger)
{
    /// <summary>Most model calls for one question; the last one must answer, with no more tools.</summary>
    public const int MaxRounds = 5;

    /// <summary>The agent's name in the logs, e.g. "Assistant" or "StockAgent".</summary>
    protected abstract string AgentName { get; }

    /// <summary>Runs one tool call for <paramref name="caller"/> and returns its result as JSON for the model.</summary>
    protected abstract Task<string> RunToolAsync(TCaller caller, ChatToolCall call, CancellationToken cancellationToken);

    /// <summary>
    /// Runs the loop: the instructions as the system message, then <paramref name="conversation"/>
    /// (earlier turns and the question, in order).
    /// </summary>
    protected async Task<AgentLoopResult> RunLoopAsync(
        AgentSetup setup, IEnumerable<ChatMessage> conversation, TCaller caller, CancellationToken cancellationToken)
    {
        List<ChatMessage> messages = [new SystemChatMessage(setup.Instructions), .. conversation];

        var usage = AssistantUsage.None with { Model = setup.Model };
        for (var round = 1; ; round++)
        {
            var options = new ChatCompletionOptions();
            foreach (var tool in setup.Tools) options.Tools.Add(tool);
            // On the last round the model has to answer with what it has.
            if (round == MaxRounds) options.ToolChoice = ChatToolChoice.CreateNoneChoice();

            var completion = (await setup.Client.CompleteChatAsync(messages, options, cancellationToken)).Value;
            // Recorded under the chosen id, the key for its price and prompt, not the dated name the API returns.
            usage = usage.Add(setup.Model, completion.Usage);
            if (completion.FinishReason != ChatFinishReason.ToolCalls)
            {
                logger.LogInformation(
                    "{Agent} ({Model}, {ApiModel}) answered with prompt {PromptVersion} after {Rounds} model calls with {InputTokens} input and {OutputTokens} output tokens",
                    AgentName, setup.Model, completion.Model, setup.PromptVersion, round, usage.InputTokens, usage.OutputTokens);
                return new AgentLoopResult(string.Concat(completion.Content.Select(part => part.Text)).Trim(), usage);
            }

            // The model's request stays in the conversation, followed by one result per tool call,
            // in the order it asked: the calls of one round run at the same time.
            messages.Add(new AssistantChatMessage(completion));
            var calls = completion.ToolCalls;
            var results = await Task.WhenAll(calls.Select(call =>
            {
                logger.LogInformation("{Agent} calls {Tool} (round {Round})", AgentName, call.FunctionName, round);
                return RunToolAsync(caller, call, cancellationToken);
            }));
            for (var i = 0; i < calls.Count; i++) messages.Add(new ToolChatMessage(calls[i].Id, results[i]));
        }
    }
}

/// <summary>
/// Who a sub-agent answers for: the signed-in user's oid, from the token. The team lead sets it in
/// code for every sub-agent call; it's never read from the model's tool arguments. Empty only where
/// no user is involved (the stock agent's own evals): market data isn't per user, but the accounts
/// agent refuses to run without it.
/// </summary>
public sealed record AgentCaller(string? Oid = null)
{
    public static readonly AgentCaller None = new();
}

/// <summary>A sub-agent's answer, what it cost and the prompt version that asked.</summary>
public sealed record SubAgentResult(string Answer, AssistantUsage Usage, string PromptVersion);

/// <summary>
/// A sub-agent the team lead (<see cref="AssistantChat"/>) can ask: it answers one self-contained
/// question with its own prompt, model and tools. The lead reaches it through its tool
/// <c>ask_{Name}_agent</c> (<see cref="TeamLeadTools"/>). Sub-agents never call each other.
/// </summary>
public interface ISubAgent
{
    /// <summary>"accounts", "stock": the name in the usage breakdown and in the lead's tool name.</summary>
    string Name { get; }

    /// <summary>The answer to <paramref name="question"/> for <paramref name="caller"/>, with its usage and prompt version.</summary>
    Task<SubAgentResult> AskAsync(string question, AgentCaller caller, CancellationToken cancellationToken);
}

/// <summary>Picks a sub-agent's model from its setting, the same way for every sub-agent.</summary>
public static class SubAgentModel
{
    /// <summary>
    /// <paramref name="configured"/> (the sub-agent's <paramref name="setting"/>) when set, else the
    /// assistant's default. Null only when no model is set up at all.
    /// </summary>
    /// <exception cref="InvalidOperationException">The setting names a model that isn't on the assistant's list.</exception>
    public static AssistantModel? Resolve(AssistantModels models, string? configured, string setting) =>
        models.Find(configured) ?? (string.IsNullOrWhiteSpace(configured)
            ? null
            : throw new InvalidOperationException(
                $"{setting} \"{configured}\" isn't in Assistant:Models ({string.Join(", ", models.All.Select(m => m.Id))})."));
}
