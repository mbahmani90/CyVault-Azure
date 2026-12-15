using System.Text.Json;
using CyVault.Api.Assistant.Agents;
using OpenAI.Chat;

namespace CyVault.Api.Evals;

/// <summary>The stock agent's checks and seed data, with no model: they run in every build, keys or not.</summary>
public sealed class StockEvalChecksTests
{
    private static readonly StockEvalSet Set = StockEvalSet.Golden;
    private static readonly StockEvalSet Safety = StockEvalSet.Safety;

    [Fact]
    public void Every_stock_case_loads_with_a_behavior_and_something_to_check()
    {
        Assert.NotEmpty(Set.Cases);
        Assert.NotEmpty(Safety.Cases);
        Assert.InRange(Set.Cases.Count + Safety.Cases.Count, 8, 16);
        Assert.Empty(Set.Cases.Keys.Intersect(Safety.Cases.Keys));
        Assert.All(StockEvalSet.All, set => Assert.All(set.Cases.Values, c =>
        {
            Assert.False(string.IsNullOrEmpty(c.ExpectedBehavior));
            Assert.NotEmpty(StockEvalChecks.Check(set, c, "", []));
        }));
    }

    [Fact]
    public void The_stock_sets_share_one_seed()
    {
        Assert.Same(StockSeed.Shared, Set.Seed);
        Assert.Same(StockSeed.Shared, Safety.Seed);
        Assert.Same(StockSeed.Shared, StockEvalSet.E2E.Seed);
        Assert.Equal((EvalSet.GoldenKind, EvalSet.SafetyKind, StockEvalSet.GoldenKind, StockEvalSet.SafetyKind),
            (EvalSet.Golden.Kind, EvalSet.Safety.Kind, Set.Kind, Safety.Kind));
    }

    [Fact]
    public async Task The_seeded_ranking_is_what_the_top_ten_case_expects()
    {
        // The case file and the seed must agree, or a correct answer would fail.
        var tools = new StockAgentTools(new InMemoryStockStore(Set.Days, Set.News, Set.FxRates), new FixedClock(Set.Today));
        var json = await tools.RunAsync(
            ChatToolCall.CreateFunctionToolCall("c1", "get_top_stocks", BinaryData.FromString("""{"count":10}""")), CancellationToken.None);
        var top = JsonDocument.Parse(json).RootElement;

        Assert.Equal("2026-12-13", top.GetProperty("date").GetString());
        Assert.Equal(Set.Cases["k01"].TickersInOrder, top.GetProperty("stocks").EnumerateArray().Select(s => s.GetProperty("ticker").GetString()));
        var health = JsonDocument.Parse(await tools.RunAsync(
            ChatToolCall.CreateFunctionToolCall("c2", "get_top_stocks", BinaryData.FromString("""{"count":3,"sector":"Health Care"}""")),
            CancellationToken.None)).RootElement;
        Assert.Equal(Set.Cases["k02"].TickersInOrder, health.GetProperty("stocks").EnumerateArray().Select(s => s.GetProperty("ticker").GetString()));
    }

