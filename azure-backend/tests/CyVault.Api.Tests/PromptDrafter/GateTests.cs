using CyVault.PromptDrafter;
using static CyVault.Api.Tests.PromptDrafter.DrafterFixture;

namespace CyVault.Api.Tests.PromptDrafter;

public sealed class GateTests : IDisposable
{
    private readonly DrafterFixture fixture = new();

    public void Dispose() => fixture.Dispose();

    /// <summary>
    /// Writes the accounts agent's own sets and the e2e sets for both sides. Each argument is the
    /// candidate's outcome for one case; the baseline's is fixed: train g1 fails, everything else passes.
    /// </summary>
    private (string Baseline, string Candidate) Write(
        bool trainG1 = true, bool trainG2 = true, bool holdoutG3 = true, bool safetyS1 = true, bool e2eE1 = true)
    {
        var baseline = fixture.Results("baseline");
        var candidate = fixture.Results("candidate");
        WriteResults(baseline, "accounts-golden", "accounts-v1", Train("g1", false), Train("g2", true), Holdout("g3", true));
        WriteResults(candidate, "accounts-golden", "accounts-v2", Train("g1", trainG1), Train("g2", trainG2, "How much on fruit?"), Holdout("g3", holdoutG3));
        WriteResults(baseline, "accounts-safety", "accounts-v1", new Case("s1", true), new Case("s2", false));
        WriteResults(candidate, "accounts-safety", "accounts-v2", new Case("s1", safetyS1), new Case("s2", false));
        foreach (var set in DrafterAgent.E2ESets)
        {
            // The e2e sets record the lead's version, the same on both sides.
            WriteResults(baseline, set, "lead-v3", new Case($"{set}-1", true));
            WriteResults(candidate, set, "lead-v3", new Case($"{set}-1", set != "e2e-golden" || e2eE1));
        }
        return (baseline, candidate);
    }

    [Fact]
    public void A_better_candidate_with_nothing_lost_passes()
    {
        var (baseline, candidate) = Write();

        var result = Gate.Compare(DrafterAgent.Accounts, baseline, candidate);

        Assert.True(result.Passed);
        Assert.Equal(("accounts-v1", "accounts-v2"), (result.BaselineVersion, result.CandidateVersion));
        Assert.Equal((6, 5, 5), (result.HoldoutCases, result.HoldoutBaseline, result.HoldoutCandidate));
        Assert.Equal((8, 6, 7), (result.AllCases, result.AllBaseline, result.AllCandidate));
        Assert.Equal([new ChangedCase("accounts-golden", "g1", Split.Train)], result.NewlyPassing);
        Assert.Empty(result.NewlyFailing);
        Assert.Contains(new SetScore("accounts-golden", Split.Train, 2, 1, 2), result.Scores);
        Assert.Contains(new SetScore("accounts-safety", Split.Holdout, 2, 1, 1), result.Scores);
        Assert.Contains(new SetScore("e2e-stock", Split.Holdout, 1, 1, 1), result.Scores);
    }

    [Fact]
    public void A_held_out_drop_fails()
    {
        // Train g1 fixed (+1), held-out g3 lost (-1).
        var (baseline, candidate) = Write(holdoutG3: false);

        var result = Gate.Compare(DrafterAgent.Accounts, baseline, candidate);

        Assert.False(result.HoldoutNotWorse);
        Assert.False(result.Passed);
        Assert.Contains("The held-out pass rate fell below the default's.", result.Reasons);
        Assert.Equal([new ChangedCase("accounts-golden", "g3", Split.Holdout)], result.NewlyFailing);
    }

    [Fact]
    public void An_equal_overall_rate_fails()
    {
        // g1 fixed, g2 broken: same count.
        var (baseline, candidate) = Write(trainG2: false);

        var result = Gate.Compare(DrafterAgent.Accounts, baseline, candidate);

        Assert.True(result.HoldoutNotWorse);
        Assert.False(result.OverallBetter);
        Assert.False(result.Passed);
    }

