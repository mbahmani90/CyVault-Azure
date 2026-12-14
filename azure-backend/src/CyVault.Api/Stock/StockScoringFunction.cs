using CyVault.Api.Stock.Data;
using CyVault.Api.Stock.Domain;
using CyVault.Api.Stock.Domain.UseCases;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace CyVault.Api.Stock;

/// <summary>
/// The nightly stock scoring: after the US close, fetch the S&amp;P 500's prices, measures and
/// headlines from Finnhub, label the new headlines, score every stock and save the day's rows, then
/// the ECB's exchange rates.
/// The schedule is the StockScoringSchedule app setting (NCRONTAB, UTC; Bicep sets 22:30 every day).
/// Without a Finnhub key it logs and does nothing. Ranking by criteria, not investment advice.
/// Docs: docs/azure/stock-data.md.
/// </summary>
public sealed class StockScoringFunction(
    FinnhubOptions finnhub,
    RunStockScoring run,
    ILogger<StockScoringFunction> logger)
{
    [Function("StockScoring")]
    public async Task Run([TimerTrigger("%StockScoringSchedule%")] TimerInfo timer, CancellationToken cancellationToken)
    {
        if (!finnhub.IsConfigured)
        {
            logger.LogWarning("Stock scoring skipped: Stock:FinnhubApiKey is empty or its Key Vault secret isn't readable");
            return;
        }

        var universe = StockUniverse.SP500;
        logger.LogInformation("Stock scoring started for {Count} stocks", universe.Count);
        var summary = await run.RunAsync(universe, cancellationToken);
        logger.LogInformation(
            "Stock scoring finished: {Scored} scored, {Skipped} skipped, {Labelled} headlines labelled, {Tokens} tokens used, {Deleted} old headlines deleted, aborted: {Aborted}, exchange rates saved: {FxRatesSaved}",
            summary.Scored, summary.Skipped, summary.HeadlinesLabelled, summary.TokensUsed, summary.NewsDeleted, summary.Aborted, summary.FxRatesSaved);
    }
}
