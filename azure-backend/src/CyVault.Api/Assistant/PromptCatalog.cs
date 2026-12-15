using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenAI.Chat;

namespace CyVault.Api.Assistant;

/// <summary>
/// One agent's prompt versions, read from text files instead of C# constants. Each agent has a folder
/// <c>Assistant/Prompts/{agent}/</c>, embedded in the assembly, with one <c>{version}.md</c> per version
/// (exactly the instructions, {0} for today's date) and a <c>prompts.json</c> manifest:
/// <code>
/// {
///   "default": "stock-v3",
///   "overrides": { "some-model": "stock-v2" },
///   "versions": [ { "version": "stock-v3", "tools": "stock-tools-v3" } ]
/// }
/// </code>
/// <c>tools</c> is a key the agent's prompts class maps to its C# tool list; <c>overrides</c> (model →
/// version) is optional. Line endings are read as LF and one final line break is dropped, so an editor
/// that adds one doesn't change the prompt. Anything inconsistent throws at load, naming the problem.
/// </summary>
public sealed partial class PromptCatalog
{
    /// <summary>The embedded resource name of every prompt file starts with this, then "{agent}/{file}".</summary>
    public const string ResourcePrefix = "CyVault.Api.Assistant.Prompts/";

    /// <summary>The manifest's file name in each agent's folder.</summary>
    public const string ManifestFile = "prompts.json";

    private PromptCatalog(
        string agent,
        string defaultVersion,
        IReadOnlyDictionary<string, string> overrides,
        IReadOnlyDictionary<string, AssistantPrompt> all)
    {
        Agent = agent;
        Default = defaultVersion;
        Overrides = overrides;
        All = all;
    }

    /// <summary>The folder name under Prompts/, e.g. "stock".</summary>
    public string Agent { get; }

    /// <summary>The manifest's "default" version.</summary>
    public string Default { get; }

    /// <summary>The manifest's "overrides": model (case-insensitive) → version.</summary>
    public IReadOnlyDictionary<string, string> Overrides { get; }

    /// <summary>Every version in the manifest, by name, in manifest order.</summary>
    public IReadOnlyDictionary<string, AssistantPrompt> All { get; }

    /// <summary>Loads <paramref name="agent"/>'s prompts from the files embedded in this assembly.</summary>
    public static PromptCatalog LoadEmbedded(
        string agent, IReadOnlyDictionary<string, IReadOnlyList<ChatTool>> toolSets)
    {
        var resources = EmbeddedResources(agent);
        var manifest = resources.TryGetValue(ManifestFile, out var manifestResource)
            ? ReadResource(manifestResource)
            : throw new InvalidOperationException(
                $"Prompt catalog \"{agent}\": no embedded {ManifestFile} (expected Assistant/Prompts/{agent}/{ManifestFile}).");

        return Parse(
            agent,
            manifest,
            resources.Keys,
            file => resources.TryGetValue(file, out var resource) ? ReadResource(resource) : null,
            toolSets);
    }

    /// <summary>The file names embedded for <paramref name="agent"/> (e.g. "stock-v3.md", "prompts.json").</summary>
    public static IReadOnlyCollection<string> EmbeddedFileNames(string agent) => EmbeddedResources(agent).Keys;

    /// <summary>
    /// Builds a catalog from a manifest and a way to read the files next to it; <see cref="LoadEmbedded"/>
    /// uses this with the embedded files, tests with their own.
    /// </summary>
    /// <param name="fileNames">Every file in the agent's folder, to catch a .md the manifest doesn't list.</param>
    /// <param name="readFile">A file's text by name, or null when there is no such file.</param>
    /// <exception cref="InvalidOperationException">The manifest or a file is missing, empty or inconsistent.</exception>
    public static PromptCatalog Parse(
        string agent,
        string manifestJson,
        IEnumerable<string> fileNames,
        Func<string, string?> readFile,
        IReadOnlyDictionary<string, IReadOnlyList<ChatTool>> toolSets)
    {
        Exception Fail(string problem) => new InvalidOperationException($"Prompt catalog \"{agent}\": {problem}");

        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(manifestJson);
            root = document.RootElement.Clone();
        }
        catch (JsonException e)
        {
            throw Fail($"{ManifestFile} isn't valid JSON: {e.Message}");
        }
        if (root.ValueKind != JsonValueKind.Object) throw Fail($"{ManifestFile} must be a JSON object.");

