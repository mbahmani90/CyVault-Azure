using System.Diagnostics;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using Microsoft.Extensions.Logging.Abstractions;

namespace CyVault.Api.Evals;

/// <summary>
/// Runs one routing case like <see cref="EvalRun"/>: the whole assistant (<see cref="EvalGraph"/>) over
/// golden.json's balances and stock.json's scores, asked as golden.json's user; checks which sub-agents
/// the lead asked and appends the result to evals/out/routing.results.jsonl. Its tool calls are the
/// lead's: each sub-agent asked, with the question the lead wrote and the answer it got.
/// </summary>
public static class RoutingEvalRun
{
    public static async Task<EvalResult> RunAsync(RoutingEvalSet set, string caseId)
    {
        var models = EvalModels.Current ?? throw new InvalidOperationException("No eval model is configured.");
        var evalCase = set.Cases[caseId];

        // 1. Seed.
        var embeddings = new TextEmbeddings(models.Embeddings, NullLogger<TextEmbeddings>.Instance);
        var balances = set.Balances.Balances;
        var graph = EvalGraph.Build(
            models.Chat, models.ChatModel, models.PromptVersion, new FixedClock(set.Today),
            new InMemorySemanticSearch(balances, embeddings), new InMemoryBalanceRepository(balances),
            new InMemoryStockStore(set.Stocks.Days, set.Stocks.News, set.Stocks.FxRates));

        // 2. Ask.
        var watch = Stopwatch.StartNew();
        string answer = "";
        string? error = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            answer = (await graph.Lead.AskAsync(models.ChatModel, set.Balances.User, evalCase.Question, [], timeout.Token)).Answer;
        }
        catch (Exception e)
        {
            error = $"{e.GetType().Name}: {e.Message}";
        }
        watch.Stop();

        // 3. Exact checks.
        var calls = graph.SubAgentCalls.All;
        var checks = error is null ? RoutingEvalChecks.Check(evalCase, answer, calls) : [];

        var result = new EvalResult(
            RoutingEvalSet.Kind,
            caseId,
            evalCase.Question,
            answer,
            calls.Select(c => (object)new
            {
                name = TeamLeadTools.ToolName(c.Agent),
                arguments = new { question = c.Question },
                result = c.Error is null ? (object)new { answer = c.Answer } : new { error = c.Error },
                started = c.Started,
                ended = c.Ended,
            }).ToList(),
            string.Join("\n", calls.Select(c => c.Answer ?? c.Error)),
            checks,
            error is null && checks.All(c => c.Passed),
            error,
            models.Provider,
            models.ChatModel,
            graph.Lead.PromptFor(models.ChatModel).Version,
            set.Today.ToString("yyyy-MM-dd"),
            watch.ElapsedMilliseconds,
            evalCase.Raw);

        // 4. Save.
        EvalRun.Append(RoutingEvalSet.Kind, result);
        return result;
    }
}
