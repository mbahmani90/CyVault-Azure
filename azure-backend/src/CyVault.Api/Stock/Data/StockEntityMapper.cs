using System.Globalization;
using System.Text.Json;
using CyVault.Api.Stock.Domain;

namespace CyVault.Api.Stock.Data;

/// <summary>Converts between the stock records and their table rows.</summary>
public static class StockEntityMapper
{
    public const string DateFormat = "yyyy-MM-dd";

    public static string DateKey(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);

    /// <summary>The news RowKey: published date, then the Finnhub id.</summary>
    public static string NewsKey(DateTimeOffset publishedAt, long id) =>
        $"{DateKey(DateOnly.FromDateTime(publishedAt.UtcDateTime))}_{id.ToString(CultureInfo.InvariantCulture)}";

    public static StockDailyEntity ToEntity(StockDay day) => new()
    {
        PartitionKey = day.Ticker,
        RowKey = DateKey(day.Date),
        Name = day.Name,
        Sector = day.Sector,
        Price = day.Metrics.Price,
        PeRatio = day.Metrics.PeRatio,
        Roe = day.Metrics.Roe,
        DebtToEquity = day.Metrics.DebtToEquity,
        EpsGrowth = day.Metrics.EpsGrowth,
        RevenueGrowth = day.Metrics.RevenueGrowth,
        Return13Weeks = day.Metrics.Return13Weeks,
        Return26Weeks = day.Metrics.Return26Weeks,
        Return52Weeks = day.Metrics.Return52Weeks,
        MarketCap = day.Metrics.MarketCap,
        NewsSentiment = day.NewsSentiment,
        NewsCount = day.NewsCount,
        ValueScore = day.Score.Value,
        QualityScore = day.Score.Quality,
        GrowthScore = day.Score.Growth,
        MomentumScore = day.Score.Momentum,
        NewsScore = day.Score.News,
        TotalScore = day.Score.Total,
    };

    /// <summary>The copy of <paramref name="day"/> in the latest partition: RowKey the ticker, the day in Date.</summary>
    public static StockDailyEntity ToLatestEntity(StockDay day)
    {
        var entity = ToEntity(day);
        entity.PartitionKey = StockDailyEntity.LatestPartition;
        entity.RowKey = day.Ticker;
        entity.Date = DateKey(day.Date);
        return entity;
    }

    /// <summary>A dated row or a latest-partition row back to the record.</summary>
    public static StockDay ToDomain(StockDailyEntity entity) => new(
        entity.PartitionKey == StockDailyEntity.LatestPartition ? entity.RowKey : entity.PartitionKey,
        DateOnly.ParseExact(
            entity.PartitionKey == StockDailyEntity.LatestPartition ? entity.Date! : entity.RowKey,
            DateFormat, CultureInfo.InvariantCulture),
        entity.Name,
        entity.Sector,
        new StockMetrics(
            entity.Price, entity.PeRatio, entity.Roe, entity.DebtToEquity, entity.EpsGrowth, entity.RevenueGrowth,
            entity.Return13Weeks, entity.Return26Weeks, entity.Return52Weeks, entity.MarketCap),
        entity.NewsSentiment,
        entity.NewsCount,
        new StockScore(
            entity.ValueScore, entity.QualityScore, entity.GrowthScore, entity.MomentumScore, entity.NewsScore, entity.TotalScore));

    public static StockNewsEntity ToEntity(StockNewsItem item) => new()
    {
        PartitionKey = item.Ticker,
        RowKey = NewsKey(item.PublishedAt, item.Id),
        NewsId = item.Id,
        Headline = item.Headline,
        Source = item.Source,
        Url = item.Url,
        PublishedAt = item.PublishedAt,
        Label = item.Label,
    };

    public static StockNewsItem ToDomain(StockNewsEntity entity) => new(
        entity.PartitionKey, entity.NewsId, entity.Headline, entity.Source, entity.Url, entity.PublishedAt, entity.Label);

    public static StockFxEntity ToEntity(FxRates rates) => new()
    {
        Date = DateKey(rates.Date),
        Rates = JsonSerializer.Serialize(rates.PerEuro.OrderBy(r => r.Key, StringComparer.Ordinal).ToDictionary()),
    };

    public static FxRates ToDomain(StockFxEntity entity) => new(
        DateOnly.ParseExact(entity.Date, DateFormat, CultureInfo.InvariantCulture),
        JsonSerializer.Deserialize<Dictionary<string, double>>(entity.Rates) ?? []);
}
