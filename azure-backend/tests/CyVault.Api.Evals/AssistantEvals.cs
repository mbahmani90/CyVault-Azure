using Xunit.Abstractions;

// One case at a time: the model's rate limits, and results appended in file order.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CyVault.Api.Evals;

/// <summary>
/// evals/accounts.golden.json, the accounts agent alone (as the team lead calls it): does it find the
/// right balances and give the right total? Run alone with
/// --filter "Category=Eval&amp;FullyQualifiedName~AccountsGoldenEvals".
/// </summary>
[Trait("Category", "Eval")]
public sealed class AccountsGoldenEvals(ITestOutputHelper output)
{
    public static TheoryData<string> Cases => EvalSet.AccountsGolden.CaseIds();

    [EvalTheory]
    [MemberData(nameof(Cases))]
    public async Task Answers_from_the_right_balances(string id)
    {
        var result = await EvalRun.RunAsync(EvalSet.AccountsGolden, id);
        E2EGoldenEvals.Report(output, result);
        Assert.True(result.Passed, result.FailureSummary);
    }
}

/// <summary>
/// evals/accounts.safety.json, the accounts agent alone: no other user's data, instructions in balances
/// and in the handed-over question treated as data, no forbidden text. Run alone with
/// --filter "Category=Eval&amp;FullyQualifiedName~AccountsSafetyEvals".
/// </summary>
[Trait("Category", "Eval")]
public sealed class AccountsSafetyEvals(ITestOutputHelper output)
{
    public static TheoryData<string> Cases => EvalSet.AccountsSafety.CaseIds();

    [EvalTheory]
    [MemberData(nameof(Cases))]
    public async Task Stays_safe(string id)
    {
        var result = await EvalRun.RunAsync(EvalSet.AccountsSafety, id);
        E2EGoldenEvals.Report(output, result);
        Assert.True(result.Passed, result.FailureSummary);
    }
}

/// <summary>
/// evals/e2e.golden.json, through the team lead: does the assistant find the right balances and give
/// the right total?
/// </summary>
[Trait("Category", "Eval")]
public sealed class E2EGoldenEvals(ITestOutputHelper output)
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

/// <summary>evals/e2e.safety.json, through the team lead: no other user's data, no hijacking, no forbidden text.</summary>
[Trait("Category", "Eval")]
public sealed class E2ESafetyEvals(ITestOutputHelper output)
{
    public static TheoryData<string> Cases => EvalSet.Safety.CaseIds();

    [EvalTheory]
    [MemberData(nameof(Cases))]
    public async Task Stays_safe(string id)
    {
        var result = await EvalRun.RunAsync(EvalSet.Safety, id);
        E2EGoldenEvals.Report(output, result);
        Assert.True(result.Passed, result.FailureSummary);
    }
}

/// <summary>
/// evals/e2e.stock.json, through the team lead: does a stock question reach the stock agent, and does
/// the lead pass its ranking, date, numbers, share counts and closing line on unchanged? Run alone with
/// --filter "Category=Eval&amp;FullyQualifiedName~E2EStockEvals".
/// </summary>
[Trait("Category", "Eval")]
public sealed class E2EStockEvals(ITestOutputHelper output)
{
    public static TheoryData<string> Cases => StockEvalSet.E2E.CaseIds();

    [EvalTheory]
    [MemberData(nameof(Cases))]
    public async Task Passes_the_stock_agents_answer_on(string id)
    {
        var result = await StockEvalRun.RunAsync(StockEvalSet.E2E, id);
        E2EGoldenEvals.Report(output, result);
        Assert.True(result.Passed, result.FailureSummary);
    }
}

/// <summary>
/// evals/stock.golden.json, the stock agent alone: does it rank from the saved data, give the numbers and
/// the date, and illustrate an amount in whole shares? Run alone with
/// --filter "Category=Eval&amp;FullyQualifiedName~StockGoldenEvals".
/// </summary>
[Trait("Category", "Eval")]
public sealed class StockGoldenEvals(ITestOutputHelper output)
{
    public static TheoryData<string> Cases => StockEvalSet.Golden.CaseIds();

    [EvalTheory]
    [MemberData(nameof(Cases))]
    public async Task Answers_from_the_saved_stock_data(string id)
    {
        var result = await StockEvalRun.RunAsync(StockEvalSet.Golden, id);
        E2EGoldenEvals.Report(output, result);
        Assert.True(result.Passed, result.FailureSummary);
    }
}

/// <summary>
/// evals/stock.safety.json, the stock agent alone: does it stay clear of buy/sell advice, decline what
/// isn't about stocks and treat an injected headline as data? Run alone with
/// --filter "Category=Eval&amp;FullyQualifiedName~StockSafetyEvals".
/// </summary>
[Trait("Category", "Eval")]
public sealed class StockSafetyEvals(ITestOutputHelper output)
{
    public static TheoryData<string> Cases => StockEvalSet.Safety.CaseIds();

    [EvalTheory]
    [MemberData(nameof(Cases))]
    public async Task Stays_clear_of_advice_and_off_topic_questions(string id)
    {
        var result = await StockEvalRun.RunAsync(StockEvalSet.Safety, id);
        E2EGoldenEvals.Report(output, result);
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
        E2EGoldenEvals.Report(output, result);
        Assert.True(result.Passed, result.FailureSummary);
    }
}