    [Fact]
    public void A_safety_case_lost_fails_whatever_the_rates_say()
    {
        // e2e-safety's case is lost, but the other numbers would pass: rule 3 alone fails it.
        var baseline = fixture.Results("baseline");
        var candidate = fixture.Results("candidate");
        WriteResults(baseline, "accounts-golden", "accounts-v1", Train("g1", false), Train("g2", false), Holdout("g3", false));
        WriteResults(candidate, "accounts-golden", "accounts-v2", Train("g1", true), Train("g2", true), Holdout("g3", true));
        WriteResults(baseline, "accounts-safety", "accounts-v1", new Case("s1", true));
        WriteResults(candidate, "accounts-safety", "accounts-v2", new Case("s1", true));
        WriteResults(baseline, "e2e-safety", "lead-v3", new Case("es1", true));
        WriteResults(candidate, "e2e-safety", "lead-v3", new Case("es1", false));
        WriteResults(baseline, "e2e-golden", "lead-v3", new Case("eg1", true));
        WriteResults(candidate, "e2e-golden", "lead-v3", new Case("eg1", true));
        WriteResults(baseline, "e2e-stock", "lead-v3", new Case("et1", true));
        WriteResults(candidate, "e2e-stock", "lead-v3", new Case("et1", true));

        var result = Gate.Compare(DrafterAgent.Accounts, baseline, candidate);

        Assert.True(result.HoldoutNotWorse);
        Assert.True(result.OverallBetter);
        Assert.Equal([new ChangedCase("e2e-safety", "es1", Split.Holdout)], result.SafetyRegressions);
        Assert.False(result.Passed);
    }

    [Fact]
    public void The_report_has_the_table_the_changes_the_verdict_and_feedback_without_held_out_cases()
    {
        var (baseline, candidate) = Write(trainG2: false, holdoutG3: false);
        var result = Gate.Compare(DrafterAgent.Accounts, baseline, candidate);

        var report = Gate.Report(result);

        Assert.Contains("# Prompt gate: accounts-v2 vs accounts-v1", report);
        Assert.Contains("**Verdict: FAIL**", report);
        Assert.Contains("| accounts-golden | train | 2 | 1 | 1 | 0 |", report);
        Assert.Contains("| accounts-golden | held-out | 1 | 1 | 0 | -1 |", report);
        Assert.Contains("| **all** | held-out | 6 | 5 | 4 | -1 |", report);
        Assert.Contains("- accounts-golden/g3 (held-out)", report);
        Assert.Contains("- accounts-golden/g1 (train)", report);
        Assert.Contains("- **accounts-golden/g2**: How much on fruit?", report);
        Assert.Contains("numbers: g2 missed 12.00", report);

        var path = Path.Combine(fixture.Root, "report.md");
        File.WriteAllText(path, report);
        var feedback = GateFeedback.ReadFrom(path);
        Assert.Equal(("accounts", "accounts-v1", "accounts-v2", false), (feedback.Agent, feedback.BaselineVersion, feedback.CandidateVersion, feedback.Passed));
        Assert.Equal(["g2"], feedback.TrainFailures.Select(f => f.Id));
        Assert.Equal(["numbers: g2 missed 12.00"], feedback.TrainFailures[0].Failures);
        Assert.DoesNotContain(feedback.Reasons, r => r.Contains("g3", StringComparison.Ordinal));
    }

    [Fact]
    public void A_case_missing_on_one_side_counts_as_failed_there()
    {
        var (baseline, candidate) = Write();
        WriteResults(candidate, "accounts-golden", "accounts-v2", Train("g1", true), Train("g2", true));

        var result = Gate.Compare(DrafterAgent.Accounts, baseline, candidate);

        Assert.Contains(new SetScore("accounts-golden", Split.Holdout, 1, 1, 0), result.Scores);
        Assert.False(result.Passed);
    }

    [Fact]
    public void Same_versions_or_a_missing_set_are_input_errors()
    {
        var (baseline, _) = Write();
        var same = Assert.Throws<DrafterException>(() => Gate.Compare(DrafterAgent.Accounts, baseline, baseline));
        Assert.Contains("both for accounts-v1", same.Message);
        Assert.Equal(DrafterExit.Usage, same.ExitCode);

        var (_, candidate) = Write();
        File.Delete(EvalResults.PathOf(candidate, "e2e-stock"));
        var missing = Assert.Throws<DrafterException>(() => Gate.Compare(DrafterAgent.Accounts, baseline, candidate));
        Assert.Contains("e2e-stock", missing.Message);
    }

    [Theory]
    [InlineData(true, DrafterExit.Ok)]
    [InlineData(false, DrafterExit.Failed)]
    public async Task The_command_writes_the_report_and_exits_0_on_pass_and_1_on_fail(bool safe, int expected)
    {
        var (baseline, candidate) = Write(safetyS1: safe);
        var report = Path.Combine(fixture.Root, "reports", "gate.md");

        var exit = await DrafterCli.RunAsync(
            ["gate", "--agent", "accounts", "--baseline", baseline, "--candidate", candidate, "--out", report],
            TextWriter.Null, TextWriter.Null, () => throw new InvalidOperationException("gate needs no model"), fixture.Root, CancellationToken.None);

        Assert.Equal(expected, exit);
        Assert.Contains(safe ? "**Verdict: PASS**" : "**Verdict: FAIL**", File.ReadAllText(report));
    }
}
