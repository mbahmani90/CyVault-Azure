namespace CyVault.PromptDrafter;

/// <summary>
/// Makes a version the agent's default (after the gate passed, or back to an older one for a rollback):
/// sets "default" in prompts.json and adds the version's fingerprint to fingerprints.json, which the
/// fingerprint tests (AssistantUsageTests, AccountsAgentTests, StockAgentTests) check every version
/// against. From then on the version counts as released and is never edited.
/// </summary>
public static class Promoter
{
    /// <summary>Promotes <paramref name="version"/>; returns what it did, for the log.</summary>
    /// <exception cref="DrafterException">Unknown version, or a released version whose text changed.</exception>
    public static IReadOnlyList<string> Promote(PromptFolder folder, string version)
    {
        var catalog = folder.Load();
        if (!catalog.All.TryGetValue(version, out var prompt))
        {
            throw new DrafterException(
                $"{folder.Agent.Name} has no version \"{version}\"; known: {string.Join(", ", catalog.All.Keys)}.", DrafterExit.Usage);
        }

        var fingerprint = prompt.Fingerprint();
        var pinned = folder.Fingerprints().FirstOrDefault(e => e.Key == version).Value;
        if (pinned is not null && pinned != fingerprint)
        {
            throw new DrafterException(
                $"{version} was released with fingerprint {pinned} but its files now give {fingerprint}: a released version is never edited.",
                DrafterExit.Usage);
        }

        var done = new List<string>();
        if (pinned is null)
        {
            folder.AddFingerprint(version, fingerprint);
            done.Add($"Added {version}'s fingerprint {fingerprint} to {PromptFolder.FingerprintsFile}.");
        }
        if (catalog.Default != version)
        {
            folder.SetDefault(version);
            done.Add($"Default {catalog.Default} → {version}.");
        }
        else
        {
            done.Add($"{version} already is the default.");
        }

        var overridden = catalog.Overrides.Where(o => o.Value != version).Select(o => $"{o.Key} → {o.Value}").ToList();
        if (overridden.Count > 0) done.Add($"Note: these models keep their override: {string.Join(", ", overridden)}.");

        folder.Load();
        return done;
    }
}
