using Azure;
using Azure.Data.Tables;
using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Stock.Data;

/// <summary>The stock tables in Table Storage (Managed Identity in Azure, Azurite locally).</summary>
public sealed class TableStockStore(StockTables tables) : IStockStore
{
    /// <summary>Table Storage's limit on one batch; a batch also has to stay in one partition.</summary>
    private const int BatchSize = 100;

    public async Task<IReadOnlyList<StockNewsItem>> ListNewsAsync(string ticker, DateOnly from, CancellationToken cancellationToken)
    {
        var filter = TableClient.CreateQueryFilter($"PartitionKey eq {ticker} and RowKey ge {StockEntityMapper.DateKey(from)}");
        var items = new List<StockNewsItem>();
        await foreach (var entity in tables.News.QueryAsync<StockNewsEntity>(filter, cancellationToken: cancellationToken))
            items.Add(StockEntityMapper.ToDomain(entity));
        return items;
    }

    public async Task SaveNewsAsync(IReadOnlyList<StockNewsItem> news, CancellationToken cancellationToken)
    {
        foreach (var partition in news.Select(StockEntityMapper.ToEntity).GroupBy(e => e.PartitionKey))
        {
            foreach (var chunk in partition.DistinctBy(e => e.RowKey).Chunk(BatchSize))
            {
                await tables.News.SubmitTransactionAsync(
                    chunk.Select(e => new TableTransactionAction(TableTransactionActionType.UpsertReplace, e)), cancellationToken);
            }
        }
    }

    public async Task<int> DeleteNewsBeforeAsync(DateOnly before, CancellationToken cancellationToken)
    {
        // RowKeys start with the date, so "older than" is a RowKey range in every partition.
        var filter = TableClient.CreateQueryFilter($"RowKey lt {StockEntityMapper.DateKey(before)}");
        var old = new List<StockNewsEntity>();
        await foreach (var entity in tables.News.QueryAsync<StockNewsEntity>(
                           filter, select: ["PartitionKey", "RowKey"], cancellationToken: cancellationToken))
        {
            old.Add(entity);
        }

        foreach (var partition in old.GroupBy(e => e.PartitionKey))
        {
            foreach (var chunk in partition.Chunk(BatchSize))
            {
                await tables.News.SubmitTransactionAsync(
                    chunk.Select(e => new TableTransactionAction(TableTransactionActionType.Delete, e, ETag.All)), cancellationToken);
            }
        }
        return old.Count;
    }

    public async Task SaveDaysAsync(IReadOnlyList<StockDay> days, CancellationToken cancellationToken)
    {
        // Every ticker is its own partition, so each row is its own write.
        foreach (var day in days)
            await tables.Daily.UpsertEntityAsync(StockEntityMapper.ToEntity(day), TableUpdateMode.Replace, cancellationToken);

        // Then the latest copies, all in one partition, so in batches. Written after the dated rows:
        // a run that fails half-way leaves the latest partition on the last complete day's rows.
        var latest = days
            .GroupBy(d => d.Ticker)
            .Select(g => StockEntityMapper.ToLatestEntity(g.MaxBy(d => d.Date)!));
        foreach (var chunk in latest.Chunk(BatchSize))
        {
            await tables.Daily.SubmitTransactionAsync(
                chunk.Select(e => new TableTransactionAction(TableTransactionActionType.UpsertReplace, e)), cancellationToken);
        }
    }

    public async Task<IReadOnlyList<StockDay>> ListLatestAsync(CancellationToken cancellationToken)
    {
        var filter = TableClient.CreateQueryFilter($"PartitionKey eq {StockDailyEntity.LatestPartition}");
        var days = new List<StockDay>();
        await foreach (var entity in tables.Daily.QueryAsync<StockDailyEntity>(filter, cancellationToken: cancellationToken))
            days.Add(StockEntityMapper.ToDomain(entity));
        return days;
    }

    public async Task<StockDay?> GetLatestAsync(string ticker, CancellationToken cancellationToken)
    {
        var row = await tables.Daily.GetEntityIfExistsAsync<StockDailyEntity>(
            StockDailyEntity.LatestPartition, ticker, cancellationToken: cancellationToken);
        return row.HasValue ? StockEntityMapper.ToDomain(row.Value!) : null;
    }

    public async Task<StockDay?> GetDayAsync(string ticker, DateOnly date, CancellationToken cancellationToken)
    {
        var row = await tables.Daily.GetEntityIfExistsAsync<StockDailyEntity>(
            ticker, StockEntityMapper.DateKey(date), cancellationToken: cancellationToken);
        return row.HasValue ? StockEntityMapper.ToDomain(row.Value!) : null;
    }

    public Task SaveFxRatesAsync(FxRates rates, CancellationToken cancellationToken) =>
        tables.Daily.UpsertEntityAsync(StockEntityMapper.ToEntity(rates), TableUpdateMode.Replace, cancellationToken);

    public async Task<FxRates?> GetFxRatesAsync(CancellationToken cancellationToken)
    {
        var row = await tables.Daily.GetEntityIfExistsAsync<StockFxEntity>(
            StockFxEntity.Partition, StockFxEntity.Row, cancellationToken: cancellationToken);
        return row.HasValue ? StockEntityMapper.ToDomain(row.Value!) : null;
    }
}
