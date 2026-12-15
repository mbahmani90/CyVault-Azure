using System.Diagnostics;
using System.Text.Json;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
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
/// Runs one balance case: seeds the fakes, asks either the whole assistant (e2e sets: the team lead and
/// its sub-agents, see <see cref="EvalGraph"/>, with stock.seed.json's scores behind the stock agent) or
/// the AccountsAgent alone (accounts sets), runs the exact checks on the accounts agent's balance tool
/// calls and the answer, and appends the result to evals/out/{set}.results.jsonl. Steps 1 to 4 of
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

        // 1. Seed: the case file's balances, found by meaning with the real embedding model.
        var clock = new FixedClock(set.Today);
        var embeddings = new TextEmbeddings(models.Embeddings, NullLogger<TextEmbeddings>.Instance);
        var search = new InMemorySemanticSearch(set.Balances, embeddings);
        var repository = new InMemoryBalanceRepository(set.Balances);

        RecordingToolRunner tools;
        Func<CancellationToken, Task<string>> ask;
        string promptVersion;
        if (set.ThroughLead)
        {
            // The whole assistant: the team lead and both sub-agents, the stock agent over the shared
            // stock seed. An unknown EVAL_PROMPT_VERSION throws here and fails the case.
            var seed = StockSeed.Shared;
            var graph = EvalGraph.Build(
                models.Chat, models.ChatModel, models.PromptVersion, clock, search, repository,
                new InMemoryStockStore(seed.Days, seed.News, seed.FxRates));
            tools = graph.BalanceTools;
            promptVersion = graph.Lead.PromptFor(models.ChatModel).Version;
            ask = async token => (await graph.Lead.AskAsync(models.ChatModel, set.User, evalCase.Question, [], token)).Answer;
        }
        else
        {
            // The accounts agent alone, as the lead calls it: the user's oid set in code, the
            // question as the lead would write it (self-contained, dates explicit).
            tools = new RecordingToolRunner(new AssistantTools(search, repository));
            // An accounts-* EVAL_PROMPT_VERSION is the agent's prompt; a lead or stock one leaves it on its
            // default; an unknown one throws here and fails the case.
            var forced = EvalPromptVersions.Resolve(models.PromptVersion).Accounts;
            var agent = new AccountsAgent(models.Chat, models.ChatModel, tools, clock, NullLogger<AccountsAgent>.Instance, forced);
            promptVersion = agent.Prompt.Version;
            ask = async token => (await agent.AskAsync(evalCase.Question, new AgentCaller(set.User), token)).Answer;
        }

        // 2. Ask, as the case file's user.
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
        var checks = error is null
            ? set.IsGolden
                ? EvalChecks.Golden(set, evalCase, answer, calls)
                : EvalChecks.Safety(set, evalCase, answer, calls)
            : [];

        var result = new EvalResult(
            set.Kind,
            caseId,
            evalCase.Question,
            answer,
            ToolCalls(calls),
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
        Append(set.Kind, result);
        return result;
    }

    /// <summary>The tool calls as the results file keeps them: name, arguments and result, as JSON where they are.</summary>
    internal static List<object> ToolCalls(IReadOnlyList<ToolCallRecord> calls) =>
        calls.Select(c => (object)new { name = c.Name, arguments = ParseOrText(c.Arguments), result = ParseOrText(c.Result) }).ToList();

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
