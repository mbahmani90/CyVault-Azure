using System.ClientModel;
using Azure.AI.OpenAI;
using Azure.Identity;
using OpenAI;
using OpenAI.Chat;
using OpenAI.Embeddings;

namespace CyVault.Api.Evals;

/// <summary>
/// The models the evals run the assistant with, from environment variables:
/// <list type="bullet">
/// <item>EVAL_FOUNDRY_ENDPOINT: the Foundry resource, signed in with DefaultAzureCredential (az login,
/// or OIDC in CI); deployments EVAL_CHAT_DEPLOYMENT and EVAL_EMBEDDING_DEPLOYMENT.</item>
/// <item>Otherwise OPENAI_API_KEY: OpenAI directly; models EVAL_CHAT_MODEL and EVAL_EMBEDDING_MODEL.</item>
/// </list>
/// The defaults are the production models. The embedding model must be the one the app indexes with.
/// EVAL_PROMPT_VERSION picks one agent's prompt version: the agent whose catalog has it (lead-v1 →
/// the team lead, accounts-v2 → the accounts agent, stock-v4 → the stock agent; see
/// <see cref="EvalPromptVersions"/>). The other agents, and every agent when it's empty or absent, use
/// the prompt the app would (the lead: the chat model's override, else the default). An unknown version
/// fails every case that builds an agent.
/// </summary>
public sealed record EvalModels(
    string Provider, string ChatModel, ChatClient Chat, EmbeddingClient Embeddings, string? PromptVersion)
{
    private const string DefaultChat = "gpt-5.4-mini";
    private const string DefaultEmbedding = "text-embedding-3-small";

    private static readonly Lazy<EvalModels?> FromEnvironment = new(Create);

    public static EvalModels? Current => FromEnvironment.Value;

    /// <summary>Reads only the environment, so the test attributes can call it while tests are found.</summary>
    public static bool IsConfigured =>
        !string.IsNullOrEmpty(Env("EVAL_FOUNDRY_ENDPOINT")) || !string.IsNullOrEmpty(Env("OPENAI_API_KEY"));

    private static EvalModels? Create()
    {
        if (Env("EVAL_FOUNDRY_ENDPOINT") is { Length: > 0 } endpoint)
        {
            var foundry = new AzureOpenAIClient(
                new Uri(endpoint),
                new DefaultAzureCredential(),
                new AzureOpenAIClientOptions { NetworkTimeout = TimeSpan.FromSeconds(60) });
            var chat = Env("EVAL_CHAT_DEPLOYMENT") ?? DefaultChat;
            return new EvalModels(
                "foundry", chat, foundry.GetChatClient(chat),
                foundry.GetEmbeddingClient(Env("EVAL_EMBEDDING_DEPLOYMENT") ?? DefaultEmbedding),
                Env("EVAL_PROMPT_VERSION"));
        }

        if (Env("OPENAI_API_KEY") is { Length: > 0 } key)
        {
            var openAi = new OpenAIClient(new ApiKeyCredential(key));
            var chat = Env("EVAL_CHAT_MODEL") ?? DefaultChat;
            return new EvalModels(
                "openai", chat, openAi.GetChatClient(chat),
                openAi.GetEmbeddingClient(Env("EVAL_EMBEDDING_MODEL") ?? DefaultEmbedding),
                Env("EVAL_PROMPT_VERSION"));
        }

        return null;
    }

    private static string? Env(string name) =>
        Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
}

/// <summary>A theory that's skipped, not failed, when no model is configured.</summary>
public sealed class EvalTheoryAttribute : TheoryAttribute
{
    public EvalTheoryAttribute()
    {
        if (!EvalModels.IsConfigured) Skip = "Set OPENAI_API_KEY or EVAL_FOUNDRY_ENDPOINT to run the evals.";
    }
}
