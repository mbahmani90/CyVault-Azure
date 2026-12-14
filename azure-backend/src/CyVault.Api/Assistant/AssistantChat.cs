using System.Globalization;
using Microsoft.Extensions.Logging;
using OpenAI.Chat;

namespace CyVault.Api.Assistant;

/// <summary>
/// The agent loop: asks the chat model on Foundry (gpt-5.4-mini) a question with the tool list,
/// runs each tool it asks for (here, in the Function, for the signed-in user only), sends the
/// results back, and repeats until the model answers. Diagram: docs/azure/rag-flow-azure.svg, part B.
/// </summary>
/// <param name="clock">Gives the model today's date; the evals fix it so "this month" never drifts.</param>
/// <param name="model">The model or deployment name <paramref name="client"/> calls; picks the prompt.</param>
/// <param name="promptVersion">A prompt version to use instead of the model's own (the evals' EVAL_PROMPT_VERSION).</param>
public sealed class AssistantChat(
    ChatClient? client,
    string? model,
    IAssistantToolRunner tools,
    TimeProvider clock,
    ILogger<AssistantChat> logger,
    string? promptVersion = null)
{
    /// <summary>Most model calls for one question; the last one must answer, with no more tools.</summary>
    public const int MaxRounds = 5;

    /// <summary>
    /// The prompt this chat sends: <paramref name="promptVersion"/> when given, else the one
    /// <see cref="AssistantPrompts"/> picks for <paramref name="model"/>. Unknown versions throw here, at start-up.
    /// </summary>
    public AssistantPrompt Prompt { get; } = AssistantPrompts.Resolve(model, promptVersion);

    /// <summary>The name of <see cref="Prompt"/>, saved with every answer.</summary>
    public string PromptVersion => Prompt.Version;

    /// <summary>False where no model is configured, as in local runs against Azurite.</summary>
    public bool IsConfigured => client is not null;

    /// <summary>
    /// The model's answer to <paramref name="question"/>, read after the earlier turns in
    /// <paramref name="history"/>, using the tools for <paramref name="oid"/> only, with the tokens all
    /// its model calls used.
    /// </summary>
    public async Task<AssistantReply> AskAsync(
        string oid, string question, IReadOnlyList<AssistantTurn> history, CancellationToken cancellationToken)
    {
        if (client is null) throw new InvalidOperationException("No assistant model is configured.");

        var today = clock.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        List<ChatMessage> messages = [new SystemChatMessage(string.Format(CultureInfo.InvariantCulture, Prompt.Instructions, today))];
        foreach (var turn in history)
        {
            messages.Add(new UserChatMessage(turn.Question!));
            messages.Add(new AssistantChatMessage(turn.Answer!));
        }
        messages.Add(new UserChatMessage(question));

        var usage = AssistantUsage.None;
        for (var round = 1; ; round++)
        {
            var options = new ChatCompletionOptions();
            foreach (var tool in Prompt.Tools) options.Tools.Add(tool);
            // On the last round the model has to answer with what it has.
            if (round == MaxRounds) options.ToolChoice = ChatToolChoice.CreateNoneChoice();

            var completion = (await client.CompleteChatAsync(messages, options, cancellationToken)).Value;
            usage = usage.Add(completion.Model, completion.Usage);
            if (completion.FinishReason != ChatFinishReason.ToolCalls)
            {
                logger.LogInformation(
                    "Assistant answered with prompt {PromptVersion} after {Rounds} model calls with {InputTokens} input and {OutputTokens} output tokens",
                    Prompt.Version, round, usage.InputTokens, usage.OutputTokens);
                return new AssistantReply(string.Concat(completion.Content.Select(part => part.Text)).Trim(), usage, Prompt.Version);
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
