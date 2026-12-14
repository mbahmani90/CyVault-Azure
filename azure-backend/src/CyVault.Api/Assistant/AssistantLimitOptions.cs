using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace CyVault.Api.Assistant;

/// <summary>
/// How much one user may ask the assistant, from Assistant:Limits in the settings: questions per
/// minute and per UTC day, and total tokens (the lead and every sub-agent) per UTC day. 0 turns that
/// check off.
/// </summary>
public sealed record AssistantLimitOptions(int PerMinute, int PerDay, long TokensPerDay)
{
    public const int DefaultPerMinute = 10;
    public const int DefaultPerDay = 200;
    public const long DefaultTokensPerDay = 300_000;

    public static readonly AssistantLimitOptions Defaults = new(DefaultPerMinute, DefaultPerDay, DefaultTokensPerDay);

    /// <summary>No limits at all: no counters are read or written.</summary>
    public static readonly AssistantLimitOptions Off = new(0, 0, 0);

    /// <summary>Counts questions (per minute or per day).</summary>
    public bool CountsQuestions => PerMinute > 0 || PerDay > 0;

    /// <summary>The settings in <paramref name="config"/> (PerMinute, PerDay, TokensPerDay); each one missing is its default.</summary>
    public static AssistantLimitOptions From(IConfigurationSection config) => new(
        (int)Read(config, "PerMinute", DefaultPerMinute),
        (int)Read(config, "PerDay", DefaultPerDay),
        Read(config, "TokensPerDay", DefaultTokensPerDay));

    private static long Read(IConfigurationSection config, string key, long fallback)
    {
        var text = config[key];
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            (key != "TokensPerDay" && value > int.MaxValue))
            throw new InvalidOperationException($"{config.Path}:{key} must be a whole number of 0 or more (0 = no limit).");
        return value;
    }
}
