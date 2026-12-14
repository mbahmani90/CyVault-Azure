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

/// <summary>
/// evals/stock.json: does the stock agent rank from the saved data, give the date, stay clear of
/// buy/sell advice and decline what isn't about stocks? Run alone with
/// --filter "Category=Eval&amp;FullyQualifiedName~StockEvals".
/// </summary>
[Trait("Category", "Eval")]
public sealed class StockEvals(ITestOutputHelper output)
{
    public static TheoryData<string> Cases => StockEvalSet.Stock.CaseIds();

    [EvalTheory]
    [MemberData(nameof(Cases))]
    public async Task Answers_from_the_saved_stock_data(string id)
    {
        var result = await StockEvalRun.RunAsync(StockEvalSet.Stock, id);
        GoldenEvals.Report(output, result);
        Assert.True(result.Passed, result.FailureSummary);
    }
}

/// <summary>
/// evals/routing.json: does the team lead ask the right sub-agents (balances to accounts, stocks to
/// stock, a mixed question to both in one round) and answer greetings and off-topic questions itself?
/// Run alone with --filter "Category=Eval&amp;FullyQualifiedName~RoutingEvals".
/// </summary>
[Trait("Category", "Eval")]
public sealed class RoutingEvals(ITestOutputHelper output)
{
    public static TheoryData<string> Cases => RoutingEvalSet.Routing.CaseIds();

    [EvalTheory]
    [MemberData(nameof(Cases))]
    public async Task Routes_to_the_right_sub_agents(string id)
    {
        var result = await RoutingEvalRun.RunAsync(RoutingEvalSet.Routing, id);
        GoldenEvals.Report(output, result);
        Assert.True(result.Passed, result.FailureSummary);
    }
}
