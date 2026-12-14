using System.ClientModel;
using System.ClientModel.Primitives;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Fakes;

/// <summary>
/// A chat model that answers every call at once with <paramref name="answer"/> and fixed token counts,
/// and keeps what it was sent, so a test can check the prompt and options without a real model.
/// Rounds queued in <see cref="ToolRounds"/> come first: each call takes one and asks for those
/// tool calls instead of answering, unless the call turns tools off.
/// </summary>
public sealed class FakeChatClient(string answer, int inputTokens = 1_000, int outputTokens = 100) : ChatClient
{
    public List<(IReadOnlyList<ChatMessage> Messages, ChatCompletionOptions? Options)> Calls { get; } = [];

    /// <summary>Tool calls to ask for, one round per model call: (name, JSON arguments) each.</summary>
    public Queue<IReadOnlyList<(string Name, string Arguments)>> ToolRounds { get; } = new();

    public override Task<ClientResult<ChatCompletion>> CompleteChatAsync(
        IEnumerable<ChatMessage> messages, ChatCompletionOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls.Add((messages.ToList(), options));
        // The loop only ever sets a tool choice to turn tools off.
        var toolsAllowed = options?.ToolChoice is null;
        var completion = ToolRounds.Count > 0 && toolsAllowed
            ? OpenAIChatModelFactory.ChatCompletion(
                id: "c" + Calls.Count,
                finishReason: ChatFinishReason.ToolCalls,
                role: ChatMessageRole.Assistant,
                toolCalls: ToolRounds.Dequeue()
                    .Select((call, i) => ChatToolCall.CreateFunctionToolCall(
                        $"call-{Calls.Count}-{i}", call.Name, BinaryData.FromString(call.Arguments)))
                    .ToList(),
                model: "dated-api-model-name",
                usage: OpenAIChatModelFactory.ChatTokenUsage(
                    outputTokenCount: outputTokens, inputTokenCount: inputTokens, totalTokenCount: inputTokens + outputTokens))
            : OpenAIChatModelFactory.ChatCompletion(
                id: "c1",
                finishReason: ChatFinishReason.Stop,
                content: new ChatMessageContent(answer),
                model: "dated-api-model-name",
                usage: OpenAIChatModelFactory.ChatTokenUsage(
                    outputTokenCount: outputTokens, inputTokenCount: inputTokens, totalTokenCount: inputTokens + outputTokens));
        return Task.FromResult(ClientResult.FromValue(completion, new OkResponse()));
    }

    private sealed class OkResponse : PipelineResponse
    {
        public override int Status => 200;
        public override string ReasonPhrase => "OK";
        public override Stream? ContentStream { get; set; }
        public override BinaryData Content => BinaryData.Empty;
        protected override PipelineResponseHeaders HeadersCore => throw new NotSupportedException();
        public override BinaryData BufferContent(CancellationToken cancellationToken = default) => Content;
        public override ValueTask<BinaryData> BufferContentAsync(CancellationToken cancellationToken = default) => new(Content);
        public override void Dispose() { }
    }
}
