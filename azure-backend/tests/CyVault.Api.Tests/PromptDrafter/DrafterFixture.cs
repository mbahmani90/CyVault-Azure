using System.Text.Json;
using CyVault.PromptDrafter;

namespace CyVault.Api.Tests.PromptDrafter;

/// <summary>
/// A scratch folder for one test: a copy of the real Assistant/Prompts files (so the real tool sets load
/// them) and results folders written line by line. Deleted afterwards.
/// </summary>
internal sealed class DrafterFixture : IDisposable
{
    public DrafterFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "cyvault-drafter-" + Guid.NewGuid().ToString("N"));
        Prompts = Path.Combine(Root, "Prompts");
        foreach (var agent in DrafterAgent.All)
        {
            var source = Path.Combine(SourcePrompts(), agent.Name);
            var target = Directory.CreateDirectory(Path.Combine(Prompts, agent.Name)).FullName;
            foreach (var file in Directory.GetFiles(source).Where(f => f.EndsWith(".md", StringComparison.Ordinal) || f.EndsWith(".json", StringComparison.Ordinal)))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
            }
        }
    }

    public string Root { get; }

    /// <summary>The copy of Assistant/Prompts.</summary>
    public string Prompts { get; }

    public PromptFolder Folder(DrafterAgent agent) => new(Prompts, agent);

    public string AgentFile(string agent, string file) => Path.Combine(Prompts, agent, file);

    /// <summary>A results folder under the scratch root, created empty.</summary>
    public string Results(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    /// <summary>Writes {set}.results.jsonl in <paramref name="folder"/>, one EvalResult-shaped line per case.</summary>
    public static void WriteResults(string folder, string set, string version, params Case[] cases)
    {
        var lines = cases.Select(c => JsonSerializer.Serialize(new
        {
            set,
            id = c.Id,
            question = c.Question ?? $"Question {c.Id}?",
            answer = $"Answer to {c.Id}.",
            toolCalls = Array.Empty<object>(),
            context = "",
            checks = c.Passed
                ? new[] { new { name = "tools", passed = true, detail = "ok" } }
                : [new { name = "tools", passed = true, detail = "ok" }, new { name = "numbers", passed = false, detail = $"{c.Id} missed 12.00" }],
            passed = c.Passed,
            error = (string?)null,
            provider = "fake",
            model = "fake-model",
            promptVersion = version,
            today = "2026-12-14",
            durationMs = 1,
            @case = c.Split is null
                ? (object)new { id = c.Id, question = c.Question ?? $"Question {c.Id}?" }
                : new { id = c.Id, question = c.Question ?? $"Question {c.Id}?", split = c.Split },
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        File.WriteAllText(EvalResults.PathOf(folder, set), string.Join("\n", lines) + "\n");
    }

    /// <summary>One case of a results file; <see cref="Split"/> is its "split" field (null: none).</summary>
    public sealed record Case(string Id, bool Passed, string? Split = null, string? Question = null);

    public static Case Train(string id, bool passed, string? question = null) => new(id, passed, "train", question);

    public static Case Holdout(string id, bool passed, string? question = null) => new(id, passed, "holdout", question);

    /// <summary>The source tree's Assistant/Prompts, found above the test binaries.</summary>
    public static string SourcePrompts() => Above(Path.Combine("src", "CyVault.Api", "Assistant", "Prompts"));

    /// <summary>The repository's evals folder.</summary>
    public static string EvalsFolder() => Above("evals", must: "e2e.golden.json");

    private static string Above(string relative, string? must = null)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (Directory.Exists(candidate) && (must is null || File.Exists(Path.Combine(candidate, must)))) return candidate;
        }
        throw new DirectoryNotFoundException($"No {relative} above {AppContext.BaseDirectory}.");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A scratch folder left in the temp directory is harmless.
        }
    }
}

/// <summary>Returns a fixed reply (or one per call) and keeps what it was asked.</summary>
internal sealed class FakeDraftChat(params string[] replies) : IDraftChat
{
    private int calls;

    public List<(string System, string User)> Requests { get; } = [];

    public string Describe => "fake";

    public Task<string> CompleteAsync(string system, string user, CancellationToken cancellationToken)
    {
        Requests.Add((system, user));
        return Task.FromResult(replies[Math.Min(calls++, replies.Length - 1)]);
    }
}
