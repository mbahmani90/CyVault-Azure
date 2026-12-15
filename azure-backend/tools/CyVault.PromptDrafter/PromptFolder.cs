using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CyVault.Api.Assistant;

namespace CyVault.PromptDrafter;

/// <summary>
/// One agent's prompt folder in the source tree, <c>Assistant/Prompts/{agent}/</c>: the {version}.md
/// files, prompts.json (read with the app's own <see cref="PromptCatalog.Parse"/>) and fingerprints.json
/// (version → fingerprint of every released version, which the fingerprint tests check). Reads and
/// writes files only; the app picks changes up at its next build.
/// </summary>
public sealed partial class PromptFolder
{
    public const string FingerprintsFile = "fingerprints.json";

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public PromptFolder(string promptsRoot, DrafterAgent agent)
    {
        Agent = agent;
        Path = System.IO.Path.Combine(promptsRoot, agent.Name);
        if (!File.Exists(System.IO.Path.Combine(Path, PromptCatalog.ManifestFile)))
            throw new DrafterException($"No {PromptCatalog.ManifestFile} in {Path}.", DrafterExit.Usage);
    }

    public DrafterAgent Agent { get; }

    /// <summary>The agent's folder.</summary>
    public string Path { get; }

    private string ManifestPath => System.IO.Path.Combine(Path, PromptCatalog.ManifestFile);

    private string FingerprintsPath => System.IO.Path.Combine(Path, FingerprintsFile);

    /// <summary>The catalog as the files are now, checked as the app would check it at start-up.</summary>
    /// <exception cref="DrafterException">The manifest or a file is inconsistent.</exception>
    public PromptCatalog Load()
    {
        try
        {
            return PromptCatalog.Parse(
                Agent.Name,
                File.ReadAllText(ManifestPath),
                Directory.GetFiles(Path).Select(System.IO.Path.GetFileName).OfType<string>(),
                file => File.Exists(System.IO.Path.Combine(Path, file)) ? File.ReadAllText(System.IO.Path.Combine(Path, file)) : null,
                Agent.ToolSets);
        }
        catch (InvalidOperationException e)
        {
            throw new DrafterException(e.Message, DrafterExit.Usage);
        }
    }

    /// <summary>The released versions' fingerprints, in file order; empty when there's no file yet.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Fingerprints()
    {
        if (!File.Exists(FingerprintsPath)) return [];
        var node = JsonNode.Parse(File.ReadAllText(FingerprintsPath)) as JsonObject
            ?? throw new DrafterException($"{FingerprintsPath} must be a JSON object of version → fingerprint.", DrafterExit.Usage);
        return node.Select(e => new KeyValuePair<string, string>(
            e.Key,
            e.Value?.GetValueKind() == JsonValueKind.String
                ? e.Value.GetValue<string>()
                : throw new DrafterException($"{FingerprintsPath}: \"{e.Key}\" must be a string.", DrafterExit.Usage))).ToList();
    }

    /// <summary>
    /// Versions a draft may overwrite: listed in prompts.json but not the default, not an override and
    /// without a fingerprint in fingerprints.json, so never released or merged.
    /// </summary>
    public IReadOnlyList<string> UnreleasedVersions(PromptCatalog catalog)
    {
        var released = Fingerprints().Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
        return catalog.All.Keys
            .Where(v => v != catalog.Default && !catalog.Overrides.Values.Contains(v) && !released.Contains(v))
            .ToList();
    }

    /// <summary>
    /// The name for the next draft: the highest-numbered unreleased {agent}-vN when a previous attempt
    /// left one, else {agent}-v(N+1) after the highest number in the manifest.
    /// </summary>
    public string NextVersion(PromptCatalog catalog)
    {
        var unreleased = UnreleasedVersions(catalog).Where(v => Number(v) is not null).ToList();
        if (unreleased.Count > 0) return unreleased.MaxBy(v => Number(v)!.Value)!;
        var highest = catalog.All.Keys.Select(Number).Max() ?? 0;
        return $"{Agent.Name}-v{highest + 1}";
    }