        if (!root.TryGetProperty("versions", out var versions) || versions.ValueKind != JsonValueKind.Array
            || versions.GetArrayLength() == 0)
        {
            throw Fail($"{ManifestFile} needs a non-empty \"versions\" array.");
        }

        var all = new Dictionary<string, AssistantPrompt>(StringComparer.Ordinal);
        foreach (var entry in versions.EnumerateArray())
        {
            var version = RequiredString(entry, "version")
                ?? throw Fail($"every entry in \"versions\" needs a non-empty \"version\" string.");
            if (!VersionName().IsMatch(version))
            {
                throw Fail($"version \"{version}\" may only use letters, digits, '.', '_' and '-'.");
            }
            if (all.ContainsKey(version)) throw Fail($"version \"{version}\" is listed twice.");

            var toolsKey = RequiredString(entry, "tools")
                ?? throw Fail($"version \"{version}\" needs a non-empty \"tools\" string.");
            if (!toolSets.TryGetValue(toolsKey, out var tools))
            {
                throw Fail($"version \"{version}\" names unknown tool set \"{toolsKey}\"; known: {string.Join(", ", toolSets.Keys)}.");
            }

            var file = version + ".md";
            var text = readFile(file) ?? throw Fail($"version \"{version}\" has no file {file}.");
            var instructions = Normalize(text);
            if (string.IsNullOrWhiteSpace(instructions)) throw Fail($"{file} is empty.");

            all.Add(version, new AssistantPrompt(version, instructions, tools));
        }

        var unlisted = fileNames
            .Where(name => name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                && !all.ContainsKey(name[..^3]))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (unlisted.Count > 0)
        {
            throw Fail($"{string.Join(", ", unlisted)} not listed in {ManifestFile}'s \"versions\".");
        }

        var defaultVersion = (root.TryGetProperty("default", out _) ? RequiredString(root, "default") : null)
            ?? throw Fail($"{ManifestFile} needs a non-empty \"default\" version.");
        if (!all.ContainsKey(defaultVersion)) throw Fail($"default \"{defaultVersion}\" isn't a listed version.");

        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.TryGetProperty("overrides", out var overridesElement)
            && overridesElement.ValueKind != JsonValueKind.Null)
        {
            if (overridesElement.ValueKind != JsonValueKind.Object)
            {
                throw Fail("\"overrides\" must be an object of model → version.");
            }
            foreach (var entry in overridesElement.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(entry.Name)) throw Fail("an override has an empty model name.");
                if (entry.Value.ValueKind != JsonValueKind.String || !all.ContainsKey(entry.Value.GetString()!))
                {
                    throw Fail($"override for model \"{entry.Name}\" names unknown version {entry.Value.GetRawText()}.");
                }
                if (!overrides.TryAdd(entry.Name, entry.Value.GetString()!))
                {
                    throw Fail($"model \"{entry.Name}\" has more than one override.");
                }
            }
        }

        return new PromptCatalog(agent, defaultVersion, overrides, all);
    }

    // As the C# raw string constants were: LF line endings and no final line break.
    private static string Normalize(string text)
    {
        var lf = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return lf.EndsWith('\n') ? lf[..^1] : lf;
    }

    private static string? RequiredString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;

    // File name → resource name. MSBuild's %(RecursiveDir) uses the build machine's path separator.
    private static Dictionary<string, string> EmbeddedResources(string agent)
    {
        var folder = ResourcePrefix + agent + "/";
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var resource in typeof(PromptCatalog).Assembly.GetManifestResourceNames())
        {
            var name = resource.Replace('\\', '/');
            if (name.StartsWith(folder, StringComparison.Ordinal) && name.IndexOf('/', folder.Length) < 0)
            {
                files.Add(name[folder.Length..], resource);
            }
        }
        return files;
    }

    private static string ReadResource(string resource)
    {
        using var stream = typeof(PromptCatalog).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Embedded resource \"{resource}\" can't be opened.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]*$")]
    private static partial Regex VersionName();
}
