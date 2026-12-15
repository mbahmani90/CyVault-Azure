using System.Text.Json.Nodes;
using CyVault.PromptDrafter;

namespace CyVault.Api.Tests.PromptDrafter;

public sealed class PromoterTests : IDisposable
{
    private readonly DrafterFixture fixture = new();

    public void Dispose() => fixture.Dispose();

    private PromptFolder StockWithV4(string rule = "Name each stock's sector.")
    {
        var folder = fixture.Folder(DrafterAgent.Stock);
        var current = File.ReadAllText(fixture.AgentFile("stock", "stock-v3.md")).TrimEnd('\n');
        folder.WriteVersion("stock-v4", current + "\n" + rule, "stock-tools-v3");
        return folder;
    }

    [Fact]
    public void The_checked_in_fingerprints_match_what_the_drafter_computes()
    {
        foreach (var agent in DrafterAgent.All)
        {
            var folder = fixture.Folder(agent);
            var catalog = folder.Load();
            Assert.Equal(
                folder.Fingerprints().OrderBy(e => e.Key, StringComparer.Ordinal),
                catalog.All.ToDictionary(e => e.Key, e => e.Value.Fingerprint()).OrderBy(e => e.Key, StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Promote_sets_the_default_and_adds_the_fingerprint_keeping_the_others()
    {
        var folder = StockWithV4();
        var fingerprintsBefore = File.ReadAllText(fixture.AgentFile("stock", "fingerprints.json"));
        var expected = folder.Load().All["stock-v4"].Fingerprint();

        var log = Promoter.Promote(folder, "stock-v4");

        var catalog = folder.Load();
        Assert.Equal("stock-v4", catalog.Default);
        Assert.Equal(4, catalog.All.Count);
        var fingerprints = File.ReadAllText(fixture.AgentFile("stock", "fingerprints.json"));
        // The earlier lines stay byte for byte; the new one is appended.
        Assert.StartsWith(fingerprintsBefore.TrimEnd()[..^1].TrimEnd(), fingerprints);
        Assert.EndsWith($",\n  \"stock-v4\": \"{expected}\"\n}}\n", fingerprints);
        Assert.Contains(log, l => l.Contains("stock-v3 → stock-v4", StringComparison.Ordinal));
        // Released now: a later draft doesn't overwrite it.
        Assert.Empty(folder.UnreleasedVersions(catalog));
        Assert.Equal("stock-v5", folder.NextVersion(catalog));
    }

    [Fact]
    public void Promote_to_an_older_release_is_a_rollback_and_promoting_twice_is_harmless()
    {
        var folder = fixture.Folder(DrafterAgent.Stock);
        var fingerprints = File.ReadAllText(fixture.AgentFile("stock", "fingerprints.json"));

        Promoter.Promote(folder, "stock-v2");
        Promoter.Promote(folder, "stock-v2");

        Assert.Equal("stock-v2", folder.Load().Default);
        Assert.Equal(fingerprints, File.ReadAllText(fixture.AgentFile("stock", "fingerprints.json")));
    }

    [Fact]
    public void A_released_version_edited_in_place_is_refused()
    {
        var folder = fixture.Folder(DrafterAgent.Stock);
        File.AppendAllText(fixture.AgentFile("stock", "stock-v2.md"), "Edited.\n");

        var error = Assert.Throws<DrafterException>(() => Promoter.Promote(folder, "stock-v2"));

        Assert.Contains("never edited", error.Message);
        Assert.Equal("stock-v3", JsonNode.Parse(File.ReadAllText(fixture.AgentFile("stock", "prompts.json")))!["default"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_command_promotes_and_an_unknown_version_exits_with_2()
    {
        StockWithV4();
        Task<int> Run(string version) => DrafterCli.RunAsync(
            ["promote", "--agent", "stock", "--version", version, "--prompts", fixture.Prompts],
            TextWriter.Null, TextWriter.Null, () => throw new InvalidOperationException("promote needs no model"), fixture.Root, CancellationToken.None);

        Assert.Equal(DrafterExit.Usage, await Run("stock-v9"));
        Assert.Equal(DrafterExit.Ok, await Run("stock-v4"));
        Assert.Equal("stock-v4", fixture.Folder(DrafterAgent.Stock).Load().Default);
    }
}
