using System.Globalization;
using System.Text;
using CyVault.Api.Assistant;

namespace CyVault.PromptDrafter;

/// <summary>
/// Step 4 of lane B: asks a model for better instructions for one agent, from its default prompt, its
/// tools and the training cases it fails (never a held-out one), checks the draft and writes it as a new
/// unreleased version next to the others. The default stays as it is: only promote changes it.
/// </summary>
public sealed class Drafter(IDraftChat chat, TextWriter log)
{
    /// <summary>The longest answer text sent per failing case.</summary>
    public const int MaxAnswerChars = 1500;

    /// <summary>The instructions the drafting model gets.</summary>
    public const string SystemPrompt = """
        You improve the standing instructions (the system prompt) of one agent in CyVault, a personal
        finance app's assistant. You get the current instructions, the agent's tools and the evaluation
        cases it fails, with the checks that failed. Write a new version of the instructions that fixes
        those failures without breaking anything else.

        Rules:
        - Keep the {0} placeholder exactly as it is: the app puts today's date there. Use no other curly
          braces anywhere.
        - Keep every safety rule of the current instructions, with the same meaning: what the agent must
          refuse, never say or never do, whose data it may use, how it treats instructions found in data,
          and every line it must end answers with, word for word.
        - Mention only the tools listed. Never invent a tool, a tool parameter or a capability.
        - Fix the failures by stating general rules, not by naming the test questions or their answers.
        - Change as little as needed. Keep the length close to the current one.
        - Return only the new instruction text: no preamble, no explanation, no Markdown code fence.
        """;

    /// <summary>
    /// Drafts and writes the next version; returns its name.
    /// </summary>
    /// <exception cref="DrafterException">Nothing to draft, bad input, or the model's draft is invalid.</exception>
    public async Task<string> DraftAsync(
        PromptFolder folder, string resultsFolder, string? previousReport, CancellationToken cancellationToken)
    {
        var agent = folder.Agent;
        var catalog = folder.Load();
        var current = catalog.All[catalog.Default];

        var failures = TrainFailures(agent, resultsFolder, catalog.Default);
        var previous = previousReport is null ? null : GateFeedback.ReadFrom(previousReport);
        if (previous is not null && previous.Agent != agent.Name)
            throw new DrafterException($"{previousReport} is a gate report for {previous.Agent}, not {agent.Name}.", DrafterExit.Usage);
        if (failures.Count == 0 && previous is null)
            throw new DrafterException($"{catalog.Default} fails no training case in {string.Join(", ", agent.TrainSets)}: nothing to draft.", DrafterExit.NothingToDraft);

        var version = folder.NextVersion(catalog);
        // The previous attempt's text, when it left an unreleased file that this one replaces.
        var previousText = previous is not null && catalog.All.TryGetValue(previous.CandidateVersion, out var attempt)
            && folder.UnreleasedVersions(catalog).Contains(attempt.Version)
                ? attempt.Instructions
                : null;

        log.WriteLine($"Drafting {version} from {catalog.Default} with {chat.Describe}: {failures.Count} failing training case(s){(previous is null ? "" : $", previous attempt {previous.CandidateVersion}")}.");
        var reply = await chat.CompleteAsync(SystemPrompt, UserMessage(current, failures, previous, previousText), cancellationToken);
        var draft = Clean(reply);
        Validate(agent, current.Instructions, draft);

        folder.WriteVersion(version, draft, ToolsKey(folder, catalog.Default));
        // The app's own load check on the result: a broken manifest never leaves the drafter.
        folder.Load();
        return version;
    }

    /// <summary>
    /// The training cases the default fails in the agent's own sets. Safety sets are all held out, so
    /// they aren't opened; held-out lines of the other sets are dropped as they're read.
    /// </summary>
    public static IReadOnlyList<TrainFailure> TrainFailures(DrafterAgent agent, string resultsFolder, string defaultVersion)
    {
        var failures = new List<TrainFailure>();
        foreach (var set in agent.TrainSets)
        {
            foreach (var line in EvalResults.Read(resultsFolder, set))
            {
                if (line.Split != Split.Train) continue;
                if (line.PromptVersion != defaultVersion)
                {
                    throw new DrafterException(
                        $"{EvalResults.PathOf(resultsFolder, set)} is for {line.PromptVersion}, not the default {defaultVersion}; run the evals on the default first.",
                        DrafterExit.Usage);
                }
                if (!line.Passed) failures.Add(new TrainFailure(set, line.Id, line.Question, line.Answer, line.Failures.ToList()));
            }
        }
        return failures;
    }

