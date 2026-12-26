"""Reads real rows from Azurite, the local storage emulator. Skipped when it isn't installed."""

import shutil
import socket
import subprocess
import sys
import time
from collections.abc import Iterator
from datetime import date, datetime, timezone
from pathlib import Path

import pytest
from azure.data.tables import EdmType, EntityProperty, TableServiceClient
from azure.data.tables.aio import TableServiceClient as AsyncTableServiceClient

from stock.data.table_stock_store import TableStockStore

AZURITE = shutil.which("azurite")
pytestmark = pytest.mark.skipif(AZURITE is None, reason="Azurite isn't installed")

# The emulator's account name and key are public and the same everywhere; the Azure SDK knows them.
CREDENTIAL = TableServiceClient.from_connection_string("UseDevelopmentStorage=true").credential


def free_port() -> int:
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        return probe.getsockname()[1]


def wait_until_open(port: int) -> None:
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        with socket.socket() as probe:
            if probe.connect_ex(("127.0.0.1", port)) == 0:
                return
        time.sleep(0.2)
    raise TimeoutError("Azurite didn't start")


@pytest.fixture(scope="module")
def azurite_url(tmp_path_factory: pytest.TempPathFactory) -> Iterator[str]:
    """Starts Azurite on free ports, with its data in a temporary folder, and stops it afterwards."""
    folder: Path = tmp_path_factory.mktemp("azurite")
    blob, queue, table = free_port(), free_port(), free_port()
    ports = ["--blobPort", str(blob), "--queuePort", str(queue), "--tablePort", str(table)]
    process = subprocess.Popen(
        [AZURITE, "--silent", "--skipApiVersionCheck", "--location", str(folder), *ports],
        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
    )
    try:
        wait_until_open(table)
        yield f"http://127.0.0.1:{table}/devstoreaccount1"
    finally:
        if sys.platform == "win32":  # azurite is a .cmd file there: stop the node process under it too
            subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)], capture_output=True, check=False)
        else:
            process.terminate()
        process.wait(timeout=10)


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
