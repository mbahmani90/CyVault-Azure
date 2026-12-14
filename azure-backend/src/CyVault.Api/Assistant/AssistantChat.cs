using System.Globalization;
using Microsoft.Extensions.Logging;
using OpenAI.Chat;

namespace CyVault.Api.Assistant;

/// <summary>
/// The agent loop: asks the chosen chat model a question with the tool list, runs each tool it asks
/// for (here, in the Function, for the signed-in user only), sends the results back, and repeats
/// until the model answers. Diagram: docs/azure/rag-flow-azure.svg, part B.
/// </summary>
/// <param name="clients">One client per allowed model, by model id (<see cref="AssistantModel.Id"/>).</param>
/// <param name="clock">Gives the model today's date; the evals fix it so "this month" never drifts.</param>
/// <param name="promptVersion">A prompt version to use for every model instead of its own (the evals' EVAL_PROMPT_VERSION).</param>
public sealed class AssistantChat
{
    /// <summary>Most model calls for one question; the last one must answer, with no more tools.</summary>
    public const int MaxRounds = 5;

    private readonly IReadOnlyDictionary<string, ChatClient> clients;
    private readonly IAssistantToolRunner tools;
    private readonly TimeProvider clock;
    private readonly ILogger<AssistantChat> logger;
    private readonly string? promptVersion;

    public AssistantChat(
        IReadOnlyDictionary<string, ChatClient> clients,
        IAssistantToolRunner tools,
        TimeProvider clock,
        ILogger<AssistantChat> logger,
        string? promptVersion = null)
    {
        this.clients = new Dictionary<string, ChatClient>(clients, StringComparer.OrdinalIgnoreCase);
        this.tools = tools;
        this.clock = clock;
        this.logger = logger;
        this.promptVersion = string.IsNullOrWhiteSpace(promptVersion) ? null : promptVersion.Trim();
        // An unknown forced version throws here, at start-up, not on the first question.
        if (this.promptVersion is not null) AssistantPrompts.Resolve(null, this.promptVersion);
    }

    /// <summary>
    /// The prompt <paramref name="model"/> gets: the forced version when one was given, else the one
    /// <see cref="AssistantPrompts"/> picks for the model.
    /// </summary>
    public AssistantPrompt PromptFor(string model) => AssistantPrompts.Resolve(model, promptVersion);

    /// <summary>False where <paramref name="model"/> has no client, as in local runs against Azurite.</summary>
    public bool IsConfigured(string model) => clients.ContainsKey(model);

    /// <summary>
    /// <paramref name="model"/>'s answer to <paramref name="question"/>, read after the earlier turns in
    /// <paramref name="history"/>, using the tools for <paramref name="oid"/> only, with the tokens all
    /// its model calls used (recorded under <paramref name="model"/>) and the prompt version it got.
    /// </summary>
    public async Task<AssistantReply> AskAsync(
        string model, string oid, string question, IReadOnlyList<AssistantTurn> history, CancellationToken cancellationToken)
    {
        if (!clients.TryGetValue(model, out var client))
            throw new InvalidOperationException($"No client is configured for the assistant model \"{model}\".");
        var prompt = PromptFor(model);

        var today = clock.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        List<ChatMessage> messages = [new SystemChatMessage(string.Format(CultureInfo.InvariantCulture, prompt.Instructions, today))];
        foreach (var turn in history)
        {
            messages.Add(new UserChatMessage(turn.Question!));
            messages.Add(new AssistantChatMessage(turn.Answer!));
        }
        messages.Add(new UserChatMessage(question));

        var usage = AssistantUsage.None with { Model = model };
        for (var round = 1; ; round++)
        {
            var options = new ChatCompletionOptions();
            foreach (var tool in prompt.Tools) options.Tools.Add(tool);
            // On the last round the model has to answer with what it has.
            if (round == MaxRounds) options.ToolChoice = ChatToolChoice.CreateNoneChoice();

            var completion = (await client.CompleteChatAsync(messages, options, cancellationToken)).Value;
            // Recorded under the chosen id, the key for its price and prompt, not the dated name the API returns.
            usage = usage.Add(model, completion.Usage);
            if (completion.FinishReason != ChatFinishReason.ToolCalls)
            {
                logger.LogInformation(
                    "Assistant ({Model}, {ApiModel}) answered with prompt {PromptVersion} after {Rounds} model calls with {InputTokens} input and {OutputTokens} output tokens",
                    model, completion.Model, prompt.Version, round, usage.InputTokens, usage.OutputTokens);
                return new AssistantReply(string.Concat(completion.Content.Select(part => part.Text)).Trim(), usage, prompt.Version);
            }

            // The model's request stays in the conversation, followed by one result per tool call.
            messages.Add(new AssistantChatMessage(completion));
            foreach (var call in completion.ToolCalls)
            {
                logger.LogInformation("Assistant calls {Tool} (round {Round})", call.FunctionName, round);
                messages.Add(new ToolChatMessage(call.Id, await tools.RunAsync(oid, call, cancellationToken)));
            }
        }
    }
}
