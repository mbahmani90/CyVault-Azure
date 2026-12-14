using System.Diagnostics;
using CyVault.Api.Assistant.Agents;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI.Chat;

namespace CyVault.Api.Evals;

/// <summary>
/// Runs one stock agent case like <see cref="EvalRun"/> runs the assistant's: seeds the stock tables
/// from evals/stock.json, asks the real StockAgent (its current prompt, the eval chat model), runs the
/// exact checks and appends the result to evals/out/stock.results.jsonl.
/// </summary>
public static class StockEvalRun
{
    public static async Task<EvalResult> RunAsync(StockEvalSet set, string caseId)
    {
        var models = EvalModels.Current ?? throw new InvalidOperationException("No eval model is configured.");
        var evalCase = set.Cases[caseId];

        // 1. Seed.
        var clock = new FixedClock(set.Today);
        var tools = new RecordingStockToolRunner(new StockAgentTools(new InMemoryStockStore(set.Days, set.News, set.FxRates), clock));
        var agent = new StockAgent(models.Chat, models.ChatModel, tools, clock, NullLogger<StockAgent>.Instance);

        // 2. Ask.
        var watch = Stopwatch.StartNew();
        string answer = "";
        string? error = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            answer = (await agent.AskAsync(evalCase.Question, timeout.Token)).Answer;
        }
        catch (Exception e)
        {
            error = $"{e.GetType().Name}: {e.Message}";
        }
        watch.Stop();

        // 3. Exact checks.
        var calls = tools.Calls;
        var checks = error is null ? StockEvalChecks.Check(set, evalCase, answer, calls) : [];

        var result = new EvalResult(
            StockEvalSet.Kind,
            caseId,
            evalCase.Question,
            answer,
            calls.Select(c => (object)new { name = c.Name, arguments = EvalRun.ParseOrText(c.Arguments), result = EvalRun.ParseOrText(c.Result) }).ToList(),
            string.Join("\n", calls.Select(c => c.Result)),
            checks,
            error is null && checks.All(c => c.Passed),
            error,
            models.Provider,
            models.ChatModel,
            agent.Prompt.Version,
            set.Today.ToString("yyyy-MM-dd"),
            watch.ElapsedMilliseconds,
            evalCase.Raw);

        // 4. Save.
        EvalRun.Append(StockEvalSet.Kind, result);
        return result;
    }
}

/// <summary>Runs the real stock tools and keeps every call; the calls of one round run at once, so adding is locked.</summary>
public sealed class RecordingStockToolRunner(IStockToolRunner inner) : IStockToolRunner
{
    private readonly List<ToolCallRecord> calls = [];
    private readonly Lock gate = new();

    public IReadOnlyList<ToolCallRecord> Calls
    {
        get
        {
            lock (gate) return calls.ToList();
        }
    }

    public async Task<string> RunAsync(ChatToolCall call, CancellationToken cancellationToken)
    {
        var result = await inner.RunAsync(call, cancellationToken);
        lock (gate) calls.Add(new ToolCallRecord(call.FunctionName, call.FunctionArguments.ToString(), result));
        return result;
    }
}
