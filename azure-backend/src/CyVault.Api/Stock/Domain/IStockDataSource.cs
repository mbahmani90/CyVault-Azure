namespace CyVault.Api.Stock.Domain;

/// <summary>Where prices, measures and headlines come from (Finnhub; a fake in the tests).</summary>
public interface IStockDataSource
{
    /// <summary>The last price; null when the source doesn't know the ticker.</summary>
    Task<double?> GetPriceAsync(string ticker, CancellationToken cancellationToken);

    /// <summary>The measures the scoring uses (no price); those the source lacks are null.</summary>
    Task<StockMetrics> GetMetricsAsync(string ticker, CancellationToken cancellationToken);

    /// <summary>The company's profile; null when the source has none.</summary>
    Task<StockProfile?> GetProfileAsync(string ticker, CancellationToken cancellationToken);

    /// <summary>Headlines about the company published from <paramref name="from"/> to <paramref name="to"/> (both included).</summary>
    Task<IReadOnlyList<StockHeadline>> GetNewsAsync(string ticker, DateOnly from, DateOnly to, CancellationToken cancellationToken);
}

/// <summary>A call for one stock failed even after retries: that stock is skipped tonight.</summary>
public class StockDataException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The source refused the API key: no other stock would work either, so the run stops.</summary>
public sealed class StockDataUnauthorizedException(string message) : StockDataException(message);
