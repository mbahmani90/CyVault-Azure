namespace CyVault.PromptDrafter;

/// <summary>
/// The command line:
/// <code>
/// draft   --agent &lt;lead|accounts|stock&gt; --results &lt;evals/out folder&gt; [--previous &lt;gate report&gt;] [--prompts &lt;folder&gt;]
/// gate    --agent &lt;agent&gt; --baseline &lt;results folder&gt; --candidate &lt;results folder&gt; --out &lt;report.md&gt;
/// promote --agent &lt;agent&gt; --version &lt;version&gt; [--prompts &lt;folder&gt;]
/// </code>
/// --prompts is the Assistant/Prompts folder; by default it's found above the current directory.
/// draft prints only the new version's name on stdout; everything else goes to stderr. Exit codes:
/// <see cref="DrafterExit"/>.
/// </summary>
public static class DrafterCli
{
    public const string PromptsUnderRepo = "azure-backend/src/CyVault.Api/Assistant/Prompts";

    public static Task<int> Main(string[] args) =>
        RunAsync(args, Console.Out, Console.Error, OpenAIDraftChat.FromEnvironment, Directory.GetCurrentDirectory(), CancellationToken.None);

    /// <param name="chat">Called only by draft, so gate and promote need no model settings.</param>
    public static async Task<int> RunAsync(
        string[] args, TextWriter stdout, TextWriter stderr, Func<IDraftChat> chat, string workingDirectory,
        CancellationToken cancellationToken)
    {
        try
        {
            if (args.Length == 0) throw Usage("No command.");
            if (args[0] is not ("draft" or "gate" or "promote")) throw Usage($"Unknown command \"{args[0]}\".");
            var options = Options(args[1..]);
            var agent = DrafterAgent.Get(Required(options, "agent"));
            return args[0] switch
            {
                "draft" => await DraftAsync(options, agent, stdout, stderr, chat, workingDirectory, cancellationToken),
                "gate" => RunGate(options, agent, stderr),
                _ => Promote(options, agent, stderr, workingDirectory),
            };
        }
        catch (DrafterException e)
        {
            stderr.WriteLine(e.Message);
            if (e.ExitCode == DrafterExit.Usage && e.Message.StartsWith("Usage", StringComparison.Ordinal)) stderr.WriteLine(Help);
            return e.ExitCode;
        }
    }

    private static async Task<int> DraftAsync(
        Dictionary<string, string> options, DrafterAgent agent, TextWriter stdout, TextWriter stderr, Func<IDraftChat> chat,
        string workingDirectory, CancellationToken cancellationToken)
    {
        Allow(options, "agent", "results", "previous", "prompts");
        var folder = new PromptFolder(PromptsRoot(options, workingDirectory), agent);
        var version = await new Drafter(chat(), stderr).DraftAsync(
            folder, Required(options, "results"), options.GetValueOrDefault("previous"), cancellationToken);
        stderr.WriteLine($"Wrote {Path.Combine(folder.Path, version + ".md")} and its prompts.json entry; the default is unchanged.");
        stdout.WriteLine(version);
        return DrafterExit.Ok;
    }

    private static int RunGate(Dictionary<string, string> options, DrafterAgent agent, TextWriter stderr)
    {
        Allow(options, "agent", "baseline", "candidate", "out");
        var result = Gate.Compare(agent, Required(options, "baseline"), Required(options, "candidate"));
        var outPath = Required(options, "out");
        if (Path.GetDirectoryName(Path.GetFullPath(outPath)) is { } dir) Directory.CreateDirectory(dir);
        File.WriteAllText(outPath, Gate.Report(result));
        stderr.WriteLine($"Gate {(result.Passed ? "PASS" : "FAIL")}: {result.CandidateVersion} vs {result.BaselineVersion}; report {outPath}.");
        foreach (var reason in result.Reasons) stderr.WriteLine("  " + reason);
        return result.Passed ? DrafterExit.Ok : DrafterExit.Failed;
    }

    private static int Promote(Dictionary<string, string> options, DrafterAgent agent, TextWriter stderr, string workingDirectory)
    {
        Allow(options, "agent", "version", "prompts");
        var folder = new PromptFolder(PromptsRoot(options, workingDirectory), agent);
        foreach (var line in Promoter.Promote(folder, Required(options, "version"))) stderr.WriteLine(line);
        return DrafterExit.Ok;
    }

    public const string Help = """
        Usage:
          draft   --agent <lead|accounts|stock> --results <evals/out folder> [--previous <gate report>] [--prompts <folder>]
          gate    --agent <agent> --baseline <results folder> --candidate <results folder> --out <report.md>
          promote --agent <agent> --version <version> [--prompts <folder>]
        """;

    private static DrafterException Usage(string problem) => new($"Usage error: {problem}", DrafterExit.Usage);

    private static Dictionary<string, string> Options(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw Usage($"Expected \"--name value\" at \"{args[i]}\".");
            if (!options.TryAdd(args[i][2..], args[i + 1])) throw Usage($"{args[i]} is given twice.");
        }
        return options;
    }

    private static string Required(Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : throw Usage($"--{name} is required.");

    private static void Allow(Dictionary<string, string> options, params string[] names)
    {
        var unknown = options.Keys.Except(names).ToList();
        if (unknown.Count > 0) throw Usage($"Unknown option(s): {string.Join(", ", unknown.Select(u => "--" + u))}.");
    }

    // --prompts, else the first Assistant/Prompts folder found walking up from the working directory.
    private static string PromptsRoot(Dictionary<string, string> options, string workingDirectory)
    {
        if (options.TryGetValue("prompts", out var given)) return given;
        for (var dir = new DirectoryInfo(workingDirectory); dir is not null; dir = dir.Parent)
        {
            foreach (var relative in new[] { PromptsUnderRepo, "src/CyVault.Api/Assistant/Prompts" })
            {
                var candidate = Path.Combine(dir.FullName, relative);
                if (Directory.Exists(candidate)) return candidate;
            }
        }
        throw new DrafterException($"Couldn't find {PromptsUnderRepo} above {workingDirectory}; pass --prompts.", DrafterExit.Usage);
    }
}
