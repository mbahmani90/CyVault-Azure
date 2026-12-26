"""Reads the balances table in Azure Table Storage (or Azurite, its local emulator)."""

import re

from azure.core.exceptions import ResourceNotFoundError
from azure.data.tables.aio import TableClient

from accounts.data.mappers import to_balance
from accounts.domain.balance_sources import WrongOwnerError
from accounts.domain.models import Balance
from accounts.domain.user_id import UserId

COLUMNS = ["PartitionKey", "RowKey", "Amount", "Currency", "Type"]
"""Only what a total needs: names and descriptions stay in the table."""


class TableBalanceStore:
    """The BalanceStore over the balances table. It only reads.

    A user's balances are the rows with their id as PartitionKey, and that key always comes from
    user_id. So the id of someone else's balance is simply not found.
    """

    def __init__(self, table: TableClient) -> None:
        self._table = table

    async def get(self, user_id: UserId, balance_id: str) -> Balance | None:
        # The .NET app only makes ids like this (BalanceKey), so nothing else is worth a request.
        if not re.fullmatch("[A-Za-z0-9_-]{1,80}", balance_id):
            return None
        try:
            row = await self._table.get_entity(user_id.value, balance_id, select=COLUMNS)
        except ResourceNotFoundError as error:
            # Only "no such row" means not found; without the table itself, the question must fail.
            if getattr(error, "error_code", None) == "TableNotFound":
                raise
            return None
        # Storage can't return another row than the one asked for. If it ever did, stop here.
        if row["PartitionKey"] != user_id.value or row["RowKey"] != balance_id:
            raise WrongOwnerError("The table returned a row that wasn't asked for.")
        return to_balance(row)
