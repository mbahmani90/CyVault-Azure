namespace CyVault.Api.Stock.Domain;

/// <summary>The stock tables: one row per stock per day, the labelled headlines and the latest exchange rates.</summary>
public interface IStockStore
{
    /// <summary>The stored headlines of <paramref name="ticker"/> published on or after <paramref name="from"/>.</summary>
    Task<IReadOnlyList<StockNewsItem>> ListNewsAsync(string ticker, DateOnly from, CancellationToken cancellationToken);

    /// <summary>Saves labelled headlines; saving one again replaces it.</summary>
    Task SaveNewsAsync(IReadOnlyList<StockNewsItem> news, CancellationToken cancellationToken);

    /// <summary>Deletes every headline published before <paramref name="before"/>; returns how many.</summary>
    Task<int> DeleteNewsBeforeAsync(DateOnly before, CancellationToken cancellationToken);

    /// <summary>
    /// Saves the day's rows; a second run on the same day replaces them. Each stock's row also
    /// becomes its latest one (see <see cref="ListLatestAsync"/>).
    /// </summary>
    Task SaveDaysAsync(IReadOnlyList<StockDay> days, CancellationToken cancellationToken);

    /// <summary>One stock's row for one day; null when there is none.</summary>
    Task<StockDay?> GetDayAsync(string ticker, DateOnly date, CancellationToken cancellationToken);

    /// <summary>
    /// Every stock's most recently saved row, one per ticker. A stock skipped in the last run keeps
    /// its older row, with its own date.
    /// </summary>
    Task<IReadOnlyList<StockDay>> ListLatestAsync(CancellationToken cancellationToken);

    /// <summary>One stock's most recently saved row; null when the stock was never saved.</summary>
    Task<StockDay?> GetLatestAsync(string ticker, CancellationToken cancellationToken);

    /// <summary>Saves the latest exchange rates, replacing the ones saved before.</summary>
    Task SaveFxRatesAsync(FxRates rates, CancellationToken cancellationToken);

    /// <summary>The latest saved exchange rates; null when none were ever saved.</summary>
    Task<FxRates?> GetFxRatesAsync(CancellationToken cancellationToken);
}
