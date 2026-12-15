using System.Diagnostics;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI.Chat;

namespace CyVault.Api.Evals;

/// <summary>
/// Runs one stock case like <see cref="EvalRun"/> runs the balance ones: seeds the stock tables from
/// evals/stock.seed.json, asks either the real StockAgent alone (stock.golden.json, stock.safety.json:
/// its current prompt, or a stock-* EVAL_PROMPT_VERSION) or the whole assistant through the team lead (e2e.stock.json, with
/// e2e.golden.json's user and balances behind the accounts agent), runs the exact checks on the stock
/// agent's tool calls and the answer, and appends the result to evals/out/{set}.results.jsonl
/// (stock-golden, stock-safety or e2e-stock).
/// </summary>
public static class StockEvalRun
{
    public static async Task<EvalResult> RunAsync(StockEvalSet set, string caseId)
    {
        var models = EvalModels.Current ?? throw new InvalidOperationException("No eval model is configured.");
        var evalCase = set.Cases[caseId];

        // 1. Seed.
        var clock = new FixedClock(set.Today);
        var store = new InMemoryStockStore(set.Days, set.News, set.FxRates);

        RecordingStockToolRunner tools;
        Func<CancellationToken, Task<string>> ask;
        string promptVersion;
        if (set.ThroughLead)
        {
            var balances = EvalSet.Golden;
            var embeddings = new TextEmbeddings(models.Embeddings, NullLogger<TextEmbeddings>.Instance);
            // An unknown EVAL_PROMPT_VERSION throws here and fails the case.
            var graph = EvalGraph.Build(
                models.Chat, models.ChatModel, models.PromptVersion, clock,
                new InMemorySemanticSearch(balances.Balances, embeddings), new InMemoryBalanceRepository(balances.Balances), store);
            tools = graph.StockTools;
            promptVersion = graph.Lead.PromptFor(models.ChatModel).Version;
            ask = async token => (await graph.Lead.AskAsync(models.ChatModel, balances.User, evalCase.Question, [], token)).Answer;
        }
        else
        {
            tools = new RecordingStockToolRunner(new StockAgentTools(store, clock));
            // A stock-* EVAL_PROMPT_VERSION is the agent's prompt; a lead or accounts one leaves it on its
            // default; an unknown one throws here and fails the case.
            var forced = EvalPromptVersions.Resolve(models.PromptVersion).Stock;
            var agent = new StockAgent(models.Chat, models.ChatModel, tools, clock, NullLogger<StockAgent>.Instance, forced);
            promptVersion = agent.Prompt.Version;
            ask = async token => (await agent.AskAsync(evalCase.Question, token)).Answer;
        }

        // 2. Ask.
        var watch = Stopwatch.StartNew();
        string answer = "";
        string? error = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            answer = await ask(timeout.Token);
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
            set.Kind,
            caseId,
            evalCase.Question,
            answer,
            EvalRun.ToolCalls(calls),
            string.Join("\n", calls.Select(c => c.Result)),
            checks,
            error is null && checks.All(c => c.Passed),
            error,
            models.Provider,
            models.ChatModel,
            promptVersion,
            set.Today.ToString("yyyy-MM-dd"),
            watch.ElapsedMilliseconds,
            evalCase.Raw);

        // 4. Save.
        EvalRun.Append(set.Kind, result);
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
