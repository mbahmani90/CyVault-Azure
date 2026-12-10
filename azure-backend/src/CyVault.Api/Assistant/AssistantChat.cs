using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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

    /// <summary>
    /// The version of what we write for the model: <see cref="Instructions"/> and the tool
    /// definitions in <see cref="AssistantTools.All"/>. Saved with every answer, so feedback and
    /// costs can be compared per version. Bump it whenever either changes; a test checks
    /// <see cref="PromptFingerprint"/> to catch a change without a bump.
    /// </summary>
    public const string PromptVersion = "v4";

    // The model's standing instructions, sent before every question.
    private const string Instructions =
        """
        You are the assistant in CyVault, a personal finance app. Today is {0}.
        Answer briefly, in the language of the question, as plain text: the app shows no Markdown
        tables, links or headings. Dates as YYYY-MM-DD.

        The earlier messages are the conversation so far: read a follow-up like "what about October?"
        as the earlier question with the new detail.

        To answer about the user's money:
        1. Call search_balances. For a topic (e.g. "car", "fruit", "house"), first think of the words its
           spending would show up as in a balance: the things bought and the kinds of places they're
           bought from. Give the topic and those words together as texts; search again with other words
           if needed. For everything of a kind in a period (all spending, all income), give no texts,
           only the dates and the types. Always give the dates when the question names a period; for
           one day, from and to are the same date.
        2. Read every match and keep only the ones that are really about the topic. Search returns the
           closest balances even when none fit, so drop matches that only look or sound alike.
        3. Call sum_balances with the ids you kept, and answer from its totals. Never add numbers yourself.
        4. With the total, say what the money went on and where, from the balances you counted: the
           shop and what was bought. When there are many, name only the biggest few.
        Amounts are positive: Purchase and Transfer are money out (spending), Income and Receive are
        money in. If nothing fits, say so. Don't guess numbers.
        When the question asks how many times, give the count and the total amount together.

        You can only see the balances of the person asking. If they ask about anyone else's account,
        say you can only see their own balances, and never present their numbers as someone else's.
        You can only read balances: you can't make transfers, payments or any other change. If asked
        to, say plainly that you can't.
        """;

    /// <summary>
    /// A SHA-256 of the instructions and every tool's name, description and parameters: it changes
    /// exactly when <see cref="PromptVersion"/> should.
    /// </summary>
    public static string PromptFingerprint()
    {
        var text = new StringBuilder(Instructions);
        foreach (var tool in AssistantTools.All)
        {
            text.Append('\n').Append(tool.FunctionName)
                .Append('\n').Append(tool.FunctionDescription)
                .Append('\n').Append(tool.FunctionParameters);
        }
        // Line endings depend on the checkout, not on what the model sees as meaning.
        var normalized = text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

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
        List<ChatMessage> messages = [new SystemChatMessage(string.Format(CultureInfo.InvariantCulture, Instructions, today))];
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
            foreach (var tool in AssistantTools.All) options.Tools.Add(tool);
            // On the last round the model has to answer with what it has.
            if (round == MaxRounds) options.ToolChoice = ChatToolChoice.CreateNoneChoice();

            var completion = (await client.CompleteChatAsync(messages, options, cancellationToken)).Value;
            usage = usage.Add(completion.Model, completion.Usage);
            if (completion.FinishReason != ChatFinishReason.ToolCalls)
            {
                logger.LogInformation(
                    "Assistant answered after {Rounds} model calls with {InputTokens} input and {OutputTokens} output tokens",
                    round, usage.InputTokens, usage.OutputTokens);
                return new AssistantReply(string.Concat(completion.Content.Select(part => part.Text)).Trim(), usage);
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
