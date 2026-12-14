using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Tests.Stock.Domain;

public sealed class StockUniverseTests
{
    private static readonly string[] GicsSectors =
    [
        "Communication Services", "Consumer Discretionary", "Consumer Staples", "Energy", "Financials", "Health Care",
        "Industrials", "Information Technology", "Materials", "Real Estate", "Utilities",
    ];

    [Fact]
    public void The_embedded_sp500_list_loads_with_a_known_sector_for_every_stock()
    {
        var universe = StockUniverse.SP500;

        Assert.InRange(universe.Count, 490, 510);
        Assert.Equal(universe.Count, universe.Select(s => s.Ticker).Distinct().Count());
        Assert.All(universe, s => Assert.Contains(s.Sector, GicsSectors));
        Assert.Contains(universe, s => s is { Ticker: "AAPL", Name: "Apple", Sector: "Information Technology" });
        Assert.Contains(universe, s => s.Ticker == "BRK.B");
    }

    [Fact]
    public void Comments_blank_lines_and_repeats_are_skipped()
    {
        var csv = "# a comment\nticker,name,sector\n\naapl,Apple,Information Technology\nAAPL,Apple again,Energy\nXOM\n";

        var listings = StockUniverse.Parse(new StringReader(csv));

        Assert.Equal(
            [new StockListing("AAPL", "Apple", "Information Technology"), new StockListing("XOM", "XOM", "")],
            listings);
    }
}
