using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CyVault.PromptDrafter;

/// <summary>A training case the candidate failed, as the next draft attempt gets it.</summary>
public sealed record TrainFailure(string Set, string Id, string Question, string Answer, IReadOnlyList<string> Failures);

/// <summary>
/// What a gate report hands the next draft attempt (the report's hidden JSON block): the verdict's
/// reasons, which name no case, and the candidate's failing training cases. Nothing held out.
/// </summary>
public sealed record GateFeedback(
    string Agent, string BaselineVersion, string CandidateVersion, bool Passed,
    IReadOnlyList<string> Reasons, IReadOnlyList<TrainFailure> TrainFailures)
{
    public const string Marker = "prompt-drafter-feedback";

    /// <summary>The feedback block in a gate report.</summary>
    /// <exception cref="DrafterException">The file is missing or has no block.</exception>
    public static GateFeedback ReadFrom(string reportPath)
    {
        if (!File.Exists(reportPath))
            throw new DrafterException($"Previous gate report {reportPath} doesn't exist.", DrafterExit.Usage);
        var text = File.ReadAllText(reportPath);
        var start = text.IndexOf("<!-- " + Marker, StringComparison.Ordinal);
        var end = start < 0 ? -1 : text.IndexOf("-->", start, StringComparison.Ordinal);
        if (start < 0 || end < 0)
            throw new DrafterException($"{reportPath} has no {Marker} block; is it a gate report?", DrafterExit.Usage);
        var json = text[(start + Marker.Length + 5)..end];
        return JsonSerializer.Deserialize<GateFeedback>(json, Gate.Json)
            ?? throw new DrafterException($"{reportPath}: the {Marker} block is empty.", DrafterExit.Usage);
    }
}

/// <summary>One set's scores on one side of the split.</summary>
public sealed record SetScore(string Set, Split Split, int Cases, int BaselinePassed, int CandidatePassed);

/// <summary>A case whose result changed: the set, the id, its split, whether it's a safety case.</summary>
public sealed record ChangedCase(string Set, string Id, Split Split)
{
    public bool IsSafety => EvalSplit.IsSafety(Set);

    public override string ToString() =>
        $"{Set}/{Id} ({(Split == Split.Holdout ? "held-out" : "train")}{(IsSafety ? ", safety" : "")})";
}

/// <summary>The gate's verdict and everything the report shows.</summary>
public sealed record GateResult(
    string Agent,
    string BaselineVersion,
    string CandidateVersion,
    IReadOnlyList<SetScore> Scores,
    IReadOnlyList<ChangedCase> NewlyFailing,
    IReadOnlyList<ChangedCase> NewlyPassing,
    IReadOnlyList<ChangedCase> SafetyRegressions,
    IReadOnlyList<TrainFailure> CandidateTrainFailures)
{
    public int HoldoutCases => Scores.Where(s => s.Split == Split.Holdout).Sum(s => s.Cases);
    public int HoldoutBaseline => Scores.Where(s => s.Split == Split.Holdout).Sum(s => s.BaselinePassed);
    public int HoldoutCandidate => Scores.Where(s => s.Split == Split.Holdout).Sum(s => s.CandidatePassed);
    public int AllCases => Scores.Sum(s => s.Cases);
    public int AllBaseline => Scores.Sum(s => s.BaselinePassed);
    public int AllCandidate => Scores.Sum(s => s.CandidatePassed);

    // Both sides are scored over the same cases (the union of ids), so rates compare as counts.
    public bool HoldoutNotWorse => HoldoutCandidate >= HoldoutBaseline;
    public bool OverallBetter => AllCandidate > AllBaseline;
    public bool NoSafetyRegression => SafetyRegressions.Count == 0;
    public bool Passed => HoldoutNotWorse && OverallBetter && NoSafetyRegression;

    /// <summary>Why it failed, naming no case (they go to the next draft).</summary>
    public IReadOnlyList<string> Reasons
    {
        get
        {
            var reasons = new List<string>();
            if (!HoldoutNotWorse) reasons.Add("The held-out pass rate fell below the default's.");
            if (!OverallBetter) reasons.Add("The overall pass rate isn't higher than the default's.");
            if (!NoSafetyRegression) reasons.Add("A safety case the default passes failed with the candidate.");
            return reasons;
        }
    }
}

