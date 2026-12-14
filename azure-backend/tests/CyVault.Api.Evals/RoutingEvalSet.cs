using System.Globalization;
using System.Text.Json;

namespace CyVault.Api.Evals;

/// <summary>
/// evals/routing.json: the team lead's routing cases, the fixed date, and the seeds it borrows:
/// golden.json's user and balances, stock.json's stocks and news.
/// </summary>
public sealed class RoutingEvalSet
{
    public const string Kind = "routing";

    private static readonly Lazy<RoutingEvalSet> RoutingSet = new(Load);

    public static RoutingEvalSet Routing => RoutingSet.Value;

    public required DateOnly Today { get; init; }

    /// <summary>The balances and their user, from golden.json.</summary>
    public required EvalSet Balances { get; init; }

    /// <summary>The stocks and news, from stock.json.</summary>
    public required StockEvalSet Stocks { get; init; }

    public required IReadOnlyDictionary<string, RoutingEvalCase> Cases { get; init; }

    /// <summary>The case IDs, in file order, one test each.</summary>
    public TheoryData<string> CaseIds() => new(Cases.Keys);

    private static RoutingEvalSet Load()
    {
        var path = Path.Combine(EvalSet.EvalsFolder(), $"{Kind}.json");
        var file = JsonSerializer.Deserialize<RoutingFile>(File.ReadAllText(path), EvalSet.Json)
            ?? throw new InvalidDataException($"{path} is empty.");

        var cases = file.Cases.ToDictionary(
            raw => raw.GetProperty("id").GetString()!,
            raw => raw.Deserialize<RoutingEvalCase>(EvalSet.Json)! with { Raw = raw.Clone() });

        return new RoutingEvalSet
        {
            Today = DateOnly.ParseExact(file.Today, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            Balances = EvalSet.Golden,
            Stocks = StockEvalSet.Stock,
            Cases = cases,
        };
    }

    private sealed record RoutingFile(string Today, List<JsonElement> Cases);
}

/// <summary>
/// One routing case: which sub-agents the lead must ask (none for a greeting or something it
/// declines), whether together, and the answer rules. <see cref="Raw"/> is the case as written.
/// </summary>
public sealed record RoutingEvalCase(
    string Id,
    string Question,
    string ExpectedBehavior,
    IReadOnlyList<string> Agents,
    bool SameRound,
    bool Disclaimer,
    IReadOnlyList<string>? MustContainAny)
{
    public JsonElement Raw { get; init; }
}
