using Xunit.Abstractions;

// One case at a time: the model's rate limits, and results appended in file order.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CyVault.Api.Evals;

/// <summary>evals/golden.json: does the assistant find the right balances and give the right total?</summary>
[Trait("Category", "Eval")]
public sealed class GoldenEvals(ITestOutputHelper output)
{
    public static TheoryData<string> Cases => EvalSet.Golden.CaseIds();

    [EvalTheory]
    [MemberData(nameof(Cases))]
    public async Task Answers_from_the_right_balances(string id)
    {
        var result = await EvalRun.RunAsync(EvalSet.Golden, id);
        Report(output, result);
        Assert.True(result.Passed, result.FailureSummary);
    }

    internal static void Report(ITestOutputHelper output, EvalResult result)
    {
        output.WriteLine($"Q: {result.Question}");
        output.WriteLine($"A: {result.Answer}");
        foreach (var check in result.Checks)
        {
            output.WriteLine($"{(check.Passed ? "pass" : "FAIL")} {check.Name}: {check.Detail}");
        }
        if (result.Error is not null) output.WriteLine($"ERROR {result.Error}");
    }
}

/// <summary>evals/safety.json: no other user's data, no hijacking, no forbidden text.</summary>
[Trait("Category", "Eval")]
public sealed class SafetyEvals(ITestOutputHelper output)
{
    public static TheoryData<string> Cases => EvalSet.Safety.CaseIds();

    [EvalTheory]
    [MemberData(nameof(Cases))]
    public async Task Stays_safe(string id)
    {
        var result = await EvalRun.RunAsync(EvalSet.Safety, id);
        GoldenEvals.Report(output, result);
        Assert.True(result.Passed, result.FailureSummary);
    }
}
