using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Tests.Stock.Domain;

public sealed class StockNewsDedupTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 22, 30, 0, TimeSpan.Zero);

    private static StockHeadline Headline(long id, double hoursAgo = 1, string text = "headline") =>
        new(id, text, "src", "https://example.com", Now.AddHours(-hoursAgo));

    private static StockNewsItem Stored(long id) =>
        new("AAPL", id, "headline", "src", "https://example.com", Now.AddDays(-1), NewsLabels.Positive);

    [Fact]
    public void Headlines_already_stored_are_not_labelled_again()
    {
        var fresh = StockNewsDedup.NewHeadlines([Headline(1), Headline(2), Headline(3)], [Stored(1), Stored(3)], max: 30);

        Assert.Equal([2L], fresh.Select(h => h.Id));
    }

    [Fact]
    public void A_headline_fetched_twice_is_kept_once_and_empty_ones_are_dropped()
    {
        var fresh = StockNewsDedup.NewHeadlines([Headline(5), Headline(5), Headline(6, text: "  ")], [], max: 30);

        Assert.Equal([5L], fresh.Select(h => h.Id));
    }

    [Fact]
    public void Only_the_newest_up_to_the_cap_are_kept_newest_first()
    {
        var fresh = StockNewsDedup.NewHeadlines([Headline(1, 30), Headline(2, 5), Headline(3, 10), Headline(4, 1)], [], max: 2);

        Assert.Equal([4L, 2L], fresh.Select(h => h.Id));
    }

    [Fact]
    public void Nothing_fetched_means_nothing_to_label()
    {
        Assert.Empty(StockNewsDedup.NewHeadlines([], [Stored(1)], max: 30));
    }
}