    /// <summary>The N of "{agent}-vN", or null for a version not named that way.</summary>
    public int? Number(string version)
    {
        var match = NumberedVersion().Match(version);
        return match.Success && match.Groups["agent"].Value == Agent.Name
            && int.TryParse(match.Groups["n"].ValueSpan, out var n) ? n : null;
    }

    /// <summary>
    /// Writes {version}.md (LF, one final line break) and lists it in prompts.json with
    /// <paramref name="toolsKey"/>, leaving "default" and "overrides" as they are. An existing entry
    /// (an unreleased earlier attempt) gets the new text and tool set.
    /// </summary>
    public void WriteVersion(string version, string instructions, string toolsKey)
    {
        var text = instructions.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n') + "\n";
        File.WriteAllText(System.IO.Path.Combine(Path, version + ".md"), text, new UTF8Encoding(false));

        var manifest = ReadManifest();
        var versions = manifest["versions"] as JsonArray
            ?? throw new DrafterException($"{ManifestPath} has no \"versions\" array.", DrafterExit.Usage);
        var entry = versions.OfType<JsonObject>().FirstOrDefault(e => e["version"]?.GetValue<string>() == version);
        if (entry is null)
        {
            versions.Add(new JsonObject { ["version"] = version, ["tools"] = toolsKey });
        }
        else
        {
            entry["tools"] = toolsKey;
        }
        WriteManifest(manifest);
    }

    /// <summary>Sets prompts.json's "default", keeping everything else.</summary>
    public void SetDefault(string version)
    {
        var manifest = ReadManifest();
        manifest["default"] = version;
        WriteManifest(manifest);
    }

    /// <summary>Adds (or keeps) <paramref name="version"/>'s fingerprint in fingerprints.json, after the others.</summary>
    public void AddFingerprint(string version, string fingerprint)
    {
        var entries = Fingerprints().ToList();
        if (entries.Any(e => e.Key == version)) return;
        entries.Add(new(version, fingerprint));
        var lines = entries.Select(e => $"  {JsonSerializer.Serialize(e.Key, Compact)}: {JsonSerializer.Serialize(e.Value, Compact)}");
        File.WriteAllText(FingerprintsPath, "{\n" + string.Join(",\n", lines) + "\n}\n", new UTF8Encoding(false));
    }

    private JsonObject ReadManifest() =>
        JsonNode.Parse(File.ReadAllText(ManifestPath)) as JsonObject
        ?? throw new DrafterException($"{ManifestPath} must be a JSON object.", DrafterExit.Usage);

    // In the files' own style: one property per line, one version entry per line.
    private void WriteManifest(JsonObject manifest)
    {
        var text = new StringBuilder("{\n");
        var properties = manifest.ToList();
        for (var i = 0; i < properties.Count; i++)
        {
            var (name, value) = (properties[i].Key, properties[i].Value);
            text.Append("  ").Append(JsonSerializer.Serialize(name, Compact)).Append(": ");
            if (value is JsonArray array && array.Count > 0)
            {
                text.Append("[\n");
                text.AppendJoin(",\n", array.Select(item => "    " + Inline(item)));
                text.Append("\n  ]");
            }
            else
            {
                text.Append(Inline(value));
            }
            text.Append(i < properties.Count - 1 ? ",\n" : "\n");
        }
        text.Append("}\n");
        File.WriteAllText(ManifestPath, text.ToString(), new UTF8Encoding(false));
    }

    private static string Inline(JsonNode? node) => node switch
    {
        JsonObject o when o.Count == 0 => "{}",
        JsonObject o => "{ " + string.Join(", ", o.Select(e => JsonSerializer.Serialize(e.Key, Compact) + ": " + Inline(e.Value))) + " }",
        JsonArray a when a.Count == 0 => "[]",
        JsonArray a => "[" + string.Join(", ", a.Select(Inline)) + "]",
        null => "null",
        _ => node.ToJsonString(Compact),
    };

    [GeneratedRegex(@"^(?<agent>[A-Za-z0-9_.]+)-v(?<n>\d+)$")]
    private static partial Regex NumberedVersion();
}
