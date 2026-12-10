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
public sealed class AssistantChat(
    ChatClient? client, IAssistantToolRunner tools, TimeProvider clock, ILogger<AssistantChat> logger)
{
    /// <summary>Most model calls for one question; the last one must answer, with no more tools.</summary>
    public const int MaxRounds = 5;

    // The model's standing instructions, sent before every question.
    private const string Instructions =
        """
        You are the assistant in CyVault, a personal finance app. Today is {0}.
        Answer briefly, in the language of the question.

        To answer about the user's money:
        1. Call search_balances with a few words for what to look for (e.g. "car", "fruit", "house") and,
           when the question names a period, its dates. Search again with other words if needed.
        2. Read the matches and keep only the ones that really fit the question.
        3. Call sum_balances with the ids you kept, and answer from its totals. Never add numbers yourself.
        Amounts are positive: Purchase and Transfer are money out, Income and Receive are money in.
        If nothing fits, say so. Don't guess numbers.
        """;

    /// <summary>False where no model is configured, as in local runs against Azurite.</summary>
    public bool IsConfigured => client is not null;

    /// <summary>The model's answer to <paramref name="question"/>, using the tools for <paramref name="oid"/> only.</summary>
    public async Task<string> AskAsync(string oid, string question, CancellationToken cancellationToken)
    {
        if (client is null) throw new InvalidOperationException("No assistant model is configured.");

        var today = clock.GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        List<ChatMessage> messages =
        [
            new SystemChatMessage(string.Format(CultureInfo.InvariantCulture, Instructions, today)),
            new UserChatMessage(question),
        ];

        for (var round = 1; ; round++)
        {
            var options = new ChatCompletionOptions();
            foreach (var tool in AssistantTools.All) options.Tools.Add(tool);
            // On the last round the model has to answer with what it has.
            if (round == MaxRounds) options.ToolChoice = ChatToolChoice.CreateNoneChoice();

            var completion = (await client.CompleteChatAsync(messages, options, cancellationToken)).Value;
            if (completion.FinishReason != ChatFinishReason.ToolCalls)
            {
                logger.LogInformation("Assistant answered after {Rounds} model calls", round);
                return string.Concat(completion.Content.Select(part => part.Text)).Trim();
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
