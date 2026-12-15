using System.Text.Json;
using CyVault.PromptDrafter;

namespace CyVault.Api.Tests.PromptDrafter;

public sealed class EvalSplitTests
{
    private static JsonElement Case(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Theory]
    [InlineData("accounts-safety")]
    [InlineData("stock-safety")]
    [InlineData("e2e-safety")]
    [InlineData("e2e-golden")]
    [InlineData("e2e-stock")]
    public void Safety_and_e2e_cases_are_always_held_out_even_when_marked_train(string kind)
    {
        Assert.Equal(Split.Holdout, EvalSplit.Of(kind, "x1", Case("""{ "id": "x1", "split": "train" }""")));
        Assert.Equal(Split.Holdout, EvalSplit.Of(kind, "x1"));
    }

    [Fact]
    public void The_split_field_wins_over_the_hash()
    {
        // k01's hash puts it in held-out, g01's in train.
        Assert.Equal(Split.Train, EvalSplit.Of("stock-golden", "k01", Case("""{ "id": "k01", "split": "train" }""")));
        Assert.Equal(Split.Holdout, EvalSplit.Of("accounts-golden", "g01", Case("""{ "id": "g01", "split": "holdout" }""")));
    }

    [Theory]
    [InlineData("""{ "id": "g01", "split": "test" }""")]
    [InlineData("""{ "id": "g01", "split": 1 }""")]
    [InlineData("""{ "id": "g01", "split": "Train" }""")]
    public void A_bad_split_value_is_an_error(string json)
    {
        var error = Assert.Throws<DrafterException>(() => EvalSplit.Of("accounts-golden", "g01", Case(json)));

        Assert.Contains("accounts-golden/g01", error.Message);
        Assert.Equal(DrafterExit.Usage, error.ExitCode);
    }

    [Theory]
    // First byte of SHA-256("stock-golden" + "k01") is 43, of "routing" + "r05" 76: held out (< 77).
    [InlineData("stock-golden", "k01", Split.Holdout)]
    [InlineData("routing", "r05", Split.Holdout)]
    // 148, 210, 95: train.
    [InlineData("accounts-golden", "g01", Split.Train)]
    [InlineData("routing", "r01", Split.Train)]
    [InlineData("routing", "r02", Split.Train)]
    public void Without_a_field_the_hash_of_kind_and_id_decides(string kind, string id, Split expected)
    {
        Assert.Equal(expected, EvalSplit.Of(kind, id, Case($$"""{ "id": "{{id}}" }""")));
        Assert.Equal(expected, EvalSplit.ByHash(kind, id));
    }

    [Fact]
    public void The_hash_holds_out_about_30_percent()
    {
        var ids = Enumerable.Range(0, 4000).Select(i => $"c{i}").ToList();

        var heldOut = ids.Count(id => EvalSplit.ByHash("accounts-golden", id) == Split.Holdout) / (double)ids.Count;

        Assert.InRange(heldOut, 0.27, 0.33);
    }

    [Fact]
    public void Every_case_in_the_eval_files_has_a_valid_split()
    {
        // The drafter and gate know the sets by result kind; each must be a file in /evals.
        var kinds = DrafterAgent.All.SelectMany(a => a.GateSets).Distinct().ToList();
        foreach (var kind in kinds)
        {
            var file = Path.Combine(DrafterFixture.EvalsFolder(), kind.Replace('-', '.') + ".json");
            Assert.True(File.Exists(file), $"{kind}: no {file}");
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var evalCase in document.RootElement.GetProperty("cases").EnumerateArray())
            {
                // Throws on a bad "split" value.
                _ = EvalSplit.Of(kind, evalCase.GetProperty("id").GetString()!, evalCase);
            }
        }
    }

    [Fact]
    public void Each_agent_trains_only_on_its_own_non_safety_sets()
    {
        Assert.Equal(["routing"], DrafterAgent.Lead.TrainSets);
        Assert.Equal(["accounts-golden"], DrafterAgent.Accounts.TrainSets);
        Assert.Equal(["stock-golden"], DrafterAgent.Stock.TrainSets);
        Assert.All(DrafterAgent.All, a => Assert.Equal(DrafterAgent.E2ESets, a.GateSets.TakeLast(3)));
    }
}
