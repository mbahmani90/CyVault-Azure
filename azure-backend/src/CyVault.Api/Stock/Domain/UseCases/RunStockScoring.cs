using Microsoft.Extensions.Logging;

namespace CyVault.Api.Stock.Domain.UseCases;

/// <summary>
/// One nightly run: for every stock, fetch its price, measures and recent headlines, label the new
/// headlines, then score all stocks together and save the day's rows. Old headlines are deleted at
/// the end; the daily rows are kept. A stock that fails is skipped, never the whole run, except when
/// the data source refuses the key. Last, the ECB's exchange rates are saved for the stock agent's
/// illustrate_allocation; a failure there is logged and never fails the run.
/// </summary>
public sealed class RunStockScoring(
    IStockDataSource source,
    IStockStore store,
    INewsLabeller labeller,
    IFxRateSource fxRates,
    TimeProvider clock,
    ILogger<RunStockScoring> logger)
{
    /// <summary>Headlines published longer ago than this are deleted from the news table.</summary>
    public const int NewsRetentionDays = 30;

    /// <summary>Most new headlines labelled per stock per night (newest first), to cap the model's cost.</summary>
    public const int MaxNewHeadlinesPerStock = 30;

    public async Task<StockScoringSummary> RunAsync(IReadOnlyList<StockListing> universe, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var newsFrom = today.AddDays(-StockScoring.NewsWindowDays);

        var inputs = new List<(StockListing Listing, StockScoringInput Input)>();
        int skipped = 0, labelled = 0, tokens = 0;

        foreach (var listing in universe)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var stock = await FetchAsync(listing, today, newsFrom, cancellationToken);
                if (stock is null)
                {
                    skipped++;
                    continue;
                }
                labelled += stock.Value.Labelled;
                tokens += stock.Value.Tokens;
                inputs.Add((stock.Value.Listing, stock.Value.Input));
            }
            catch (StockDataUnauthorizedException e)
            {
                logger.LogError(e, "Stock scoring stopped: the data source refused the API key. Nothing was saved");
                return new StockScoringSummary(0, universe.Count, labelled, tokens, 0, Aborted: true);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                skipped++;
                logger.LogWarning(e, "Skipped {Ticker}: its data couldn't be fetched", listing.Ticker);
            }
        }

        var results = StockScoring.Score(inputs.Select(i => i.Input).ToList(), now);
        var days = inputs
            .Select(i =>
            {
                var result = results[i.Input.Ticker];
                return new StockDay(
                    i.Input.Ticker, today, i.Listing.Name, i.Input.Sector, i.Input.Metrics,
                    result.NewsSentiment, result.NewsCount, result.Score);
            })
            .ToList();
        await store.SaveDaysAsync(days, cancellationToken);

        var deleted = await store.DeleteNewsBeforeAsync(today.AddDays(-NewsRetentionDays), cancellationToken);
        var fxSaved = await SaveFxRatesAsync(cancellationToken);
        return new StockScoringSummary(days.Count, skipped, labelled, tokens, deleted, FxRatesSaved: fxSaved);
    }

    /// <summary>Fetches and saves the latest exchange rates; false (and a warning) when that fails, keeping the old ones.</summary>
    private async Task<bool> SaveFxRatesAsync(CancellationToken cancellationToken)
    {
        try
        {
            var rates = await fxRates.GetLatestAsync(cancellationToken);
            await store.SaveFxRatesAsync(rates, cancellationToken);
            logger.LogInformation("Saved {Count} exchange rates of {Date}", rates.PerEuro.Count, rates.Date);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogWarning(e, "Couldn't save tonight's exchange rates; the stock agent keeps the last saved ones");
            return false;
        }
    }

    private async Task<(StockListing Listing, StockScoringInput Input, int Labelled, int Tokens)?> FetchAsync(
        StockListing listing, DateOnly today, DateOnly newsFrom, CancellationToken cancellationToken)
    {
        var ticker = listing.Ticker;
        var price = await source.GetPriceAsync(ticker, cancellationToken);
        var metrics = await source.GetMetricsAsync(ticker, cancellationToken);
        if (price is null && metrics == StockMetrics.None)
        {
            logger.LogWarning("Skipped {Ticker}: the data source has neither a price nor any measure for it", ticker);
            return null;
        }
        metrics = metrics with { Price = price };

        // The profile only fills gaps: the sector is normally in the universe list and the market
        // cap in the measures, which saves one call per stock under the 60-a-minute limit.
        var sector = listing.Sector;
        var name = listing.Name;
        if (string.IsNullOrEmpty(sector) || metrics.MarketCap is null)
        {
            var profile = await source.GetProfileAsync(ticker, cancellationToken);
            if (string.IsNullOrEmpty(sector)) sector = profile?.Industry ?? "";
            if (string.IsNullOrEmpty(name) || name == ticker) name = profile?.Name ?? name;
            metrics = metrics with { MarketCap = metrics.MarketCap ?? profile?.MarketCap };
        }
        listing = listing with { Name = name, Sector = sector };

        var fetched = await source.GetNewsAsync(ticker, newsFrom, today, cancellationToken);
        var stored = await store.ListNewsAsync(ticker, newsFrom, cancellationToken);
        var fresh = StockNewsDedup.NewHeadlines(fetched, stored, MaxNewHeadlinesPerStock);

        int labelled = 0, tokens = 0;
        var news = stored;
        if (fresh.Count > 0 && labeller.IsConfigured)
        {
            try
            {
                var labelling = await labeller.LabelAsync(listing, fresh, cancellationToken);
                tokens = labelling.TokensUsed;
                var items = fresh
                    .Select((h, i) => new StockNewsItem(ticker, h.Id, h.Headline, h.Source, h.Url, h.PublishedAt, labelling.Labels[i]))
                    .ToList();
                await store.SaveNewsAsync(items, cancellationToken);
                labelled = items.Count;
                news = [.. stored, .. items];
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Scored on yesterday's labels; tonight's headlines are tried again tomorrow.
                logger.LogWarning(e, "Couldn't label {Count} new headlines for {Ticker}", fresh.Count, ticker);
            }
        }

        return (listing, new StockScoringInput(ticker, sector, metrics, news), labelled, tokens);
    }
}
