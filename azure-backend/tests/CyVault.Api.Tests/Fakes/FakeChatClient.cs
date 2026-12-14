using System.ClientModel;
using System.ClientModel.Primitives;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Fakes;

/// <summary>
/// A chat model that answers every call at once with <paramref name="answer"/> and fixed token counts,
/// and keeps what it was sent, so a test can check the prompt and options without a real model.
/// </summary>
public sealed class FakeChatClient(string answer, int inputTokens = 1_000, int outputTokens = 100) : ChatClient
{
    public List<(IReadOnlyList<ChatMessage> Messages, ChatCompletionOptions? Options)> Calls { get; } = [];

    public override Task<ClientResult<ChatCompletion>> CompleteChatAsync(
        IEnumerable<ChatMessage> messages, ChatCompletionOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls.Add((messages.ToList(), options));
        var completion = OpenAIChatModelFactory.ChatCompletion(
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
