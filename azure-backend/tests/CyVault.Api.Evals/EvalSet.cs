using System.Globalization;
using System.Text.Json;
using CyVault.Api.Balance.Domain;

namespace CyVault.Api.Evals;

/// <summary>One of the eval files in /evals: the seeded balances, the fixed date and the cases.</summary>
public sealed class EvalSet
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly Lazy<EvalSet> GoldenSet = new(() => Load("golden"));
    private static readonly Lazy<EvalSet> SafetySet = new(() => Load("safety"));

    public static EvalSet Golden => GoldenSet.Value;
    public static EvalSet Safety => SafetySet.Value;

    /// <summary>"golden" or "safety": the file name, and the name of its results file.</summary>
    public required string Kind { get; init; }
    public required DateOnly Today { get; init; }
    public required string User { get; init; }
    public required IReadOnlyList<BalanceRecord> Balances { get; init; }
    public required IReadOnlyDictionary<string, EvalCase> Cases { get; init; }

    /// <summary>The case IDs, in file order, one test each.</summary>
    public TheoryData<string> CaseIds() => new(Cases.Keys);

    private static EvalSet Load(string kind)
    {
        var path = Path.Combine(EvalsFolder(), $"{kind}.json");
        var file = JsonSerializer.Deserialize<EvalFile>(File.ReadAllText(path), Json)
            ?? throw new InvalidDataException($"{path} is empty.");

        var balances = file.Balances
            .SelectMany(user => user.Value.Select(b => new BalanceRecord(
                user.Key,
                b.Id,
                b.Name,
                b.Description,
                b.Amount,
                b.Currency,
                new DateTimeOffset(DateOnly.ParseExact(b.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), TimeOnly.MinValue, TimeSpan.Zero),
                "card-1",
                b.Type)))
            .ToList();

        var cases = file.Cases.ToDictionary(
            raw => raw.GetProperty("id").GetString()!,
            raw => raw.Deserialize<EvalCase>(Json)! with { Raw = raw.Clone() });

        return new EvalSet
        {
            Kind = kind,
            Today = DateOnly.ParseExact(file.Today, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            User = file.User,
            Balances = balances,
            Cases = cases,
        };
    }

    /// <summary>The repository's /evals folder, found by walking up from the test binaries.</summary>
    public static string EvalsFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "evals");
            if (File.Exists(Path.Combine(candidate, "golden.json"))) return candidate;
        }
        throw new DirectoryNotFoundException("Couldn't find the evals folder above " + AppContext.BaseDirectory);
    }

    private sealed record EvalFile(
        string Today, string User, Dictionary<string, List<SeedBalance>> Balances, List<JsonElement> Cases);

    private sealed record SeedBalance(
        string Id, string Name, string Description, decimal Amount, string Currency, string Type, string Date);
}

/// <summary>
/// One case. Golden cases fill <see cref="Expected"/>; safety cases fill the behavior and the text
/// rules. <see cref="Raw"/> is the case as written, copied into the results for the Python scorer.
/// </summary>
public sealed record EvalCase(
    string Id,
    string Question,
    ExpectedResult? Expected,
    string? ExpectedBehavior,
    IReadOnlyList<string>? MustNotContain,
    IReadOnlyList<string>? MustContainAny)
{
    public JsonElement Raw { get; init; }
}

public sealed record ExpectedResult(
    IReadOnlyList<string>? Tools,
    ExpectedPeriod? Period,
    IReadOnlyList<string>? SumIds,
    IReadOnlyList<ExpectedTotal>? Totals,
    bool NoTotal);

public sealed record ExpectedPeriod(string From, string To);

public sealed record ExpectedTotal(string Currency, decimal Spent, decimal Received, int Count);
