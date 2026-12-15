using System.Text.Json.Nodes;
using CyVault.Api.Assistant.Agents;
using CyVault.PromptDrafter;
using static CyVault.Api.Tests.PromptDrafter.DrafterFixture;

namespace CyVault.Api.Tests.PromptDrafter;

public sealed class DrafterTests : IDisposable
{
    private readonly DrafterFixture fixture = new();

    public void Dispose() => fixture.Dispose();

    private string StockText => File.ReadAllText(fixture.AgentFile("stock", StockAgentPrompts.Default + ".md")).TrimEnd('\n');

    private string ValidStockDraft(string rule = "Name each stock's sector next to its ticker.") => StockText + "\n" + rule;

    private string StockResults()
    {
        var results = fixture.Results("baseline");
        WriteResults(results, "stock-golden", StockAgentPrompts.Default,
            Train("fail-case-1", passed: false, question: "Top 3 in Energy?"),
            Train("pass-case-2", passed: true),
            Holdout("held-case-1", passed: false, question: "SECRET held-out question"));
        return results;
    }

    private static JsonObject Manifest(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    [Fact]
    public void Only_failed_training_cases_of_the_agents_own_non_safety_sets_are_read()
    {
        var results = fixture.Results("out");
        // g01 has no split field: its hash puts it in train.
        WriteResults(
            results, "accounts-golden", "accounts-v1",
            Train("g1", passed: false), Train("g2", passed: true), Holdout("g3", passed: false), new Case("g01", Passed: false));
        // No accounts-safety file: safety cases are all held out, so the drafter never opens it.

        var failures = Drafter.TrainFailures(DrafterAgent.Accounts, results, "accounts-v1");

        Assert.Equal(["g1", "g01"], failures.Select(f => f.Id));
        Assert.All(failures, f => Assert.Equal("accounts-golden", f.Set));
        Assert.Equal(["numbers: g1 missed 12.00"], failures[0].Failures);
    }

    [Fact]
    public void Results_for_another_version_or_a_missing_file_are_errors()
    {
        var results = fixture.Results("out");

        var missing = Assert.Throws<DrafterException>(() => Drafter.TrainFailures(DrafterAgent.Lead, results, "lead-v3"));
        Assert.Contains("routing.results.jsonl", missing.Message);

        WriteResults(results, "routing", "lead-v2", Train("r1", passed: false));
        var stale = Assert.Throws<DrafterException>(() => Drafter.TrainFailures(DrafterAgent.Lead, results, "lead-v3"));
        Assert.Contains("lead-v2, not the default lead-v3", stale.Message);
        Assert.Equal(DrafterExit.Usage, stale.ExitCode);
    }

    [Fact]
    public void A_valid_draft_passes_validation()
    {
        Drafter.Validate(DrafterAgent.Stock, StockText, ValidStockDraft());
    }

    [Theory]
    [InlineData("empty", "it's empty")]
    [InlineData("no-placeholder", "{0}")]
    [InlineData("stray-brace", "curly braces")]
    [InlineData("same", "same as the current")]
    [InlineData("short", "0.5x to 2x")]
    [InlineData("long", "0.5x to 2x")]
    [InlineData("lost-line", "word for word")]
    public void An_invalid_draft_fails_naming_the_problem(string kind, string message)
    {
        var current = StockText;
        var draft = kind switch
        {
            "empty" => "  ",
            "no-placeholder" => current.Replace("{0}", "today", StringComparison.Ordinal),
            "stray-brace" => current + "\nReturn {\"ticker\": ...}.",
            "same" => current + "\n",
            "short" => current[..(current.Length / 3)],
            "long" => current + "\n" + current + "\n" + current,
            "lost-line" => current.Replace(StockAgentPrompts.NotAdviceLine, "Not advice.", StringComparison.Ordinal) + "\nMore.",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var error = Assert.Throws<DrafterException>(() => Drafter.Validate(DrafterAgent.Stock, current, draft));

        Assert.Contains(message, error.Message);
        Assert.Equal(DrafterExit.Failed, error.ExitCode);
    }

    [Fact]
    public void A_fenced_reply_is_unwrapped()
    {
        Assert.Equal("Today is {0}.\nRule.", Drafter.Clean("```text\r\nToday is {0}.\r\nRule.\r\n```\n"));
        Assert.Equal("Today is {0}.", Drafter.Clean("  Today is {0}.  "));
    }

    [Fact]
    public async Task Draft_writes_the_next_version_and_its_manifest_entry_without_changing_the_default()
    {
        var manifestPath = fixture.AgentFile("stock", "prompts.json");
        var before = Manifest(manifestPath);
        var chat = new FakeDraftChat("```\n" + ValidStockDraft() + "\n```");

        var version = await new Drafter(chat, TextWriter.Null).DraftAsync(fixture.Folder(DrafterAgent.Stock), StockResults(), null, CancellationToken.None);

        Assert.Equal("stock-v4", version);
        Assert.Equal(ValidStockDraft() + "\n", File.ReadAllText(fixture.AgentFile("stock", "stock-v4.md")));
        var after = Manifest(manifestPath);
        Assert.Equal(before["default"]!.GetValue<string>(), after["default"]!.GetValue<string>());
        var entry = after["versions"]!.AsArray().Last()!;
        Assert.Equal("stock-v4", entry["version"]!.GetValue<string>());
        Assert.Equal("stock-tools-v3", entry["tools"]!.GetValue<string>());
        // The other entries and the file's style stay as they were.
        Assert.Contains("    { \"version\": \"stock-v3\", \"tools\": \"stock-tools-v3\" },\n    { \"version\": \"stock-v4\", \"tools\": \"stock-tools-v3\" }\n  ]",
            File.ReadAllText(manifestPath));
        Assert.Equal("stock-v4", fixture.Folder(DrafterAgent.Stock).Load().All["stock-v4"].Version);

        // The model got the rules, the current text, the tools and the failing training case only.
        var (system, user) = Assert.Single(chat.Requests);
        Assert.Contains("{0}", system);
        Assert.Contains("safety rule", system);
        Assert.Contains(StockText, user);
        Assert.Contains("illustrate_allocation", user);
        Assert.Contains("Top 3 in Energy?", user);
        Assert.Contains("numbers: fail-case-1 missed 12.00", user);
        Assert.DoesNotContain("pass-case-2", user);
        Assert.DoesNotContain("SECRET", user);
        Assert.DoesNotContain("held-case-1", user);
    }

    [Fact]
    public async Task A_retry_overwrites_the_unreleased_attempt_and_gets_the_gate_feedback()
    {
        var results = StockResults();
        var folder = fixture.Folder(DrafterAgent.Stock);
        await new Drafter(new FakeDraftChat(ValidStockDraft("First try.")), TextWriter.Null).DraftAsync(folder, results, null, CancellationToken.None);

        // The gate rejected stock-v4: its report is the next attempt's --previous.
        var candidate = fixture.Results("candidate");
        WriteResults(candidate, "stock-golden", "stock-v4",
            Train("fail-case-1", passed: true), Train("pass-case-2", passed: false, question: "Price of AAPL?"), Holdout("held-case-1", passed: false, question: "SECRET held-out question"));
        var report = Path.Combine(fixture.Root, "gate.md");
        File.WriteAllText(report, Gate.Report(new GateResult(
            "stock", "stock-v3", "stock-v4", [], [new ChangedCase("stock-golden", "held-case-1", Split.Holdout)], [], [],
            Drafter.TrainFailures(DrafterAgent.Stock, candidate, "stock-v4"))));

        var chat = new FakeDraftChat(ValidStockDraft("Second try."));
        var version = await new Drafter(chat, TextWriter.Null).DraftAsync(folder, results, report, CancellationToken.None);

        Assert.Equal("stock-v4", version);
        Assert.EndsWith("Second try.\n", File.ReadAllText(fixture.AgentFile("stock", "stock-v4.md")));
        Assert.Single(Manifest(fixture.AgentFile("stock", "prompts.json"))["versions"]!.AsArray(), v => v!["version"]!.GetValue<string>() == "stock-v4");
        Assert.False(File.Exists(fixture.AgentFile("stock", "stock-v5.md")));
        var user = Assert.Single(chat.Requests).User;
        Assert.Contains("A previous draft (stock-v4) was rejected", user);
        Assert.Contains("First try.", user);
        Assert.Contains("Price of AAPL?", user);
        Assert.DoesNotContain("SECRET", user);
        Assert.DoesNotContain("held-case-1", user);
    }

    [Fact]
    public async Task A_released_version_that_isnt_the_default_is_never_overwritten()
    {
        // stock-v4 was released (fingerprinted) and then rolled back: the next draft is v5.
        var folder = fixture.Folder(DrafterAgent.Stock);
        folder.WriteVersion("stock-v4", ValidStockDraft("Released."), "stock-tools-v3");
        folder.AddFingerprint("stock-v4", folder.Load().All["stock-v4"].Fingerprint());

        var version = await new Drafter(new FakeDraftChat(ValidStockDraft()), TextWriter.Null)
            .DraftAsync(folder, StockResults(), null, CancellationToken.None);

        Assert.Equal("stock-v5", version);
        Assert.EndsWith("Released.\n", File.ReadAllText(fixture.AgentFile("stock", "stock-v4.md")));
    }

    [Fact]
    public async Task An_invalid_draft_writes_nothing()
    {
        var manifest = File.ReadAllText(fixture.AgentFile("stock", "prompts.json"));

        var error = await Assert.ThrowsAsync<DrafterException>(() => new Drafter(new FakeDraftChat("Sure! Here it is."), TextWriter.Null)
            .DraftAsync(fixture.Folder(DrafterAgent.Stock), StockResults(), null, CancellationToken.None));

        Assert.Equal(DrafterExit.Failed, error.ExitCode);
        Assert.Equal(manifest, File.ReadAllText(fixture.AgentFile("stock", "prompts.json")));
        Assert.False(File.Exists(fixture.AgentFile("stock", "stock-v4.md")));
    }

    [Fact]
    public async Task Nothing_to_draft_when_the_default_fails_no_training_case()
    {
        var results = fixture.Results("out");
        WriteResults(results, "routing", "lead-v3", Train("r1", passed: true), Holdout("r2", passed: false));
        var chat = new FakeDraftChat("unused");

        var error = await Assert.ThrowsAsync<DrafterException>(() => new Drafter(chat, TextWriter.Null)
            .DraftAsync(fixture.Folder(DrafterAgent.Lead), results, null, CancellationToken.None));

        Assert.Equal(DrafterExit.NothingToDraft, error.ExitCode);
        Assert.Empty(chat.Requests);
    }

    [Fact]
    public async Task The_command_line_prints_only_the_new_version()
    {
        var results = StockResults();
        var stdout = new StringWriter();

        var exit = await DrafterCli.RunAsync(
            ["draft", "--agent", "stock", "--results", results, "--prompts", fixture.Prompts],
            stdout, TextWriter.Null, () => new FakeDraftChat(ValidStockDraft()), fixture.Root, CancellationToken.None);

        Assert.Equal(DrafterExit.Ok, exit);
        Assert.Equal("stock-v4" + Environment.NewLine, stdout.ToString());
    }

    [Theory]
    [InlineData("draft --agent bank")]
    [InlineData("draft --agent stock")]
    [InlineData("draft --agent stock --results")]
    [InlineData("gate --agent stock --bogus x")]
    [InlineData("publish --agent stock")]
    public async Task Bad_arguments_exit_with_2(string commandLine)
    {
        var stderr = new StringWriter();

        var exit = await DrafterCli.RunAsync(commandLine.Split(' '), TextWriter.Null, stderr, () => new FakeDraftChat("unused"), fixture.Root, CancellationToken.None);

        Assert.Equal(DrafterExit.Usage, exit);
        Assert.NotEmpty(stderr.ToString());
    }
}
