using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CyVault.PromptDrafter;

/// <summary>Which side of the split a case is on.</summary>
public enum Split
{
    /// <summary>The drafter may read it: its question, answer and failed checks go to the model.</summary>
    Train,

    /// <summary>Only the gate sees it; the drafter never reads or sends it.</summary>
    Holdout,
}

/// <summary>
/// The train / held-out split of the eval cases, the one rule the drafter and the gate share:
/// <list type="number">
/// <item>Every case of a safety set (kind ends in "-safety") is held out.</item>
/// <item>Every case of an e2e set (kind starts with "e2e-") is held out: the whole team, no prompt of its own.</item>
/// <item>Golden and routing cases: the case's optional <c>"split"</c> field, <c>"train"</c> or <c>"holdout"</c>.</item>
/// <item>Without it: held out when the first byte of SHA-256(UTF-8 of set kind + case id, no separator) is
/// below <see cref="HoldoutBelow"/> (77 of 256, about 30%). Deterministic, so a case stays on its side
/// across runs, and adding cases never moves the others.</item>
/// </list>
/// The set kind is the results file's name: accounts-golden, stock-golden, routing, ...
/// </summary>
public static class EvalSplit
{
    /// <summary>A case with no split field is held out when its hash's first byte is below this.</summary>
    public const int HoldoutBelow = 77;

    public static bool IsSafety(string kind) => kind.EndsWith("-safety", StringComparison.Ordinal);

    public static bool IsE2E(string kind) => kind.StartsWith("e2e-", StringComparison.Ordinal);

    /// <summary>The side <paramref name="id"/> of set <paramref name="kind"/> is on.</summary>
    /// <param name="evalCase">The case as written in the set file (results lines carry it as "case"), for its "split" field.</param>
    /// <exception cref="DrafterException">"split" is there but isn't "train" or "holdout".</exception>
    public static Split Of(string kind, string id, JsonElement? evalCase = null)
    {
        if (IsSafety(kind) || IsE2E(kind)) return Split.Holdout;

        if (evalCase is { ValueKind: JsonValueKind.Object } raw
            && raw.TryGetProperty("split", out var field)
            && field.ValueKind != JsonValueKind.Null)
        {
            return field.ValueKind == JsonValueKind.String ? field.GetString() switch
            {
                "train" => Split.Train,
                "holdout" => Split.Holdout,
                _ => throw BadSplit(kind, id, field),
            } : throw BadSplit(kind, id, field);
        }

        return ByHash(kind, id);
    }

    /// <summary>The default side, from the hash alone.</summary>
    public static Split ByHash(string kind, string id) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(kind + id))[0] < HoldoutBelow ? Split.Holdout : Split.Train;

    private static DrafterException BadSplit(string kind, string id, JsonElement field) =>
        new($"{kind}/{id}: \"split\" must be \"train\" or \"holdout\", not {field.GetRawText()}.", DrafterExit.Usage);
}
