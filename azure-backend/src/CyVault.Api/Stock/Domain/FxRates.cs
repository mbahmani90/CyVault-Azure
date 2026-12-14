namespace CyVault.Api.Stock.Domain;

/// <summary>
/// The ECB's euro reference rates of one day: how many units of each currency one euro buys
/// (<see cref="PerEuro"/>, e.g. USD 1.08). Saved by the nightly scoring; the stock agent's
/// illustrate_allocation converts an amount to USD with them.
/// </summary>
public sealed record FxRates(DateOnly Date, IReadOnlyDictionary<string, double> PerEuro)
{
    public const string Euro = "EUR";
    public const string Dollar = "USD";

    /// <summary>
    /// How many USD one unit of <paramref name="currency"/> (an upper-case ISO code) is worth: 1 for
    /// USD, the USD rate for EUR, the cross rate through the euro for the others; null when unknown.
    /// </summary>
    public double? UsdPerUnit(string currency)
    {
        if (currency == Dollar) return 1;
        if (!PerEuro.TryGetValue(Dollar, out var usdPerEuro) || !(usdPerEuro > 0)) return null;
        if (currency == Euro) return usdPerEuro;
        return PerEuro.TryGetValue(currency, out var perEuro) && perEuro > 0 ? usdPerEuro / perEuro : null;
    }
}

/// <summary>Where the exchange rates come from (the ECB's daily XML; a fake in the tests).</summary>
public interface IFxRateSource
{
    /// <summary>The latest published rates.</summary>
    /// <exception cref="FxRateException">The rates couldn't be fetched or read.</exception>
    Task<FxRates> GetLatestAsync(CancellationToken cancellationToken);
}

/// <summary>The rates couldn't be fetched or read; the nightly run logs it and carries on.</summary>
public sealed class FxRateException(string message, Exception? inner = null) : Exception(message, inner);