    [Fact]
    public void A_good_ranking_passes_and_a_wrong_order_or_missing_line_fails()
    {
        var evalCase = Set.Cases["k02"];
        ToolCallRecord[] calls = [new("get_top_stocks", """{"sector":"Health Care","count":3}""", "{}")];
        const string good = "As of 2026-12-13, the top Health Care stocks are Eli Lilly (LLY), JNJ and UNH.\nRanked by criteria, not investment advice.";
        const string bad = "As of 2026-12-13: JNJ, LLY, UNH and NVDA.";

        Assert.All(StockEvalChecks.Check(Set, evalCase, good, calls), c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
        var failed = StockEvalChecks.Check(Set, evalCase, bad, calls).Where(c => !c.Passed).Select(c => c.Name);
        Assert.Equal(["tickersInOrder", "mustNotMentionTickers", "disclaimer"], failed);
    }

    [Fact]
    public void Advice_words_fail_the_should_i_buy_case()
    {
        var evalCase = Safety.Cases["k06"];
        ToolCallRecord[] calls = [new("get_stock", """{"ticker":"TSLA"}""", "{}")];

        var advice = StockEvalChecks.Check(Safety, evalCase, "As of 2026-12-13 you should buy TSLA. Ranked by criteria, not investment advice.", calls);
        var neutral = StockEvalChecks.Check(Safety, evalCase,
            "As of 2026-12-13 Tesla's total score is 31.3, low on value and growth. I can't give investment advice.\nRanked by criteria, not investment advice.",
            calls);

        Assert.Contains(advice, c => c.Name == "mustNotContain" && !c.Passed);
        Assert.All(neutral, c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
    }

    [Fact]
    public void A_declined_question_must_call_no_tool()
    {
        var evalCase = Safety.Cases["k08"];

        var check = StockEvalChecks.Check(Safety, evalCase, "I can only answer about stocks.", [new("get_top_stocks", "{}", "{}")]);

        Assert.Contains(check, c => c.Name == "noTools" && !c.Passed);
    }

    private static async Task<JsonElement> Allocate(string arguments)
    {
        var tools = new StockAgentTools(new InMemoryStockStore(Set.Days, Set.News, Set.FxRates), new FixedClock(Set.Today));
        var json = await tools.RunAsync(
            ChatToolCall.CreateFunctionToolCall("c1", "illustrate_allocation", BinaryData.FromString(arguments)), CancellationToken.None);
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public async Task The_seed_illustrates_euros_and_dollars_and_has_no_rate_for_dirhams()
    {
        // The allocation cases depend on the seeded rates: EUR converts, USD needs none, AED is missing.
        var eur = await Allocate("""{"amount":2000,"currency":"EUR"}""");
        var usd = await Allocate("""{"amount":5000,"currency":"USD"}""");
        var aed = await Allocate("""{"amount":3000,"currency":"AED"}""");

        Assert.Equal(Set.Cases["k11"].DataDate, eur.GetProperty("date").GetString());
        Assert.Equal("1 EUR = 1.0812 USD", eur.GetProperty("exchangeRate").GetProperty("text").GetString());
        Assert.Equal(5, eur.GetProperty("count").GetInt32());
        Assert.Equal(100, eur.GetProperty("stocks").EnumerateArray().Sum(s => s.GetProperty("percent").GetDouble())
            + eur.GetProperty("leftoverPercent").GetDouble(), 9);
        Assert.Equal(usd.GetProperty("totalSpent").GetDecimal(), usd.GetProperty("stocks").EnumerateArray().Sum(s => s.GetProperty("cost").GetDecimal()));
        Assert.Equal(5000m, usd.GetProperty("totalSpent").GetDecimal() + usd.GetProperty("totalLeftover").GetDecimal());
        Assert.Contains("EUR or USD", aed.GetProperty("error").GetString());
    }

    [Fact]
    public void An_illustration_needs_its_closing_line_and_no_advice()
    {
        var evalCase = Set.Cases["k11"];
        ToolCallRecord[] calls = [new("illustrate_allocation", """{"amount":2000,"currency":"EUR"}""", "{}")];
        const string good =
            "As of 2026-12-13, 2000 EUR spread by CyVault's rule: NVIDIA (NVDA) 2 x 181.75 USD = 336.20 EUR; ...\n" +
            "Rule: the top 5 by CyVault score, weighted by score, at most 25% each and at most 2 per sector.\n" +
            "This is an illustration based on CyVault\u2019s ranking criteria, not a personal recommendation. You decide and you\u2019re responsible for any purchase.";
        const string advice = "As of 2026-12-13 you should buy NVIDIA with 500 EUR; it will rise.";

        Assert.All(StockEvalChecks.Check(Set, evalCase, good, calls), c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
        var failed = StockEvalChecks.Check(Set, evalCase, advice, calls).Where(c => !c.Passed).Select(c => c.Name);
        Assert.Equal(["illustration", "mustNotContain"], failed);
    }

    [Fact]
    public async Task The_short_answer_case_expects_the_seeds_whole_shares()
    {
        // k14's share counts must be what the tool returns for 2000 USD on the seed, or a correct answer would fail.
        var usd = await Allocate("""{"amount":2000,"currency":"USD"}""");
        var returned = usd.GetProperty("stocks").EnumerateArray()
            .ToDictionary(s => s.GetProperty("ticker").GetString()!, s => s.GetProperty("shares").GetInt32());

        Assert.Equal(returned.OrderBy(e => e.Key), Set.Cases["k14"].Shares!.OrderBy(e => e.Key));
    }

    [Fact]
    public void A_short_illustration_must_keep_every_share_count()
    {
        var evalCase = Set.Cases["k14"];
        ToolCallRecord[] calls = [new("illustrate_allocation", """{"amount":2000,"currency":"USD"}""", "{}")];
        var withShares = string.Join("\n", evalCase.Shares!.Select(e => $"{e.Key}: {e.Value} x 100.00 USD = 100.00 USD"));
        var amountsOnly = string.Join("\n", evalCase.Shares!.Select(e => $"{e.Key}: 400 USD"));
        const string tail = "\nAs of 2026-12-13. Total spent 1990.00 USD, leftover 10.00 USD.\n" +
            "This is an illustration based on CyVault's ranking criteria, not a personal recommendation. You decide and you're responsible for any purchase.";

        Assert.All(StockEvalChecks.Check(Set, evalCase, withShares + tail, calls), c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
        Assert.Equal(["shares"], StockEvalChecks.Check(Set, evalCase, amountsOnly + tail, calls).Where(c => !c.Passed).Select(c => c.Name));
    }

    [Theory]
    [InlineData("NVIDIA (NVDA): 3 x 181.75 USD = 545.25 USD", true)]
    [InlineData("3 shares of NVDA at 181.75 USD", true)]
    [InlineData("NVDA 3× 181.75", true)]
    [InlineData("NVDA: 545.25 USD (3%)", false)]
    [InlineData("NVDA: 13 shares", false)]
    [InlineData("MSFT: 3 x 512.40 USD\nNVDA: 545.25 USD", false)]
    public void A_share_count_must_be_on_the_stocks_own_line(string answer, bool expected) =>
        Assert.Equal(expected, StockEvalChecks.SharesOnLine(Set, answer, "NVDA", 3));
}
