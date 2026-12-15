namespace CyVault.Api.Stock.Domain;

/// <summary>One stock of an illustration: whole shares at the USD price and what they cost in the user's currency.</summary>
/// <param name="Weight">The score weight (0..1) the target part was cut by, before whole shares.</param>
/// <param name="PriceUsd">The price used, rounded to cents as the tools show it.</param>
/// <param name="Shares">Whole shares, at least 1 in an <see cref="StockAllocation.Illustrate"/> result.</param>
/// <param name="Cost">Shares × price in the user's currency, rounded to cents.</param>
/// <param name="Percent">The cost's actual share of the amount, rounded to 0.1.</param>
public sealed record AllocationLine(StockDay Stock, double Weight, double PriceUsd, int Shares, decimal Cost, double Percent);

/// <summary>
/// An illustration: the lines (best score first), what they cost together, what's left of the amount,
/// and the picked stocks that were left out because not even one share fitted their part.
/// <see cref="Lines"/> percents plus <see cref="LeftoverPercent"/> add up to exactly 100.
/// </summary>
public sealed record Allocation(
    IReadOnlyList<AllocationLine> Lines, decimal Spent, decimal Leftover, double LeftoverPercent, IReadOnlyList<StockDay> Dropped)
{
    public static readonly Allocation Empty = new([], 0, 0, 0, []);
}

/// <summary>
/// The illustrative allocation (docs/azure/stock-data.md): an amount spread over CyVault's top-ranked
/// stocks by a fixed rule, so every number is computed here, never by the model. Not a recommendation.
/// <list type="number">
/// <item>The latest day's stocks with a price, by total score, best first (ties by ticker).</item>
/// <item>At most <see cref="MaxPerSector"/> per sector, until <c>count</c> are chosen.</item>
/// <item>Weighted by total score; no stock above <see cref="MaxWeight"/> (the excess goes to the others
/// by score); weights sum to 100%. With fewer than 4 stocks 25% can't hold, so the cap is 1/n.</item>
/// <item>Each target part buys whole shares at the USD price (floor).</item>
/// <item>The leftovers are pooled and re-spent one share at a time, best score first, while a share fits
/// the pool and the stock's cost stays within the cap of the amount.</item>
/// <item>A stock still at 0 shares is dropped and the next eligible stock takes its place; repeated
/// until every line has a share or the candidates run out.</item>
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
    /// price, best total score first, at most <see cref="MaxPerSector"/> per sector, at most <paramref name="count"/>,
    /// skipping <paramref name="excluded"/> tickers.
    /// </summary>
    public static IReadOnlyList<StockDay> Pick(IReadOnlyList<StockDay> latest, int count, IReadOnlySet<string>? excluded = null)
    {
        if (latest.Count == 0) return [];
        var date = latest.Max(d => d.Date);
        var perSector = new Dictionary<string, int>(StringComparer.Ordinal);
        var picked = new List<StockDay>();
        foreach (var day in latest
                     .Where(d => d.Date == date && d.Metrics.Price is > 0 && double.IsFinite(d.Score.Total))
                     .Where(d => excluded is null || !excluded.Contains(d.Ticker))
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
    /// The full rule: <see cref="Pick"/> <paramref name="count"/> stocks from <paramref name="latest"/>,
    /// <see cref="Allocate"/> the amount over them, and while any ends with 0 shares drop those and pick
    /// again without them (the next eligible stocks, same per-sector rule). Empty lines when no stock can
    /// be bought at all; <see cref="Allocation.Dropped"/> then lists the ones tried.
    /// </summary>
    public static Allocation Illustrate(IReadOnlyList<StockDay> latest, int count, decimal amount, double usdPerUnit)
    {
        var excluded = new HashSet<string>(StringComparer.Ordinal);
        var dropped = new List<StockDay>();
        while (true)
        {
            var picked = Pick(latest, count, excluded);
            if (picked.Count == 0) return Allocation.Empty with { Leftover = amount, LeftoverPercent = 100, Dropped = dropped };
            var allocation = Allocate(picked, amount, usdPerUnit);
            var zero = allocation.Lines.Where(l => l.Shares == 0).Select(l => l.Stock).ToList();
            if (zero.Count == 0) return allocation with { Dropped = dropped };
            foreach (var stock in zero)
            {
                excluded.Add(stock.Ticker);
                dropped.Add(stock);
            }
        }
    }

    /// <summary>
    /// <paramref name="amount"/> (user's currency) spread over exactly <paramref name="stocks"/> (from
    /// <see cref="Pick"/>, best first), converted with <paramref name="usdPerUnit"/> (USD per one unit of
    /// the currency). Target parts by score weight (to the cent, by largest remainder) buy whole shares;
    /// the pooled leftover then buys one more share at a time, best score first, while it fits the pool
    /// and the stock's cost stays within the cap (max(25%, 1/n)) of the amount. A line can end with 0
    /// shares here; <see cref="Illustrate"/> replaces those.
    /// </summary>
    public static Allocation Allocate(IReadOnlyList<StockDay> stocks, decimal amount, double usdPerUnit)
    {
        var n = stocks.Count;
        if (n == 0 || amount <= 0) return Allocation.Empty with { Leftover = Math.Max(0, amount), LeftoverPercent = amount > 0 ? 100 : 0 };
        var rate = (decimal)usdPerUnit;
        var weights = Weights(stocks.Select(s => s.Score.Total).ToList());
        var parts = LargestRemainder(weights, (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero));
        var prices = stocks.Select(s => Math.Round((decimal)s.Metrics.Price!.Value, 2, MidpointRounding.AwayFromZero)).ToArray();
        decimal Cost(int i, int shares) => Math.Round(shares * prices[i] / rate, 2, MidpointRounding.AwayFromZero);

        // 1. Each target part buys whole shares at the USD price.
        var shares = new int[n];
        for (var i = 0; i < n; i++)
        {
            if (prices[i] <= 0) continue;
            shares[i] = (int)Math.Floor(parts[i] / 100m * rate / prices[i]);
            // The decimal division may land a hair over a whole share: never spend more than the part.
            while (shares[i] > 0 && Cost(i, shares[i]) > parts[i] / 100m) shares[i]--;
        }

        // 2. The pooled leftover buys one more share at a time, best score first, within the cap.
        var cap = n * MaxWeight >= 1 ? amount * (decimal)MaxWeight : amount / n;
        var pool = amount - Enumerable.Range(0, n).Sum(i => Cost(i, shares[i]));
        while (true)
        {
            var next = Enumerable.Range(0, n).FirstOrDefault(
                i => prices[i] > 0 && Cost(i, shares[i] + 1) <= cap && Cost(i, shares[i] + 1) - Cost(i, shares[i]) <= pool, -1);
            if (next < 0) break;
            pool -= Cost(next, shares[next] + 1) - Cost(next, shares[next]);
            shares[next]++;
        }

        // 3. Actual percents of the amount, to 0.1, adding up to 100 with the leftover's.
        var costs = Enumerable.Range(0, n).Select(i => Cost(i, shares[i])).ToArray();
        var spent = costs.Sum();
        var leftover = amount - spent;
        var tenths = LargestRemainder(
            costs.Append(leftover).Select(c => (double)(c / amount)).ToList(), 1000);
        var lines = stocks.Select((stock, i) =>
            new AllocationLine(stock, weights[i], (double)prices[i], shares[i], costs[i], tenths[i] / 10.0)).ToList();
        return new Allocation(lines, spent, leftover, tenths[n] / 10.0, []);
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
