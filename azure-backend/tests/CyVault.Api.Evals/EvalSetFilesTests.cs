using System.Text.Json;

namespace CyVault.Api.Evals;

/// <summary>
/// Every eval set file in /evals, with no model: each loads, its case ids are unique (within the file and
/// across sets, so a results line names one case), each set writes its own results file, and the golden
/// totals match the seeded balances.
/// </summary>
public sealed class EvalSetFilesTests
{
    /// <summary>Every set the runners know: its name (and results file), its file, and its case ids.</summary>
    private static IEnumerable<(string Kind, string FileName, IReadOnlyCollection<string> Ids)> Sets() =>
        EvalSet.All.Select(s => (s.Kind, s.FileName, (IReadOnlyCollection<string>)s.Cases.Keys.ToList()))
            .Concat(StockEvalSet.All.Select(s => (s.Kind, s.FileName, (IReadOnlyCollection<string>)s.Cases.Keys.ToList())))
            .Append((RoutingEvalSet.Kind, $"{RoutingEvalSet.Kind}.json", RoutingEvalSet.Routing.Cases.Keys.ToList()));

    [Fact]
    public void Every_set_file_loads_with_cases()
    {
        Assert.All(Sets(), set => Assert.NotEmpty(set.Ids));
    }

    [Fact]
    public void Every_case_file_in_the_evals_folder_belongs_to_a_set()
    {
        var known = Sets().Select(s => s.FileName).Append("stock.seed.json").ToHashSet();
        var files = Directory.GetFiles(EvalSet.EvalsFolder(), "*.json").Select(Path.GetFileName).ToList();

        Assert.DoesNotContain(files, f => !known.Contains(f!));
    }

    [Fact]
    public void Case_ids_are_unique_in_each_file_and_across_sets()
    {
        // Read the raw files: loading into a dictionary would hide a duplicate behind an exception.
        var all = new List<string>();
        foreach (var (_, fileName, _) in Sets())
        {
            using var file = JsonDocument.Parse(File.ReadAllText(Path.Combine(EvalSet.EvalsFolder(), fileName)));
            var ids = file.RootElement.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("id").GetString()!).ToList();
            Assert.True(ids.Count == ids.Distinct().Count(), $"{fileName} repeats ids: {string.Join(", ", ids.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key))}");
            all.AddRange(ids);
        }
        var repeated = all.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(repeated.Count == 0, "ids in more than one set: " + string.Join(", ", repeated));
    }

    [Fact]
    public void Each_set_has_its_own_results_file_named_after_it()
    {
        var kinds = Sets().Select(s => s.Kind).ToList();

        Assert.Equal(kinds.Count, kinds.Distinct().Count());
        Assert.Equal(
            ["accounts-golden", "accounts-safety", "e2e-golden", "e2e-safety", "stock-golden", "stock-safety", "e2e-stock", "routing"],
            kinds);
    }

    [Fact]
    public void Agent_sets_ask_the_agent_and_e2e_sets_ask_the_lead()
    {
        Assert.All(EvalSet.All, s => Assert.Equal(s.Kind.StartsWith("e2e-", StringComparison.Ordinal), s.ThroughLead));
        Assert.All(StockEvalSet.All, s => Assert.Equal(s.Kind.StartsWith("e2e-", StringComparison.Ordinal), s.ThroughLead));
    }

    [Fact]
    public void The_e2e_sets_share_the_stock_seeds_date()
    {
        // The lead runs over both seeds at once, so the balance sets' "today" is the stock seed's.
        Assert.Equal(StockSeed.Shared.Today, EvalSet.Golden.Today);
        Assert.Equal(StockSeed.Shared.Today, EvalSet.Safety.Today);
    }

    [Fact]
    public void Every_golden_total_is_the_sum_of_its_seeded_ids()
    {
        foreach (var set in EvalSet.All.Where(s => s.IsGolden))
        {
            var byId = set.Balances.Where(b => b.Oid == set.User).ToDictionary(b => b.Id);
            foreach (var evalCase in set.Cases.Values)
            {
                if (evalCase.Expected is not { SumIds: { } ids, Totals: { } totals }) continue;
                Assert.All(ids, id => Assert.True(byId.ContainsKey(id), $"{set.Kind}/{evalCase.Id}: {id} isn't seeded"));
                foreach (var total in totals)
                {
                    var rows = ids.Select(id => byId[id]).Where(b => b.Currency == total.Currency).ToList();
                    var spent = rows.Where(b => b.Type is "Purchase" or "Transfer").Sum(b => b.Amount);
                    var received = rows.Where(b => b.Type is "Income" or "Receive").Sum(b => b.Amount);
                    Assert.True(
                        (total.Spent, total.Received, total.Count) == (spent, received, rows.Count),
                        $"{set.Kind}/{evalCase.Id}: expects {total.Spent}/{total.Received}/{total.Count} {total.Currency}, the seed gives {spent}/{received}/{rows.Count}");
                }
            }
        }
    }
}
