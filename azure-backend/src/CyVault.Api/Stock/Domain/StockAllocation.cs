namespace CyVault.Api.Stock.Domain;

/// <summary>One stock of an illustration: its row, its weight (0..1), the part of the amount and the shares it covers.</summary>
/// <param name="Amount">The part of the amount, in the user's currency, rounded to cents.</param>
/// <param name="PriceUsd">The price used, rounded to cents as the tools show it.</param>
/// <param name="Shares">Whole shares the part covers at that price.</param>
/// <param name="Leftover">What's left of the part after the whole shares, in the user's currency.</param>
public sealed record AllocationLine(
    StockDay Stock, double Weight, double WeightPercent, decimal Amount, double PriceUsd, int Shares, decimal Leftover);

/// <summary>
/// The illustrative allocation (docs/azure/stock-data.md): an amount spread over CyVault's top-ranked
/// stocks by a fixed rule, so every number is computed here, never by the model. Not a recommendation.
/// <list type="number">
/// <item>The latest day's stocks with a price, by total score, best first (ties by ticker).</item>
/// <item>At most <see cref="MaxPerSector"/> per sector, until <c>count</c> are chosen.</item>
/// <item>Weighted by total score; no stock above <see cref="MaxWeight"/> (the excess goes to the others
/// by score); weights sum to 100%. With fewer than 4 stocks 25% can't hold, so the cap is 1/n.</item>
/// <item>Each part of the amount buys whole shares at the USD price; the rest is leftover.</item>
/// </list>
/// </summary>
public static class StockAllocation
{
    public const int DefaultCount = 5;
    public const int MinCount = 3;
    public const int MaxCount = 10;
    public const int MaxPerSector = 2;
    public const double MaxWeight = 0.25;

    /// <summary>The largest amount illustrated, in any currency.</summary>
    public const decimal MaxAmount = 10_000_000m;

    /// <summary>
    /// The stocks to spread over: from <paramref name="latest"/>, only the newest day's rows with a
    /// price, best total score first, at most <see cref="MaxPerSector"/> per sector, at most <paramref name="count"/>.
    /// </summary>
    public static IReadOnlyList<StockDay> Pick(IReadOnlyList<StockDay> latest, int count)
    {
        if (latest.Count == 0) return [];
        var date = latest.Max(d => d.Date);
        var perSector = new Dictionary<string, int>(StringComparer.Ordinal);
        var picked = new List<StockDay>();
        foreach (var day in latest
                     .Where(d => d.Date == date && d.Metrics.Price is > 0 && double.IsFinite(d.Score.Total))
                     .OrderByDescending(d => d.Score.Total)
                     .ThenBy(d => d.Ticker, StringComparer.Ordinal))
        {
            if (picked.Count == count) break;
            var taken = perSector.GetValueOrDefault(day.Sector);
            if (taken >= MaxPerSector) continue;
            perSector[day.Sector] = taken + 1;
            picked.Add(day);
        }
        return picked;
    }

    /// <summary>
    /// Score-proportional weights summing to 1, none above <paramref name="cap"/> (raised to 1/n when
    /// n stocks can't fit under it): a stock over the cap is held at it and the excess is spread over
    /// the others in proportion to their scores, again until none is over.
    /// </summary>
    public static double[] Weights(IReadOnlyList<double> scores, double cap = MaxWeight)
    {
        var n = scores.Count;
        if (n == 0) return [];
        cap = Math.Max(cap, 1.0 / n);
        var raw = scores.Select(s => double.IsFinite(s) && s > 0 ? s : 0).ToArray();
        if (raw.Sum() <= 0) raw = Enumerable.Repeat(1.0, n).ToArray();

        var weights = new double[n];
        var capped = new bool[n];
        var remaining = 1.0;
        while (true)
        {
            var free = Enumerable.Range(0, n).Where(i => !capped[i]).ToList();
            var freeSum = free.Sum(i => raw[i]);
            foreach (var i in free)
                weights[i] = freeSum > 0 ? remaining * raw[i] / freeSum : remaining / free.Count;
            var over = free.Where(i => weights[i] > cap + 1e-12).ToList();
            if (over.Count == 0) break;
            foreach (var i in over)
            {
                weights[i] = cap;
                capped[i] = true;
                remaining -= cap;
            }
        }

        // Re-normalized, so float error can't leave the sum off 1.
        var total = weights.Sum();
        return weights.Select(w => w / total).ToArray();
    }

    /// <summary>
    /// <paramref name="amount"/> (user's currency) spread over <paramref name="stocks"/> (from
    /// <see cref="Pick"/>), converted with <paramref name="usdPerUnit"/> (USD per one unit of the currency).
    /// Percents are rounded to 0.1 and parts to cents so that they add up to exactly 100 and the amount.
    /// </summary>
    public static IReadOnlyList<AllocationLine> Allocate(IReadOnlyList<StockDay> stocks, decimal amount, double usdPerUnit)
    {
        if (stocks.Count == 0) return [];
        var weights = Weights(stocks.Select(s => s.Score.Total).ToList());
        var tenths = LargestRemainder(weights, 1000);
        var cents = LargestRemainder(weights, (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero));

        return stocks.Select((stock, i) =>
        {
            var part = cents[i] / 100m;
            var price = Math.Round(stock.Metrics.Price!.Value, 2, MidpointRounding.AwayFromZero);
            var partUsd = (double)part * usdPerUnit;
            var shares = price > 0 ? (int)Math.Floor(partUsd / price + 1e-9) : 0;
            var spent = (decimal)(shares * price / usdPerUnit);
            var leftover = Math.Max(0m, Math.Round(part - spent, 2, MidpointRounding.AwayFromZero));
            return new AllocationLine(stock, weights[i], tenths[i] / 10.0, part, price, shares, leftover);
        }).ToList();
    }

    /// <summary>
    /// <paramref name="weights"/> (summing to 1) as whole units of <paramref name="total"/> that sum to it
    /// exactly: each gets its floor, the units left go to the largest remainders (ties to the first).
    /// </summary>
    public static long[] LargestRemainder(IReadOnlyList<double> weights, long total)
    {
        var exact = weights.Select(w => w * total).ToArray();
        // A hair of tolerance so 250.0000000001 or 249.9999999999 floors to 250.
        var units = exact.Select(x => (long)Math.Floor(x + 1e-6)).ToArray();
        var left = total - units.Sum();
        // Remainders compared to 6 places, so float noise doesn't break a tie between equal weights.
        foreach (var i in Enumerable.Range(0, units.Length)
                     .OrderByDescending(i => Math.Round(exact[i] - units[i], 6))
                     .ThenBy(i => i)
                     .Take((int)Math.Max(0, left)))
        {
            units[i]++;
        }
        return units;
    }
}
