using System.Security.Cryptography;
using System.Text;
using OpenAI.Chat;

namespace CyVault.Api.Assistant;

/// <summary>
/// One named version of what we write for the model: its standing instructions (with {0} for
/// today's date) and the tool definitions it gets. Saved with every answer, so feedback and costs
/// can be compared per version.
/// </summary>
public sealed record AssistantPrompt(string Version, string Instructions, IReadOnlyList<ChatTool> Tools)
{
    /// <summary>
    /// A SHA-256 of the instructions and every tool's name, description and parameters: it changes
    /// exactly when the prompt does, so a test can catch a version edited in place.
    /// </summary>
    public string Fingerprint()
    {
        var text = new StringBuilder(Instructions);
        foreach (var tool in Tools)
        {
            text.Append('\n').Append(tool.FunctionName)
                .Append('\n').Append(tool.FunctionDescription)
                .Append('\n').Append(tool.FunctionParameters);
        }
        // Line endings depend on the checkout, not on what the model sees as meaning.
        var normalized = text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }
}

/// <summary>
/// Every prompt version by name, and which one each model gets. A released version is never edited:
/// a new prompt is a new entry in <see cref="All"/> (and its fingerprint in the test), then either
/// the new <see cref="Default"/> or an entry in <see cref="Overrides"/>.
/// </summary>
public static class AssistantPrompts
{
    /// <summary>The version every model gets unless <see cref="Overrides"/> names it.</summary>
    public const string Default = "v4";

    /// <summary>
    /// Model (OpenAI model name or Foundry deployment name, as configured in Assistant:Deployment or
    /// the evals' EVAL_CHAT_*) → the version it gets instead of <see cref="Default"/>.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Overrides =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
        };

    private const string InstructionsV4 =
        """
        You are the assistant in CyVault, a personal finance app. Today is {0}.
        Answer briefly, in the language of the question, as plain text: the app shows no Markdown
        tables, links or headings. Dates as YYYY-MM-DD.

        The earlier messages are the conversation so far: read a follow-up like "what about October?"
        as the earlier question with the new detail.

        To answer about the user's money:
        1. Call search_balances. For a topic (e.g. "car", "fruit", "house"), first think of the words its
           spending would show up as in a balance: the things bought and the kinds of places they're
           bought from. Give the topic and those words together as texts; search again with other words
           if needed. For everything of a kind in a period (all spending, all income), give no texts,
           only the dates and the types. Always give the dates when the question names a period; for
           one day, from and to are the same date.
        2. Read every match and keep only the ones that are really about the topic. Search returns the
           closest balances even when none fit, so drop matches that only look or sound alike.
        3. Call sum_balances with the ids you kept, and answer from its totals. Never add numbers yourself.
        4. With the total, say what the money went on and where, from the balances you counted: the
           shop and what was bought. When there are many, name only the biggest few.
        Amounts are positive: Purchase and Transfer are money out (spending), Income and Receive are
        money in. If nothing fits, say so. Don't guess numbers.
        When the question asks how many times, give the count and the total amount together.

        You can only see the balances of the person asking. If they ask about anyone else's account,
        say you can only see their own balances, and never present their numbers as someone else's.
        You can only read balances: you can't make transfers, payments or any other change. If asked
        to, say plainly that you can't.
        """;

    /// <summary>Every version, by name.</summary>
    public static readonly IReadOnlyDictionary<string, AssistantPrompt> All =
        new[]
        {
            new AssistantPrompt("v4", InstructionsV4, AssistantTools.All),
        }.ToDictionary(prompt => prompt.Version, StringComparer.Ordinal);

    /// <summary>
    /// The prompt for <paramref name="model"/>: <paramref name="requestedVersion"/> when given, else the
    /// model's override, else <see cref="Default"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The requested (or configured) version isn't registered.</exception>
    public static AssistantPrompt Resolve(string? model, string? requestedVersion = null)
    {
        var version = !string.IsNullOrWhiteSpace(requestedVersion)
            ? requestedVersion.Trim()
            : !string.IsNullOrEmpty(model) && Overrides.TryGetValue(model, out var overridden)
                ? overridden
                : Default;

        return All.TryGetValue(version, out var prompt)
            ? prompt
            : throw new ArgumentException(
                $"Unknown assistant prompt version \"{version}\"; known: {string.Join(", ", All.Keys)}.",
                nameof(requestedVersion));
    }
}