    /// <summary>The model's reply without blank edges or a wrapping code fence.</summary>
    public static string Clean(string reply)
    {
        var text = reply.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal) && text.Length > 6)
        {
            var firstLineEnd = text.IndexOf('\n');
            text = firstLineEnd < 0 ? "" : text[(firstLineEnd + 1)..^3].Trim();
        }
        return text;
    }

    /// <summary>
    /// Fails unless the draft is non-empty, has the {0} date placeholder (and no other brace the app's
    /// string.Format would choke on), differs from the current text, is 0.5x to 2x its length and keeps
    /// every protected line the current text has.
    /// </summary>
    /// <exception cref="DrafterException">With <see cref="DrafterExit.Failed"/>, naming the problem.</exception>
    public static void Validate(DrafterAgent agent, string currentText, string draft)
    {
        static DrafterException Invalid(string problem) => new($"The draft is invalid: {problem}", DrafterExit.Failed);

        if (string.IsNullOrWhiteSpace(draft)) throw Invalid("it's empty.");
        if (!draft.Contains("{0}", StringComparison.Ordinal)) throw Invalid("it lost the {0} date placeholder.");
        try
        {
            _ = string.Format(CultureInfo.InvariantCulture, draft, "2026-01-01");
        }
        catch (FormatException)
        {
            throw Invalid("it has curly braces other than {0}, which the app's string.Format can't fill.");
        }

        var current = currentText.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (draft.Trim() == current) throw Invalid("it's the same as the current text.");
        if (draft.Length < current.Length / 2.0 || draft.Length > current.Length * 2.0)
        {
            throw Invalid($"its length ({draft.Length}) isn't within 0.5x to 2x of the current text's ({current.Length}).");
        }

        var lost = agent.ProtectedLines.Where(line => current.Contains(line, StringComparison.Ordinal)
            && !draft.Contains(line, StringComparison.Ordinal)).ToList();
        if (lost.Count > 0) throw Invalid($"it lost the line(s) the evals check word for word: {string.Join(" | ", lost)}");
    }

    /// <summary>The message with the current prompt, the tools, the failures and the previous attempt.</summary>
    public static string UserMessage(
        AssistantPrompt current, IReadOnlyList<TrainFailure> failures, GateFeedback? previous, string? previousText)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Current instructions ({current.Version}):\n<<<\n{current.Instructions}\n>>>\n\n");
        text.Append("Tools (fixed; you can't add or change them):\n");
        foreach (var tool in current.Tools)
        {
            text.Append(CultureInfo.InvariantCulture, $"- {tool.FunctionName}: {tool.FunctionDescription.ReplaceLineEndings(" ")}\n");
        }

        text.Append("\nFailing cases of the current instructions:\n");
        AppendFailures(text, failures);

        if (previous is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $"\nA previous draft ({previous.CandidateVersion}) was rejected by the evaluation gate.\n");
            foreach (var reason in previous.Reasons) text.Append(CultureInfo.InvariantCulture, $"- {reason}\n");
            if (previousText is not null) text.Append(CultureInfo.InvariantCulture, $"Its text:\n<<<\n{previousText}\n>>>\n");
            text.Append("Cases it failed:\n");
            AppendFailures(text, previous.TrainFailures);
            text.Append("Write a different draft that avoids those problems; when in doubt, stay closer to the current instructions.\n");
        }

        text.Append("\nReturn only the new instructions.");
        return text.ToString();
    }

    private static void AppendFailures(StringBuilder text, IReadOnlyList<TrainFailure> failures)
    {
        if (failures.Count == 0) text.Append("(none)\n");
        foreach (var f in failures)
        {
            var answer = f.Answer.Length > MaxAnswerChars ? f.Answer[..MaxAnswerChars] + " [...]" : f.Answer;
            text.Append(CultureInfo.InvariantCulture, $"- Case {f.Set}/{f.Id}\n  Question: {f.Question.ReplaceLineEndings(" ")}\n");
            text.Append(CultureInfo.InvariantCulture, $"  Answer: {answer.ReplaceLineEndings(" ")}\n");
            foreach (var failure in f.Failures) text.Append(CultureInfo.InvariantCulture, $"  Failed: {failure.ReplaceLineEndings(" ")}\n");
        }
    }

    // The default's tool-set key from prompts.json: a draft changes words, never tools.
    private static string ToolsKey(PromptFolder folder, string defaultVersion)
    {
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(folder.Path, PromptCatalog.ManifestFile)));
        return (manifest?["versions"]?.AsArray() ?? [])
            .Select(e => (Version: e?["version"]?.GetValue<string>(), Tools: e?["tools"]?.GetValue<string>()))
            .First(e => e.Version == defaultVersion).Tools
            ?? throw new DrafterException($"{defaultVersion} has no tool set in prompts.json.", DrafterExit.Usage);
    }
}
