"""Reads the stock tables in Azure Table Storage (or Azurite, its local emulator)."""

from datetime import date

from azure.core.exceptions import ResourceNotFoundError
from azure.data.tables import TableEntity
from azure.data.tables.aio import TableClient

from stock.data.mappers import LATEST_PARTITION, to_fx_rates, to_news_item, to_stock_day
from stock.domain.fx_rates import FxRates
from stock.domain.models import StockDay, StockNewsItem


class TableStockStore:
    """The StockStore over the stockdaily and stocknews tables. It only reads them."""

    def __init__(self, daily: TableClient, news: TableClient) -> None:
        self._daily = daily
        self._news = news

    async def list_latest(self) -> list[StockDay]:
        rows = self._daily.query_entities(
            "PartitionKey eq @partition", parameters={"partition": LATEST_PARTITION}
        )
        return [to_stock_day(row) async for row in rows]

    async def get_latest(self, ticker: str) -> StockDay | None:
        row = await self._find_daily(LATEST_PARTITION, ticker)
        return None if row is None else to_stock_day(row)

    async def list_news(self, ticker: str, from_date: date) -> list[StockNewsItem]:
        # A news RowKey starts with the published date, so a date range is a RowKey range.
        rows = self._news.query_entities(
            "PartitionKey eq @ticker and RowKey ge @from_date",
            parameters={"ticker": ticker, "from_date": from_date.isoformat()},
        )
        return [to_news_item(row) async for row in rows]

    async def get_fx_rates(self) -> FxRates | None:
        row = await self._find_daily("~fx", "EUR")
        return None if row is None else to_fx_rates(row)

    async def _find_daily(self, partition_key: str, row_key: str) -> TableEntity | None:
        try:
            return await self._daily.get_entity(partition_key, row_key)
        except ResourceNotFoundError:
            return None
