using System.Globalization;
using System.Text.Json;
using CyVault.Api.Balance.Data;
using CyVault.Api.Balance.Domain;
using OpenAI.Chat;

namespace CyVault.Api.Assistant;

/// <summary>Runs the tool calls the assistant's model asks for; the evals wrap it to record them.</summary>
public interface IAssistantToolRunner
{
    /// <summary>Runs one tool call and returns its result as JSON for the model.</summary>
    Task<string> RunAsync(string oid, ChatToolCall call, CancellationToken cancellationToken);
}

/// <summary>
/// The tools the assistant's model may call. Each runs here, in the Function, for the signed-in
/// user only: the oid comes from the token, and no tool takes a user ID, so the model can't reach
/// anyone else's data whatever it asks for. All tools only read.
/// </summary>
public sealed class AssistantTools(ISemanticBalanceSearch index, IBalanceRepository balances) : IAssistantToolRunner
{
    public const int MaxIdsToSum = 500;

    /// <summary>Most texts one search_balances call may search for.</summary>
    public const int MaxTexts = 8;

    private static readonly string[] KnownTypes =
        [BalanceTypes.Purchase, BalanceTypes.Transfer, BalanceTypes.Income, BalanceTypes.Receive];

    public static readonly ChatTool SearchBalances = ChatTool.CreateFunctionTool(
        functionName: "search_balances",
        functionDescription:
            "Finds the user's balances (purchases, income, transfers, receives). With texts, those whose name " +
            "or description is close in meaning to any of them, e.g. 'car', 'fruit', 'rent', most similar " +
            "first; words don't have to match: 'fruit' finds 'banana'. Each text is searched on its own and " +
            "the results merged, each balance once. Without texts, all of them, newest first: use that for " +
            "all spending or all income in a period. Narrow by dates and types. Returns up to 100 matches; " +
            "with texts some may not fit, so check them.",
        functionParameters: BinaryData.FromString(
            """
            {
              "type": "object",
              "properties": {
                "texts": {
                  "type": "array",
                  "items": { "type": "string" },
                  "description": "What to look for: up to 8 texts of a word or two, each searched on its own. Leave out to get every balance that fits the other filters."
                },
                "from": { "type": "string", "description": "Only balances on or after this date, YYYY-MM-DD." },
                "to": { "type": "string", "description": "Only balances on or before this date, YYYY-MM-DD. For one day, the same as from." },
                "types": {
                  "type": "array",
                  "items": { "type": "string", "enum": ["Purchase", "Transfer", "Income", "Receive"] },
                  "description": "Only these types. Spending is Purchase and Transfer; money in is Income and Receive."
                }
              },
              "additionalProperties": false
            }
            """));

    public static readonly ChatTool SumBalances = ChatTool.CreateFunctionTool(
        functionName: "sum_balances",
        functionDescription:
            "Adds up the user's balances with the given ids, exactly, per currency: money spent (purchases and " +
            "transfers), money received (income and receives) and the count. Use it for every total; never " +
            "add numbers yourself.",
        functionParameters: BinaryData.FromString(
            """
            {
              "type": "object",
              "properties": {
                "ids": { "type": "array", "items": { "type": "string" }, "description": "Balance ids from search_balances." }
              },
              "required": ["ids"],
              "additionalProperties": false
            }
            """));

    public static IReadOnlyList<ChatTool> All { get; } = [SearchBalances, SumBalances];

    /// <summary>Runs one tool call and returns its result as JSON for the model; mistakes come back as { "error" }.</summary>
    public async Task<string> RunAsync(string oid, ChatToolCall call, CancellationToken cancellationToken)
    {
        try
        {
            using var arguments = JsonDocument.Parse(call.FunctionArguments);
            object result = call.FunctionName switch
            {
                "search_balances" => await SearchAsync(oid, arguments.RootElement, cancellationToken),
                "sum_balances" => await SumAsync(oid, arguments.RootElement, cancellationToken),
                _ => new { error = $"There's no tool called {call.FunctionName}." },
            };
            return JsonSerializer.Serialize(result, JsonSerializerOptions.Web);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return JsonSerializer.Serialize(new { error = e.Message }, JsonSerializerOptions.Web);
        }
    }

