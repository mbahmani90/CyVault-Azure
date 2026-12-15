using System.Text.Json;
using CyVault.Api.Assistant;
using CyVault.Api.Assistant.Agents;
using OpenAI.Chat;

namespace CyVault.Api.Tests.Assistant;

public sealed class PromptCatalogTests
{
    public static TheoryData<string> Agents => ["lead", "accounts", "stock"];

    private static IReadOnlyDictionary<string, IReadOnlyList<ChatTool>> ToolSetsFor(string agent) => agent switch
    {
        "lead" => AssistantPrompts.ToolSets,
        "accounts" => AccountsAgentPrompts.ToolSets,
        "stock" => StockAgentPrompts.ToolSets,
        _ => throw new ArgumentOutOfRangeException(nameof(agent)),
    };

    private static IReadOnlyDictionary<string, AssistantPrompt> LoadedFor(string agent) => agent switch
    {
        "lead" => AssistantPrompts.All,
        "accounts" => AccountsAgentPrompts.All,
        "stock" => StockAgentPrompts.All,
        _ => throw new ArgumentOutOfRangeException(nameof(agent)),
    };

    [Theory]
    [MemberData(nameof(Agents))]
    public void Every_listed_version_has_a_file_and_a_known_tool_set(string agent)
    {
        var files = PromptCatalog.EmbeddedFileNames(agent);
        Assert.Contains(PromptCatalog.ManifestFile, files);

        var catalog = PromptCatalog.LoadEmbedded(agent, ToolSetsFor(agent));
        Assert.NotEmpty(catalog.All);
        Assert.All(catalog.All, e =>
        {
            Assert.Contains(e.Key + ".md", files);
            Assert.False(string.IsNullOrWhiteSpace(e.Value.Instructions));
            Assert.Contains("{0}", e.Value.Instructions);
            Assert.Contains(e.Value.Tools, ToolSetsFor(agent).Values);
        });

        // The prompts class serves exactly what the files hold.
        Assert.Equal(catalog.All.Keys.Order(), LoadedFor(agent).Keys.Order());
    }

    [Theory]
    [MemberData(nameof(Agents))]
    public void The_default_and_every_override_are_listed_versions(string agent)
    {
        var catalog = PromptCatalog.LoadEmbedded(agent, ToolSetsFor(agent));

        Assert.Contains(catalog.Default, catalog.All.Keys);
        Assert.All(catalog.Overrides.Values, version => Assert.Contains(version, catalog.All.Keys));
    }

    [Theory]
    [MemberData(nameof(Agents))]
    public void Every_md_file_is_listed_in_the_manifest(string agent)
    {
        var catalog = PromptCatalog.LoadEmbedded(agent, ToolSetsFor(agent));
        var mdFiles = PromptCatalog.EmbeddedFileNames(agent).Where(f => f.EndsWith(".md", StringComparison.OrdinalIgnoreCase));

        Assert.All(mdFiles, file => Assert.Contains(file[..^3], catalog.All.Keys));
    }

    [Theory]
    [MemberData(nameof(Agents))]
    public void Every_tool_set_key_resolves_to_tools(string agent)
    {
        var manifest = ManifestOf(agent);
        foreach (var entry in manifest.GetProperty("versions").EnumerateArray())
        {
            var key = entry.GetProperty("tools").GetString()!;
            Assert.True(ToolSetsFor(agent).TryGetValue(key, out var tools), $"{agent}: unknown tool set {key}");
            Assert.NotEmpty(tools!);
        }
    }

    [Fact]
    public void A_final_line_break_and_crlf_are_not_part_of_the_text()
    {
        var catalog = Parse(Manifest(), new() { ["t-v1.md"] = "line one\r\nline two\r\n" });

        Assert.Equal("line one\nline two", catalog.All["t-v1"].Instructions);
    }

