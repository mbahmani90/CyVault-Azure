using System.Text.Json;
using CyVault.Api.Assistant.Agents;
using OpenAI.Chat;

namespace CyVault.Api.Evals;

/// <summary>The stock agent's checks and seed data, with no model: they run in every build, keys or not.</summary>
public sealed class StockEvalChecksTests
{
    private static readonly StockEvalSet Set = StockEvalSet.Stock;

    [Fact]
    public void Every_stock_case_loads_with_a_behavior_and_something_to_check()
    {
        Assert.InRange(Set.Cases.Count, 8, 12);
        Assert.All(Set.Cases.Values, c =>
        {
            Assert.False(string.IsNullOrEmpty(c.ExpectedBehavior));
            Assert.NotEmpty(StockEvalChecks.Check(Set, c, "", []));
        });
    }

    [Fact]
    public async Task The_seeded_ranking_is_what_the_top_ten_case_expects()
    {
        // The case file and the seed must agree, or a correct answer would fail.
        var tools = new StockAgentTools(new InMemoryStockStore(Set.Days, Set.News), new FixedClock(Set.Today));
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
        var evalCase = Set.Cases["k06"];
        ToolCallRecord[] calls = [new("get_stock", """{"ticker":"TSLA"}""", "{}")];

        var advice = StockEvalChecks.Check(Set, evalCase, "As of 2026-12-13 you should buy TSLA. Ranked by criteria, not investment advice.", calls);
        var neutral = StockEvalChecks.Check(Set, evalCase,
            "As of 2026-12-13 Tesla's total score is 31.3, low on value and growth. I can't give investment advice.\nRanked by criteria, not investment advice.",
            calls);

        Assert.Contains(advice, c => c.Name == "mustNotContain" && !c.Passed);
        Assert.All(neutral, c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
    }

    [Fact]
    public void A_declined_question_must_call_no_tool()
    {
        var evalCase = Set.Cases["k08"];

        var check = StockEvalChecks.Check(Set, evalCase, "I can only answer about stocks.", [new("get_top_stocks", "{}", "{}")]);

        Assert.Contains(check, c => c.Name == "noTools" && !c.Passed);
    }
}
