using OpenAI.Chat;

namespace CyVault.Api.Assistant;

/// <summary>
/// Asks the assistant's chat model on Foundry (gpt-5.4-mini) a question and returns its answer.
/// No tools yet: the model sees only the question, never the user's data.
/// </summary>
public sealed class AssistantChat(ChatClient? client)
{
    // The model's standing instructions, sent before every question.
    private const string Instructions =
        """
        You are the assistant in CyVault, a personal finance app.
        Answer briefly, in the language of the question.
        You can't see the user's balances, cards or transfers yet: if a question needs them, say so
        and don't guess numbers.
        """;

    /// <summary>False where no model is configured, as in local runs against Azurite.</summary>
    public bool IsConfigured => client is not null;

    public async Task<string> AskAsync(string question, CancellationToken cancellationToken)
    {
        if (client is null) throw new InvalidOperationException("No assistant model is configured.");

        ChatMessage[] messages = [new SystemChatMessage(Instructions), new UserChatMessage(question)];
        var completion = await client.CompleteChatAsync(messages, cancellationToken: cancellationToken);
        return string.Concat(completion.Value.Content.Select(part => part.Text)).Trim();
    }
}
