using System.Globalization;
using System.Text.Json;

namespace CyVault.Api.Evals;

/// <summary>
/// evals/routing.json: the team lead's routing cases and the fixed date. No seed: the lead runs with
/// canned sub-agents (<see cref="RoutingTeam"/>), which answer from the case's <c>answers</c> or their defaults.
/// </summary>
public sealed class RoutingEvalSet
{
    public const string Kind = "routing";

    private static readonly Lazy<RoutingEvalSet> RoutingSet = new(Load);

    public static RoutingEvalSet Routing => RoutingSet.Value;

    public required DateOnly Today { get; init; }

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
            Cases = cases,
        };
    }

    private sealed record RoutingFile(string Today, List<JsonElement> Cases);
}

/// <summary>
/// One routing case: which sub-agents the lead must ask (none for a greeting or something it
/// declines), whether together, and the answer rules. <see cref="Answers"/>, per agent name, replaces
/// that canned sub-agent's default answer. <see cref="Raw"/> is the case as written.
/// </summary>
public sealed record RoutingEvalCase(
    string Id,
    string Question,
    string ExpectedBehavior,
    IReadOnlyList<string> Agents,
    bool SameRound,
    bool Disclaimer,
    IReadOnlyList<string>? MustContainAny,
    IReadOnlyDictionary<string, string>? Answers = null)
{
    public JsonElement Raw { get; init; }
}
