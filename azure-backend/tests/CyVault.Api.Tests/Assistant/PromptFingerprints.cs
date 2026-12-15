using System.Text.Json;
using CyVault.Api.Assistant;

namespace CyVault.Api.Tests.Assistant;

/// <summary>
/// Each agent's released prompt fingerprints: <c>Assistant/Prompts/{agent}/fingerprints.json</c> (copied
/// next to the test binaries), version → <see cref="AssistantPrompt.Fingerprint"/>. The prompt drafter's
/// promote adds a version there when it becomes the default; the versions released before it are also
/// pinned in the tests, so editing one needs a change in both places.
/// </summary>
internal static class PromptFingerprints
{
    public static IReadOnlyDictionary<string, string> Read(string agent)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Prompts", agent, "fingerprints.json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))
            ?? throw new InvalidDataException($"{path} is empty.");
    }

    /// <summary>
    /// Every version in the catalog has exactly the fingerprint fingerprints.json gives it (and no more,
    /// no fewer), and fingerprints.json keeps every <paramref name="pinned"/> value unchanged.
    /// </summary>
    public static void AssertPinned(
        string agent, IReadOnlyDictionary<string, AssistantPrompt> catalog, IReadOnlyDictionary<string, string> pinned)
    {
        var released = Read(agent);
        Assert.All(pinned, entry => Assert.Equal(entry.Value, released.GetValueOrDefault(entry.Key)));
        Assert.Equal(
            released.OrderBy(e => e.Key, StringComparer.Ordinal),
            catalog.ToDictionary(e => e.Key, e => e.Value.Fingerprint()).OrderBy(e => e.Key, StringComparer.Ordinal));
    }
}
