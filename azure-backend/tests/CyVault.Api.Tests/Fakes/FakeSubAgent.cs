using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Concurrent;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Fakes;

/// <summary>
/// A sub-agent that answers from a function (by default a fixed answer and usage) and keeps every
/// question and caller it got, so the team lead's routing is tested without the sub-agents' models.
/// </summary>
public sealed class FakeSubAgent(string name, Func<string, AgentCaller, Task<SubAgentResult>>? answer = null) : ISubAgent
{
    public string Name => name;

    /// <summary>How it answers; null means "From {name}." with a small fixed usage on "sub-model".</summary>
    public Func<string, AgentCaller, Task<SubAgentResult>>? Answer { get; set; } = answer;

    public ConcurrentQueue<(string Question, AgentCaller Caller)> Calls { get; } = new();

    public Task<SubAgentResult> AskAsync(string question, AgentCaller caller, CancellationToken cancellationToken)
    {
        Calls.Enqueue((question, caller));
        return Answer?.Invoke(question, caller)
            ?? Task.FromResult(new SubAgentResult($"From {name}.", new AssistantUsage("sub-model", 1, 100, 0, 10), $"{name}-v1"));
    }

    public static FakeSubAgent Accounts(Func<string, AgentCaller, Task<SubAgentResult>>? answer = null) =>
        new(AccountsAgent.AgentId, answer);

    public static FakeSubAgent Stock(Func<string, AgentCaller, Task<SubAgentResult>>? answer = null) =>
        new(StockAgent.AgentId, answer);
}

/// <summary>A chat model whose every call fails with <paramref name="error"/>.</summary>
public sealed class FailingChatClient(Exception error) : ChatClient
{
    public int Calls { get; private set; }

    public override Task<ClientResult<ChatCompletion>> CompleteChatAsync(
        IEnumerable<ChatMessage> messages, ChatCompletionOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromException<ClientResult<ChatCompletion>>(error);
    }

    /// <summary>What the SDK throws when the model answers with <paramref name="status"/> after its own retries.</summary>
    public static ClientResultException HttpError(int status) =>
        new($"The model answered {status}.", new StatusResponse(status));

    private sealed class StatusResponse(int status) : PipelineResponse
    {
        public override int Status => status;
        public override string ReasonPhrase => "Error";
        public override Stream? ContentStream { get; set; }
        public override BinaryData Content => BinaryData.Empty;
        protected override PipelineResponseHeaders HeadersCore => throw new NotSupportedException();
        public override BinaryData BufferContent(CancellationToken cancellationToken = default) => Content;
        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) => new(Content);
        public override void Dispose() { }
    }
}
