using System.Text.Json;
using CyVault.Api.Assistant;
using CyVault.Api.Balance.Data;
using CyVault.Api.Tests.Fakes;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Assistant;

public sealed class AssistantToolsTests
{
    private const string Oid = "user-1";

    private readonly RecordingSearch search = new();

    private AssistantTools Tools() => new(search, new FakeBalanceRepository());

    private Task<string> SearchAsync(string arguments) =>
        Tools().RunAsync(Oid, ChatToolCall.CreateFunctionToolCall("call-1", "search_balances", BinaryData.FromString(arguments)), default);

    [Fact]
    public async Task Search_without_text_lists_by_period_and_types()
    {
        await SearchAsync("""{ "from": "2026-10-01", "to": "2026-10-31", "types": ["Purchase", "Transfer"] }""");

        var call = Assert.Single(search.Calls);
        Assert.Null(call.Text);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero), call.From);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(-1), call.To);
        Assert.Equal(["Purchase", "Transfer"], call.Types);
    }

    [Fact]
    public async Task Search_with_text_passes_it_on()
    {
        await SearchAsync("""{ "text": " fruit " }""");

        var call = Assert.Single(search.Calls);
        Assert.Equal("fruit", call.Text);
        Assert.Null(call.Types);
    }

    [Fact]
    public async Task Unknown_type_is_an_error_for_the_model()
    {
        var result = await SearchAsync("""{ "types": ["Purchase", "Gift"] }""");

        Assert.Contains("Gift", JsonDocument.Parse(result).RootElement.GetProperty("error").GetString());
        Assert.Empty(search.Calls);
    }

    [Fact]
    public async Task From_after_to_is_an_error_for_the_model()
    {
        var result = await SearchAsync("""{ "from": "2026-10-31", "to": "2026-10-01" }""");

        Assert.True(JsonDocument.Parse(result).RootElement.TryGetProperty("error", out _));
        Assert.Empty(search.Calls);
    }

    private sealed record SearchCall(
        string? Text, DateTimeOffset? From, DateTimeOffset? To, IReadOnlyCollection<string>? Types);

    private sealed class RecordingSearch : ISemanticBalanceSearch
    {
        public List<SearchCall> Calls { get; } = [];

        public Task<IReadOnlyList<BalanceSearchDocument>> SearchAsync(
            string oid, string? text, DateTimeOffset? from, DateTimeOffset? to, IReadOnlyCollection<string>? types,
            CancellationToken cancellationToken)
        {
            Calls.Add(new SearchCall(text, from, to, types));
            return Task.FromResult<IReadOnlyList<BalanceSearchDocument>>([]);
        }
    }
}