    private async Task<object> SearchAsync(string oid, JsonElement arguments, CancellationToken cancellationToken)
    {
        var texts = TextsArgument(arguments);
        if (texts.Count > MaxTexts) return new { error = $"At most {MaxTexts} texts at a time." };
        var from = DateArgument(arguments, "from");
        var to = DateArgument(arguments, "to")?.AddDays(1).AddTicks(-1);
        if (from > to) return new { error = "from must be on or before to." };

        List<string>? types = null;
        if (arguments.TryGetProperty("types", out var typesValue) && typesValue.ValueKind == JsonValueKind.Array)
        {
            types = typesValue.EnumerateArray().Select(t => t.GetString()).OfType<string>().Distinct().ToList();
            var unknown = types.Where(t => !KnownTypes.Contains(t)).ToList();
            if (unknown.Count > 0)
                return new { error = $"Unknown types: {string.Join(", ", unknown)}. Use {string.Join(", ", KnownTypes)}." };
        }

        var matches = await index.SearchAsync(oid, texts, from, to, types, cancellationToken);
        return new
        {
            count = matches.Count,
            note = matches.Count == AiSearchBalanceIndex.MaxMatches
                ? "There may be more matches than these: search a shorter date range to see them all."
                : null,
            matches = matches.Select(m => new
            {
                id = m.BalanceId,
                m.Name,
                m.Description,
                m.Amount,
                m.Currency,
                m.Type,
                date = m.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            }),
        };
    }

    // Read from the table, the source of truth, in the caller's own partition: an id from another
    // user's partition is simply not found.
    private async Task<object> SumAsync(string oid, JsonElement arguments, CancellationToken cancellationToken)
    {
        var ids = arguments.GetProperty("ids").EnumerateArray()
            .Select(id => id.GetString())
            .OfType<string>()
            .Where(id => id.Length is > 0 and <= 100 && !id.Contains('~'))
            .Distinct()
            .ToList();
        if (ids.Count > MaxIdsToSum) return new { error = $"At most {MaxIdsToSum} ids at a time." };

        var rows = await Task.WhenAll(ids.Select(async id =>
            (id, row: await balances.GetAsync(oid, id, cancellationToken))));

        var totals = rows
            .Where(r => r.row is not null)
            .GroupBy(r => r.row!.Currency)
            .Select(group =>
            {
                var signed = group.Select(r => r.row!.SignedAmount).ToList();
                var spent = -signed.Where(a => a < 0).Sum();
                var received = signed.Where(a => a > 0).Sum();
                return new { currency = group.Key, spent, received, net = received - spent, count = signed.Count };
            })
            .ToList();
        var notFound = rows.Where(r => r.row is null).Select(r => r.id).ToList();
        return new { totals, notFound };
    }

    // "texts", trimmed, blanks and repeats dropped. A lone "text", as older prompts sent, counts as one.
    private static List<string> TextsArgument(JsonElement arguments)
    {
        IEnumerable<string?> raw =
            arguments.TryGetProperty("texts", out var many) && many.ValueKind == JsonValueKind.Array
                ? many.EnumerateArray().Select(t => t.ValueKind == JsonValueKind.String ? t.GetString() : null)
                : arguments.TryGetProperty("text", out var one) && one.ValueKind == JsonValueKind.String
                    ? [one.GetString()]
                    : [];
        return raw.Select(t => t?.Trim()).OfType<string>().Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static DateTimeOffset? DateArgument(JsonElement arguments, string name) =>
        arguments.TryGetProperty(name, out var value) && value.GetString() is { Length: > 0 } text
            ? new DateTimeOffset(DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture), TimeOnly.MinValue, TimeSpan.Zero)
            : null;
}
