using System.ClientModel;
using Azure.AI.OpenAI;
using Azure.Identity;
using OpenAI;
using OpenAI.Chat;

namespace CyVault.PromptDrafter;

/// <summary>The one model call the drafter makes; the tests use a fake.</summary>
public interface IDraftChat
{
    /// <summary>A short description for the log: provider and model, never a key.</summary>
    string Describe { get; }

    /// <summary>The model's reply text to <paramref name="system"/> and <paramref name="user"/>.</summary>
    Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken);
}

/// <summary>
/// The drafter's model, from environment variables, the way tests/CyVault.Api.Evals/EvalModels.cs sets up
/// the eval model:
/// <list type="bullet">
/// <item>DRAFTER_FOUNDRY_ENDPOINT: the Foundry (Azure OpenAI) resource, signed in with DefaultAzureCredential
/// (az login, or OIDC in CI); deployment DRAFTER_CHAT_DEPLOYMENT.</item>
/// <item>Otherwise DRAFTER_OPENAI_API_KEY: OpenAI directly; model DRAFTER_CHAT_MODEL.</item>
/// </list>
/// The model defaults to the app's default chat model.
/// </summary>
public sealed class OpenAIDraftChat(string describe, ChatClient chat) : IDraftChat
{
    private const string DefaultChat = "gpt-5.4-mini";

    public string Describe => describe;

    /// <exception cref="DrafterException">Neither DRAFTER_FOUNDRY_ENDPOINT nor DRAFTER_OPENAI_API_KEY is set.</exception>
    public static OpenAIDraftChat FromEnvironment()
    {
        if (Env("DRAFTER_FOUNDRY_ENDPOINT") is { } endpoint)
        {
            var foundry = new AzureOpenAIClient(
                new Uri(endpoint),
                new DefaultAzureCredential(),
                new AzureOpenAIClientOptions { NetworkTimeout = TimeSpan.FromSeconds(120) });
            var deployment = Env("DRAFTER_CHAT_DEPLOYMENT") ?? DefaultChat;
            return new OpenAIDraftChat($"foundry/{deployment}", foundry.GetChatClient(deployment));
        }

        if (Env("DRAFTER_OPENAI_API_KEY") is { } key)
        {
            var model = Env("DRAFTER_CHAT_MODEL") ?? DefaultChat;
            return new OpenAIDraftChat($"openai/{model}", new OpenAIClient(new ApiKeyCredential(key)).GetChatClient(model));
        }

        throw new DrafterException(
            "No drafter model: set DRAFTER_FOUNDRY_ENDPOINT (+ DRAFTER_CHAT_DEPLOYMENT) or DRAFTER_OPENAI_API_KEY (+ DRAFTER_CHAT_MODEL).",
            DrafterExit.Usage);
    }

    public async Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken)
    {
        ChatCompletion completion = await chat.CompleteChatAsync(
            [new SystemChatMessage(system), new UserChatMessage(user)], cancellationToken: cancellationToken);
        return string.Concat(completion.Content.Select(part => part.Text));
    }

    private static string? Env(string name) =>
        Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}
