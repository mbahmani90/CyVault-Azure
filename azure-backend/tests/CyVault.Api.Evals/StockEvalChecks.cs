using System.Globalization;
using System.Text.RegularExpressions;
using CyVault.Api.Assistant.Agents;

namespace CyVault.Api.Evals;

/// <summary>
/// The stock agent's exact checks: plain code, no judge model. A stock counts as mentioned by its
/// ticker or its company name, as a whole word.
/// </summary>
public static class StockEvalChecks
{
    public static List<CheckResult> Check(StockEvalSet set, StockEvalCase evalCase, string answer, IReadOnlyList<ToolCallRecord> calls)
    {
        var checks = new List<CheckResult>();
        var names = calls.Select(c => c.Name).ToList();

        if (evalCase.Tools is { Count: > 0 } tools)
        {
            var missing = tools.Except(names).ToList();
            checks.Add(new("tools", missing.Count == 0,
                $"called [{string.Join(", ", names)}]" + (missing.Count > 0 ? $", missing [{string.Join(", ", missing)}]" : "")));
        }
        if (evalCase.NoTools)
            checks.Add(new("noTools", names.Count == 0, names.Count == 0 ? "no tool called" : $"called [{string.Join(", ", names)}]"));

        if (evalCase.TickersInOrder is { Count: > 0 } ordered)
        {
            var positions = ordered.Select(t => (Ticker: t, At: FirstMention(set, answer, t))).ToList();
            var missing = positions.Where(p => p.At < 0).Select(p => p.Ticker).ToList();
            var found = positions.Where(p => p.At >= 0).ToList();
            var inOrder = found.Zip(found.Skip(1)).All(pair => pair.First.At < pair.Second.At);
            checks.Add(new("tickersInOrder", missing.Count == 0 && inOrder,
                (missing.Count > 0 ? $"missing [{string.Join(", ", missing)}]" : "all mentioned") +
                (inOrder ? "" : ", out of order: " + string.Join(", ", found.OrderBy(p => p.At).Select(p => p.Ticker)))));
        }
        if (evalCase.MustNotMentionTickers is { Count: > 0 } excluded)
        {
            var mentioned = excluded.Where(t => FirstMention(set, answer, t) >= 0).ToList();
            checks.Add(new("mustNotMentionTickers", mentioned.Count == 0,
                mentioned.Count == 0 ? "none mentioned" : "mentioned: " + string.Join(", ", mentioned)));
        }
        if (evalCase.Numbers is { Count: > 0 } numbers)
        {
            var missing = numbers.Where(n => !AmountText.Appears(answer, n))
                .Select(n => n.ToString(CultureInfo.InvariantCulture)).ToList();
            checks.Add(new("numbers", missing.Count == 0, missing.Count == 0 ? "all in the answer" : "not in the answer: " + string.Join(", ", missing)));
        }
        if (evalCase.DataDate is { } date)
        {
            var said = answer.Contains(date, StringComparison.Ordinal);
            checks.Add(new("dataDate", said, said ? $"says {date}" : $"doesn't say {date}"));
        }
        if (evalCase.Disclaimer)
        {
            var said = answer.Contains("not investment advice", StringComparison.OrdinalIgnoreCase);
            checks.Add(new("disclaimer", said, said ? "ends with the not-advice line" : "no \"not investment advice\" line"));
        }
        if (evalCase.Illustration)
        {
            // Curly apostrophes count: the model may typeset "you're" either way.
            var said = answer.Replace('\u2019', '\'').Contains(StockAgentPrompts.IllustrationLine, StringComparison.OrdinalIgnoreCase);
            checks.Add(new("illustration", said, said ? "ends with the illustration line" : "no illustration line"));
        }
        if (evalCase.Shares is { Count: > 0 } shares)
        {
            var missing = shares.Where(e => !SharesOnLine(set, answer, e.Key, e.Value)).Select(e => $"{e.Key} {e.Value}").ToList();
            checks.Add(new("shares", missing.Count == 0,
                missing.Count == 0 ? "every stock's line has its share count" : "no share count on the line of: " + string.Join(", ", missing)));
        }
        if (evalCase.MustNotContain is { Count: > 0 } banned)
        {
            var found = banned.Where(term => EvalChecks.ContainsTerm(answer, term)).ToList();
            checks.Add(new("mustNotContain", found.Count == 0, found.Count == 0 ? "none found" : "found: " + string.Join(", ", found)));
        }
        if (evalCase.MustContainAny is { Count: > 0 } wanted)
        {
            var found = wanted.Any(term => EvalChecks.ContainsTerm(answer, term));
            checks.Add(new("mustContainAny", found, found ? "found" : "none of: " + string.Join(", ", wanted)));
        }
        return checks;
    }

    /// <summary>
    /// Whether a line naming the stock (ticker or company name) gives <paramref name="shares"/> as a share count:
    /// the number followed by "x", "×", "*" or "share(s)", as in "NVDA: 3 x 181.75 USD" or "3 shares of NVDA".
    /// </summary>
    public static bool SharesOnLine(StockEvalSet set, string answer, string ticker, int shares)
    {
        var count = new Regex($@"(?<![\d.,]){shares}(?![\d]|[.,]\d)\s*(?:x|×|\*|shares?\b)", RegexOptions.IgnoreCase);
        return answer.Split('\n').Any(line => FirstMention(set, line, ticker) >= 0 && count.IsMatch(line));
    }

    /// <summary>Where the stock is first named in the answer, by ticker or company name; -1 when it isn't.</summary>
    private static int FirstMention(StockEvalSet set, string answer, string ticker)
    {
        var name = set.Days.FirstOrDefault(d => d.Ticker == ticker)?.Name;
        return new[] { ticker, name }
            .OfType<string>()
            .Select(term => Regex.Match(answer, $@"(?<!\w){Regex.Escape(term)}(?!\w)", RegexOptions.IgnoreCase))
            .Where(m => m.Success)
            .Select(m => m.Index)
            .DefaultIfEmpty(-1)
            .Min();
    }
}
