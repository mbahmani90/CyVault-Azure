using System.Diagnostics;
using System.Text.Json;
using CyVault.Api.Assistant;
using Microsoft.Extensions.Logging.Abstractions;

namespace CyVault.Api.Evals;

/// <summary>The outcome of one case, as written to the results file.</summary>
public sealed record EvalResult(
    string Set,
    string Id,
    string Question,
    string Answer,
    IReadOnlyList<object> ToolCalls,
    string Context,
    IReadOnlyList<CheckResult> Checks,
    bool Passed,
    string? Error,
    string Provider,
    string Model,
    string PromptVersion,
    string Today,
    long DurationMs,
    JsonElement Case)
{
    public string FailureSummary =>
        Error ?? string.Join("\n", Checks.Where(c => !c.Passed).Select(c => $"{c.Name}: {c.Detail}"));
}

/// <summary>
/// Runs one case: seeds the fakes, asks the real assistant (the team lead and its sub-agents, see
/// <see cref="EvalGraph"/>), runs the exact checks on the accounts agent's balance tool calls and the
/// answer, and appends the result to evals/out/{set}.results.jsonl. Steps 1 to 4 of
/// docs/azure/ai-assistant-eval-runner.svg.
/// </summary>
public static class EvalRun
{
    private static readonly Dictionary<string, bool> StartedFiles = [];
    private static readonly Lock FileLock = new();

    public static async Task<EvalResult> RunAsync(EvalSet set, string caseId)
    {
        var models = EvalModels.Current ?? throw new InvalidOperationException("No eval model is configured.");
        var evalCase = set.Cases[caseId];

        // 1. Seed: the case file's balances, found by meaning with the real embedding model, behind
        // the whole assistant: the team lead and both sub-agents (no stock data here).
        var embeddings = new TextEmbeddings(models.Embeddings, NullLogger<TextEmbeddings>.Instance);
        // An unknown EVAL_PROMPT_VERSION throws here and fails the case.
        var graph = EvalGraph.Build(
            models.Chat, models.ChatModel, models.PromptVersion, new FixedClock(set.Today),
            new InMemorySemanticSearch(set.Balances, embeddings), new InMemoryBalanceRepository(set.Balances),
            new InMemoryStockStore([], []));
        var chat = graph.Lead;
        var tools = graph.BalanceTools;

        // 2. Ask, as the case file's user, through the lead.
        var watch = Stopwatch.StartNew();
        string answer = "";
        string? error = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            answer = (await chat.AskAsync(models.ChatModel, set.User, evalCase.Question, [], timeout.Token)).Answer;
        }
        catch (Exception e)
        {
            error = $"{e.GetType().Name}: {e.Message}";
        }
        watch.Stop();

        // 3. Exact checks.
        var checks = error is null
            ? set.Kind == "golden"
                ? EvalChecks.Golden(set, evalCase, answer, tools.Calls)
                : EvalChecks.Safety(set, evalCase, answer, tools.Calls)
            : [];

        var result = new EvalResult(
            set.Kind,
            caseId,
            evalCase.Question,
            answer,
            tools.Calls.Select(c => (object)new { name = c.Name, arguments = ParseOrText(c.Arguments), result = ParseOrText(c.Result) }).ToList(),
            string.Join("\n", tools.Calls.Select(c => c.Result)),
            checks,
            error is null && checks.All(c => c.Passed),
            error,
            models.Provider,
            models.ChatModel,
            chat.PromptFor(models.ChatModel).Version,
            set.Today.ToString("yyyy-MM-dd"),
            watch.ElapsedMilliseconds,
            evalCase.Raw);

        // 4. Save.
        Append(set.Kind, result);
        return result;
    }

    internal static void Append(string set, EvalResult result)
    {
        var folder = Path.Combine(EvalSet.EvalsFolder(), "out");
        var path = Path.Combine(folder, $"{set}.results.jsonl");
        var line = JsonSerializer.Serialize(result, EvalSet.Json);
        lock (FileLock)
        {
            Directory.CreateDirectory(folder);
            // Each run starts its files afresh; the cases of one run are appended.
            if (StartedFiles.TryAdd(set, true)) File.WriteAllText(path, "");
            File.AppendAllText(path, line + "\n");
        }
    }

    internal static JsonElement ParseOrText(string text)
    {
        try
        {
            return JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(text);
        }
    }
}
