"""Table rows to domain classes, with the types the Azure SDK returns."""

from datetime import date, datetime, timezone

from azure.data.tables import EdmType, EntityProperty

from stock.data.mappers import to_fx_rates, to_news_item, to_stock_day
from stock.domain.models import StockMetrics


def test_a_stock_row() -> None:
    day = to_stock_day(
        {
            "PartitionKey": "~latest", "RowKey": "BRK.B", "Date": "2026-12-14",
            "Name": "Berkshire Hathaway", "Sector": "Financials",
            "Price": 500.5, "PeRatio": 12, "NewsSentiment": -0.25, "NewsCount": 4,
            "ValueScore": 60.5, "QualityScore": 50.0, "GrowthScore": 40.0,
            "MomentumScore": 30.0, "NewsScore": 20.0, "TotalScore": 45.5,
        }
    )
    assert (day.ticker, day.date, day.sector) == ("BRK.B", date(2026, 12, 14), "Financials")
    # Measures without a column are None, not 0.
    assert day.metrics == StockMetrics(price=500.5, pe_ratio=12.0)
    assert (day.news_sentiment, day.news_count) == (-0.25, 4)
    assert (day.score.value, day.score.total) == (60.5, 45.5)


def test_a_stock_row_with_only_the_keys() -> None:
    day = to_stock_day({"PartitionKey": "~latest", "RowKey": "AAPL", "Date": "2026-12-14"})
    assert day.metrics == StockMetrics()
    assert day.news_sentiment is None
    assert (day.name, day.news_count, day.score.total) == ("", 0, 0.0)


def test_a_news_row_with_a_64_bit_id() -> None:
    published = datetime(2026, 12, 14, 21, 30, tzinfo=timezone.utc)
    item = to_news_item(
        {
            "PartitionKey": "AAPL", "RowKey": "2026-12-14_7000000001",
            "NewsId": EntityProperty(7_000_000_001, EdmType.INT64),
            "Headline": "Apple beats", "Source": "AP", "Url": "u", "PublishedAt": published, "Label": -1,
        }
    )
    assert (item.ticker, item.id, item.published_at, item.label) == ("AAPL", 7_000_000_001, published, -1)


def test_the_exchange_rate_row() -> None:
    rates = to_fx_rates({"Date": "2026-12-13", "Rates": '{"GBP":0.8,"USD":1.25}'})
    assert rates.date == date(2026, 12, 13)
    assert rates.usd_per_unit("EUR") == 1.25
    assert rates.usd_per_unit("GBP") == 1.5625
    assert rates.usd_per_unit("USD") == 1
    assert rates.usd_per_unit("AED") is None