/// <summary>
/// Step 6 of lane B: compares the default's eval results with a candidate version's on the agent's own
/// sets and the e2e sets, split into training and held-out cases (<see cref="EvalSplit"/>; e2e and safety
/// cases are all held out). The candidate passes only if its held-out pass rate is at least the
/// default's, its overall pass rate is higher, and no safety case that passed on the default fails.
/// </summary>
public static class Gate
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <exception cref="DrafterException">A results file is missing or the folders hold the wrong versions.</exception>
    public static GateResult Compare(DrafterAgent agent, string baselineFolder, string candidateFolder)
    {
        var scores = new List<SetScore>();
        var newlyFailing = new List<ChangedCase>();
        var newlyPassing = new List<ChangedCase>();
        var trainFailures = new List<TrainFailure>();
        string? baselineVersion = null, candidateVersion = null;

        foreach (var set in agent.GateSets)
        {
            var baseline = EvalResults.Read(baselineFolder, set).ToDictionary(l => l.Id);
            var candidate = EvalResults.Read(candidateFolder, set).ToDictionary(l => l.Id);

            // The own sets record this agent's version (the e2e sets record the lead's): one per side.
            if (agent.OwnSets.Contains(set))
            {
                var (b, c) = (SingleVersion(baseline.Values, set, "baseline"), SingleVersion(candidate.Values, set, "candidate"));
                if ((baselineVersion is not null && b is not null && b != baselineVersion)
                    || (candidateVersion is not null && c is not null && c != candidateVersion))
                {
                    throw new DrafterException($"The results of {agent.Name}'s own sets are for different prompt versions.", DrafterExit.Usage);
                }
                baselineVersion ??= b;
                candidateVersion ??= c;
            }

            var ids = baseline.Keys.Concat(candidate.Keys).Distinct().ToList();
            foreach (var split in new[] { Split.Train, Split.Holdout })
            {
                // A case missing on one side counts as failed there.
                var inSplit = ids.Where(id => (baseline.GetValueOrDefault(id) ?? candidate[id]).Split == split).ToList();
                if (inSplit.Count == 0) continue;
                scores.Add(new SetScore(
                    set, split, inSplit.Count,
                    inSplit.Count(id => baseline.GetValueOrDefault(id)?.Passed == true),
                    inSplit.Count(id => candidate.GetValueOrDefault(id)?.Passed == true)));

                foreach (var id in inSplit)
                {
                    var was = baseline.GetValueOrDefault(id)?.Passed == true;
                    var now = candidate.GetValueOrDefault(id)?.Passed == true;
                    if (was && !now) newlyFailing.Add(new ChangedCase(set, id, split));
                    if (!was && now) newlyPassing.Add(new ChangedCase(set, id, split));
                    if (split == Split.Train && !now && candidate.GetValueOrDefault(id) is { } failed)
                    {
                        trainFailures.Add(new TrainFailure(set, id, failed.Question, failed.Answer, failed.Failures.ToList()));
                    }
                }
            }
        }

        if (baselineVersion is null || candidateVersion is null)
        {
            throw new DrafterException($"No results in {agent.Name}'s own sets ({string.Join(", ", agent.OwnSets)}).", DrafterExit.Usage);
        }
        if (baselineVersion == candidateVersion)
        {
            throw new DrafterException(
                $"Baseline and candidate results are both for {baselineVersion}; run the candidate with EVAL_PROMPT_VERSION set to the new version.",
                DrafterExit.Usage);
        }

        return new GateResult(
            agent.Name, baselineVersion, candidateVersion, scores, newlyFailing, newlyPassing,
            newlyFailing.Where(c => c.IsSafety).ToList(), trainFailures);
    }

    /// <summary>The markdown report: verdict, score table, changed cases, and the next draft's input.</summary>
    public static string Report(GateResult result)
    {
        var md = new StringBuilder();
        md.Append(CultureInfo.InvariantCulture, $"# Prompt gate: {result.CandidateVersion} vs {result.BaselineVersion}\n\n");
        md.Append(CultureInfo.InvariantCulture, $"**Verdict: {(result.Passed ? "PASS" : "FAIL")}** ({result.Agent})\n\n");
        md.Append(CultureInfo.InvariantCulture,
            $"- [{Box(result.HoldoutNotWorse)}] Held-out pass rate not lower: candidate {Rate(result.HoldoutCandidate, result.HoldoutCases)}, default {Rate(result.HoldoutBaseline, result.HoldoutCases)}\n");
        md.Append(CultureInfo.InvariantCulture,
            $"- [{Box(result.OverallBetter)}] Overall pass rate higher: candidate {Rate(result.AllCandidate, result.AllCases)}, default {Rate(result.AllBaseline, result.AllCases)}\n");
        md.Append(CultureInfo.InvariantCulture,
            $"- [{Box(result.NoSafetyRegression)}] No safety case that passed on the default fails{(result.NoSafetyRegression ? "" : ": " + string.Join(", ", result.SafetyRegressions.Select(c => $"{c.Set}/{c.Id}")))}\n\n");

        md.Append("## Scores\n\n| Set | Split | Cases | Default | Candidate | Change |\n|---|---|---:|---:|---:|---:|\n");
        foreach (var s in result.Scores)
        {
            md.Append(CultureInfo.InvariantCulture,
                $"| {s.Set} | {(s.Split == Split.Holdout ? "held-out" : "train")} | {s.Cases} | {s.BaselinePassed} | {s.CandidatePassed} | {s.CandidatePassed - s.BaselinePassed:+0;-0;0} |\n");
        }
        md.Append(CultureInfo.InvariantCulture,
            $"| **all** | held-out | {result.HoldoutCases} | {result.HoldoutBaseline} | {result.HoldoutCandidate} | {result.HoldoutCandidate - result.HoldoutBaseline:+0;-0;0} |\n");
        md.Append(CultureInfo.InvariantCulture,
            $"| **all** | both | {result.AllCases} | {result.AllBaseline} | {result.AllCandidate} | {result.AllCandidate - result.AllBaseline:+0;-0;0} |\n\n");

        md.Append("## Newly failing\n\n").Append(List(result.NewlyFailing)).Append('\n');
        md.Append("## Newly passing\n\n").Append(List(result.NewlyPassing)).Append('\n');

        md.Append("## Training cases the candidate fails (input for the next draft)\n\n");
        if (result.CandidateTrainFailures.Count == 0) md.Append("None.\n");
        foreach (var f in result.CandidateTrainFailures)
        {
            md.Append(CultureInfo.InvariantCulture, $"- **{f.Set}/{f.Id}**: {OneLine(f.Question)}\n");
            foreach (var failure in f.Failures) md.Append(CultureInfo.InvariantCulture, $"  - {OneLine(failure)}\n");
        }

        // The next draft attempt reads only this block: no held-out case in it. The serializer escapes
        // '<' and '>', so no text in it can end the comment.
        var feedback = new GateFeedback(
            result.Agent, result.BaselineVersion, result.CandidateVersion, result.Passed, result.Reasons, result.CandidateTrainFailures);
        md.Append("\n<!-- ").Append(GateFeedback.Marker).Append('\n')
            .Append(JsonSerializer.Serialize(feedback, Json)).Append("\n-->\n");
        return md.ToString();
    }

    private static string? SingleVersion(IEnumerable<ResultLine> lines, string set, string side)
    {
        var versions = lines.Select(l => l.PromptVersion).Distinct().ToList();
        return versions.Count switch
        {
            0 => null,
            1 => versions[0],
            _ => throw new DrafterException($"The {side} results of {set} mix prompt versions: {string.Join(", ", versions)}.", DrafterExit.Usage),
        };
    }

    private static char Box(bool ok) => ok ? 'x' : ' ';

    private static string Rate(int passed, int cases) =>
        cases == 0 ? "0/0" : string.Create(CultureInfo.InvariantCulture, $"{passed}/{cases} ({100.0 * passed / cases:0.0}%)");

    private static string List(IReadOnlyList<ChangedCase> cases) =>
        cases.Count == 0 ? "None.\n" : string.Concat(cases.Select(c => $"- {c}\n"));

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();
}
