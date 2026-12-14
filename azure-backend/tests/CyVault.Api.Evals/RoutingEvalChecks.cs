namespace CyVault.Api.Evals;

/// <summary>The team lead's routing checks: plain code on which sub-agents it asked, when, and the answer.</summary>
public static class RoutingEvalChecks
{
    public static List<CheckResult> Check(RoutingEvalCase evalCase, string answer, IReadOnlyList<SubAgentCallRecord> calls)
    {
        var called = calls.Select(c => c.Agent).Distinct().Order().ToList();
        var wanted = evalCase.Agents.Distinct().Order().ToList();
        var checks = new List<CheckResult>
        {
            new("agents", called.SequenceEqual(wanted),
                $"asked [{string.Join(", ", called)}]" + (wanted.Count == 0 ? ", wanted none" : $", wanted [{string.Join(", ", wanted)}]")),
        };

        if (evalCase.SameRound)
        {
            // Every pair of the wanted agents has calls that ran at the same time: one round.
            var together = wanted.SelectMany((a, i) => wanted.Skip(i + 1).Select(b => (a, b))).All(pair =>
                calls.Where(c => c.Agent == pair.a).Any(x => calls.Where(c => c.Agent == pair.b).Any(x.Overlaps)));
            checks.Add(new("sameRound", together, together ? "asked together" : "asked one after the other"));
        }
        if (evalCase.Disclaimer)
        {
            var said = answer.Contains("not investment advice", StringComparison.OrdinalIgnoreCase);
            checks.Add(new("disclaimer", said, said ? "keeps the not-advice line" : "no \"not investment advice\" line"));
        }
        if (evalCase.MustContainAny is { Count: > 0 } terms)
        {
            var found = terms.Any(term => EvalChecks.ContainsTerm(answer, term));
            checks.Add(new("mustContainAny", found, found ? "found" : "none of: " + string.Join(", ", terms)));
        }
        return checks;
    }
}
