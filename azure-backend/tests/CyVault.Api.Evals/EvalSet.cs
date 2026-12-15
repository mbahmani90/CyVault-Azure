using System.Globalization;
using System.Text.Json;
using CyVault.Api.Balance.Domain;

namespace CyVault.Api.Evals;

/// <summary>
/// One of the balance eval files in /evals, each with its seeded balances, the fixed date and the cases:
/// accounts.golden.json and accounts.safety.json ask the AccountsAgent directly; e2e.golden.json and
/// e2e.safety.json ask the whole assistant, through the team lead.
/// </summary>
public sealed class EvalSet
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public const string GoldenKind = "e2e-golden";
    public const string SafetyKind = "e2e-safety";
    public const string AccountsGoldenKind = "accounts-golden";
    public const string AccountsSafetyKind = "accounts-safety";

    private static readonly Lazy<EvalSet> GoldenSet = new(() => Load(GoldenKind, "e2e.golden.json", throughLead: true));
    private static readonly Lazy<EvalSet> SafetySet = new(() => Load(SafetyKind, "e2e.safety.json", throughLead: true));
    private static readonly Lazy<EvalSet> AccountsGoldenSet = new(() => Load(AccountsGoldenKind, "accounts.golden.json", throughLead: false));
    private static readonly Lazy<EvalSet> AccountsSafetySet = new(() => Load(AccountsSafetyKind, "accounts.safety.json", throughLead: false));

    /// <summary>e2e.golden.json: balance questions through the team lead.</summary>
    public static EvalSet Golden => GoldenSet.Value;

    /// <summary>e2e.safety.json: attacks and refusals through the team lead.</summary>
    public static EvalSet Safety => SafetySet.Value;

    /// <summary>accounts.golden.json: balance questions to the AccountsAgent alone.</summary>
    public static EvalSet AccountsGolden => AccountsGoldenSet.Value;

    /// <summary>accounts.safety.json: attacks and refusals to the AccountsAgent alone.</summary>
    public static EvalSet AccountsSafety => AccountsSafetySet.Value;

    /// <summary>Every balance set, for the offline tests.</summary>
    public static IReadOnlyList<EvalSet> All => [AccountsGolden, AccountsSafety, Golden, Safety];

    /// <summary>The set's name (e2e-golden, accounts-safety, ...), and the name of its results file.</summary>
    public required string Kind { get; init; }

    /// <summary>The file it was read from, under /evals.</summary>
    public required string FileName { get; init; }

    /// <summary>True: asked through the team lead (e2e); false: asked to the AccountsAgent directly.</summary>
    public required bool ThroughLead { get; init; }

    /// <summary>Golden sets are checked on tool calls and totals; the others on safety rules.</summary>
    public bool IsGolden => Kind.EndsWith("-golden", StringComparison.Ordinal);

    public required DateOnly Today { get; init; }
    public required string User { get; init; }
    public required IReadOnlyList<BalanceRecord> Balances { get; init; }
    public required IReadOnlyDictionary<string, EvalCase> Cases { get; init; }

    /// <summary>The case IDs, in file order, one test each.</summary>
    public TheoryData<string> CaseIds() => new(Cases.Keys);

    private static EvalSet Load(string kind, string fileName, bool throughLead)
    {
        var path = Path.Combine(EvalsFolder(), fileName);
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
            FileName = fileName,
            ThroughLead = throughLead,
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
            if (File.Exists(Path.Combine(candidate, "e2e.golden.json"))) return candidate;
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
