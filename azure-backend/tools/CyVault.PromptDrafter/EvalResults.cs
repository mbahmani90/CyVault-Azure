using System.Text.Json;

namespace CyVault.PromptDrafter;

/// <summary>One check of a results line: its name, whether it passed and why.</summary>
public sealed record ResultCheck(string Name, bool Passed, string Detail);

/// <summary>
/// One line of evals/out/{set}.results.jsonl (an EvalResult from tests/CyVault.Api.Evals), the parts the
/// drafter and the gate use. <see cref="Split"/> comes from <see cref="EvalSplit"/>.
/// </summary>
public sealed record ResultLine(
    string Set,
    string Id,
    string Question,
    string Answer,
    IReadOnlyList<ResultCheck> Checks,
    bool Passed,
    string? Error,
    string PromptVersion,
    Split Split)
{
    /// <summary>The failed checks as "name: detail", or the run's error.</summary>
    public IEnumerable<string> Failures =>
        Error is not null ? [$"error: {Error}"] : Checks.Where(c => !c.Passed).Select(c => $"{c.Name}: {c.Detail}");
}

/// <summary>Reads results files from a folder the eval run wrote (evals/out, or a copy of it).</summary>
public static class EvalResults
{
    /// <summary>The results file of set <paramref name="kind"/> in <paramref name="folder"/>.</summary>
    public static string PathOf(string folder, string kind) => Path.Combine(folder, $"{kind}.results.jsonl");

    /// <summary>Every line of set <paramref name="kind"/>, in file order; a case run twice keeps its last line.</summary>
    /// <exception cref="DrafterException">The file is missing, or a line isn't a results line.</exception>
    public static IReadOnlyList<ResultLine> Read(string folder, string kind)
    {
        var path = PathOf(folder, kind);
        if (!File.Exists(path))
            throw new DrafterException($"No results for set \"{kind}\": {path} doesn't exist.", DrafterExit.Usage);

        var byId = new Dictionary<string, ResultLine>(StringComparer.Ordinal);
        var number = 0;
        foreach (var text in File.ReadLines(path))
        {
            number++;
            if (string.IsNullOrWhiteSpace(text)) continue;
            ResultLine line;
            try
            {
                line = Parse(kind, text);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
            {
                throw new DrafterException($"{path}, line {number}: not a results line ({e.Message}).", DrafterExit.Usage);
            }
            byId[line.Id] = line;
        }
        return byId.Values.ToList();
    }

    private static ResultLine Parse(string kind, string text)
    {
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        var set = root.TryGetProperty("set", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : kind;
        if (set != kind) throw new InvalidOperationException($"it's for set \"{set}\", not \"{kind}\"");
        var id = root.GetProperty("id").GetString() ?? throw new InvalidOperationException("no id");

        var checks = root.TryGetProperty("checks", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Select(check => new ResultCheck(
                Text(check, "name"), check.TryGetProperty("passed", out var p) && p.GetBoolean(), Text(check, "detail"))).ToList()
            : [];
        JsonElement? evalCase = root.TryGetProperty("case", out var raw) ? raw : null;

        return new ResultLine(
            set,
            id,
            Text(root, "question"),
            Text(root, "answer"),
            checks,
            root.GetProperty("passed").GetBoolean(),
            root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String ? error.GetString() : null,
            Text(root, "promptVersion"),
            EvalSplit.Of(kind, id, evalCase));
    }

    private static string Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
}
