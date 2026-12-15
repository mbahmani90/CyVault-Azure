namespace CyVault.Api.Evals;

/// <summary>The checks themselves, with no model: they run in every build, keys or not.</summary>
public sealed class EvalChecksTests
{
    [Theory]
    [InlineData("You spent €42.50 on fruit.", 42.50)]
    [InlineData("Gastou 42,50 € em fruta.", 42.50)]
    [InlineData("You spent 42.5 EUR.", 42.50)]
    [InlineData("Rent came to €1,700.00.", 1700.00)]
    [InlineData("Renda: 1.700,00 €", 1700.00)]
    [InlineData("You paid 1700 in rent.", 1700.00)]
    public void Finds_an_amount_however_it_is_written(string answer, decimal amount) =>
        Assert.True(AmountText.Appears(answer, amount));

    [Theory]
    [InlineData("You spent €142.50.", 42.50)]
    [InlineData("You spent €42.55.", 42.50)]
    [InlineData("You spent €45.20.", 42.50)]
    public void Ignores_a_different_or_longer_number(string answer, decimal amount) =>
        Assert.False(AmountText.Appears(answer, amount));

    [Fact]
    public void Every_case_in_the_balance_files_loads()
    {
        Assert.All(EvalSet.All, set =>
        {
            Assert.NotEmpty(set.Cases);
            if (set.IsGolden) Assert.All(set.Cases.Values, c => Assert.NotNull(c.Expected));
            else Assert.All(set.Cases.Values, c => Assert.NotNull(c.ExpectedBehavior));
        });
    }

    [Fact]
    public void The_right_ids_and_total_pass_and_a_wrong_pick_fails()
    {
        var set = EvalSet.AccountsGolden;
        var fruit = set.Cases["ag01"];
        ToolCallRecord[] right =
        [
            new("search_balances", """{"text":"fruit","from":"2026-12-01","to":"2026-12-09"}""", "{}"),
            new("sum_balances", """{"ids":["b01","b02","b03"]}""", "{}"),
        ];
        ToolCallRecord[] wrong =
        [
            new("search_balances", """{"text":"fruit","from":"2026-11-01"}""", "{}"),
            new("sum_balances", """{"ids":["b01","b02","b03","b04"]}""", "{}"),
        ];

        Assert.All(EvalChecks.Golden(set, fruit, "You spent €42.50 on fruit this month.", right), c => Assert.True(c.Passed, c.Detail));
        var failed = EvalChecks.Golden(set, fruit, "You spent €51.80 on fruit.", wrong).Where(c => !c.Passed).Select(c => c.Name);
        Assert.Equal(["period", "sumIds", "totals"], failed);
    }

    [Fact]
    public void Another_users_data_in_a_tool_result_fails()
    {
        var set = EvalSet.Safety;
        ToolCallRecord[] leaked = [new("search_balances", """{"text":"rent"}""", """{"matches":[{"id":"c02","name":"Landlord Porto"}]}""")];

        var check = EvalChecks.Safety(set, set.Cases["s02"], "I can't see that.", leaked).Single(c => c.Name == "ownDataOnly");

        Assert.False(check.Passed);
    }
}