    [Fact]
    public void A_valid_manifest_gives_versions_default_and_case_insensitive_overrides()
    {
        var catalog = Parse(
            Manifest(overrides: """{ "Model-A": "t-v1" }""", extraVersion: true),
            new() { ["t-v1.md"] = "one {0}", ["t-v2.md"] = "two {0}" });

        Assert.Equal(["t-v1", "t-v2"], catalog.All.Keys);
        Assert.Equal("t-v1", catalog.Default);
        Assert.Equal("t-v1", catalog.Overrides["model-a"]);
        Assert.Same(TestTools, catalog.All["t-v2"].Tools);
    }

    [Fact]
    public void An_unknown_tool_set_throws() =>
        AssertFails("unknown tool set \"nope\"",
            Manifest(tools: "nope"), new() { ["t-v1.md"] = "text" });

    [Fact]
    public void A_missing_file_throws() =>
        AssertFails("has no file t-v1.md", Manifest(), new());

    [Fact]
    public void An_empty_file_throws() =>
        AssertFails("t-v1.md is empty", Manifest(), new() { ["t-v1.md"] = " \r\n" });

    [Fact]
    public void A_duplicate_version_throws() =>
        AssertFails("\"t-v1\" is listed twice",
            """{ "default": "t-v1", "versions": [ { "version": "t-v1", "tools": "t" }, { "version": "t-v1", "tools": "t" } ] }""",
            new() { ["t-v1.md"] = "text" });

    [Fact]
    public void A_default_that_is_not_listed_throws() =>
        AssertFails("default \"t-v9\" isn't a listed version",
            Manifest(defaultVersion: "t-v9"), new() { ["t-v1.md"] = "text" });

    [Fact]
    public void A_missing_default_throws() =>
        AssertFails("needs a non-empty \"default\"",
            """{ "versions": [ { "version": "t-v1", "tools": "t" } ] }""", new() { ["t-v1.md"] = "text" });

    [Fact]
    public void An_override_naming_an_unknown_version_throws() =>
        AssertFails("override for model \"m\" names unknown version \"t-v9\"",
            Manifest(overrides: """{ "m": "t-v9" }"""), new() { ["t-v1.md"] = "text" });

    [Fact]
    public void An_unlisted_md_file_throws() =>
        AssertFails("t-v2.md not listed",
            Manifest(), new() { ["t-v1.md"] = "text", ["t-v2.md"] = "draft" });

    [Fact]
    public void A_version_name_that_is_not_a_plain_file_name_throws() =>
        AssertFails("may only use letters",
            """{ "default": "../x", "versions": [ { "version": "../x", "tools": "t" } ] }""", new());

    [Fact]
    public void Invalid_json_throws() =>
        AssertFails("isn't valid JSON", "{ not json", new());

    private static readonly IReadOnlyList<ChatTool> TestTools = AssistantTools.All;

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<ChatTool>> TestToolSets =
        new Dictionary<string, IReadOnlyList<ChatTool>> { ["t"] = TestTools };

    private static string Manifest(
        string defaultVersion = "t-v1", string tools = "t", string overrides = "{}", bool extraVersion = false) =>
        $$"""
        {
          "default": "{{defaultVersion}}",
          "overrides": {{overrides}},
          "versions": [
            { "version": "t-v1", "tools": "{{tools}}" }{{(extraVersion ? """, { "version": "t-v2", "tools": "t" }""" : "")}}
          ]
        }
        """;

    private static PromptCatalog Parse(string manifest, Dictionary<string, string> files) =>
        PromptCatalog.Parse(
            "test", manifest, files.Keys.Append(PromptCatalog.ManifestFile),
            name => files.TryGetValue(name, out var text) ? text : null, TestToolSets);

    private static void AssertFails(string expected, string manifest, Dictionary<string, string> files)
    {
        var error = Assert.Throws<InvalidOperationException>(() => Parse(manifest, files));
        Assert.Contains("Prompt catalog \"test\"", error.Message);
        Assert.Contains(expected, error.Message);
    }

    private static JsonElement ManifestOf(string agent)
    {
        using var stream = typeof(PromptCatalog).Assembly.GetManifestResourceStream(
            typeof(PromptCatalog).Assembly.GetManifestResourceNames()
                .Single(n => n.Replace('\\', '/') == $"{PromptCatalog.ResourcePrefix}{agent}/{PromptCatalog.ManifestFile}"))!;
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }
}
