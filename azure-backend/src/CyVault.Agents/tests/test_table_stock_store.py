"""Reads real rows from Azurite, the local storage emulator. Skipped when it isn't installed."""

from datetime import date, datetime, timezone

from azure.data.tables import EdmType, EntityProperty, TableServiceClient
from azure.data.tables.aio import TableServiceClient as AsyncTableServiceClient

from stock.data.table_stock_store import TableStockStore

# The emulator's account name and key are public and the same everywhere; the Azure SDK knows them.
CREDENTIAL = TableServiceClient.from_connection_string("UseDevelopmentStorage=true").credential


def write_rows(url: str) -> None:
    """The rows as the C# nightly job writes them."""
    service = TableServiceClient(url, credential=CREDENTIAL)
    daily = service.create_table("stockdaily")
    news = service.create_table("stocknews")

    daily.create_entity(
        {
            "PartitionKey": "~latest", "RowKey": "AAPL", "Date": "2026-12-14", "Name": "Apple", "Sector": "Tech",
            "Price": 250.0, "NewsCount": 2, "TotalScore": EntityProperty(70.0, EdmType.DOUBLE),
        }
    )
    # A dated row: history, not part of the latest partition.
    daily.create_entity({"PartitionKey": "AAPL", "RowKey": "2026-12-13", "Name": "Apple"})
    daily.create_entity(
        {"PartitionKey": "~fx", "RowKey": "EUR", "Date": "2026-12-13", "Rates": '{"USD":1.25}'}
    )
    for day, news_id in ((1, 1), (10, 2), (14, 7_000_000_001)):
        news.create_entity(
            {
                "PartitionKey": "AAPL", "RowKey": f"2026-12-{day:02}_{news_id}",
                "NewsId": EntityProperty(news_id, EdmType.INT64), "Headline": f"h{news_id}", "Source": "AP",
                "Url": "u", "PublishedAt": datetime(2026, 12, day, 9, tzinfo=timezone.utc), "Label": 1,
            }
        )


async def test_reads_the_rows_of_the_nightly_job(azurite_url: str) -> None:
    write_rows(azurite_url)
    async with AsyncTableServiceClient(azurite_url, credential=CREDENTIAL) as service:
        store = TableStockStore(service.get_table_client("stockdaily"), service.get_table_client("stocknews"))

        latest = await store.list_latest()
        apple = await store.get_latest("AAPL")
        assert latest == [apple]
        assert (apple.date, apple.metrics.price, apple.score.total) == (date(2026, 12, 14), 250.0, 70.0)
        assert apple.metrics.pe_ratio is None
        assert await store.get_latest("ZZZZ") is None

        news = await store.list_news("AAPL", date(2026, 12, 10))
        assert [item.id for item in news] == [2, 7_000_000_001]
        assert news[1].published_at == datetime(2026, 12, 14, 9, tzinfo=timezone.utc)
        assert await store.list_news("MSFT", date(2026, 12, 1)) == []

        rates = await store.get_fx_rates()
        assert (rates.date, rates.per_euro) == (date(2026, 12, 13), {"USD": 1.25})
