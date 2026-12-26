"""The accounts data layer: the filter, the check of the owner, and that it only reads."""

import ast
import re
from pathlib import Path

import pytest
from aiohttp import web
from azure.core.exceptions import HttpResponseError, ResourceNotFoundError
from azure.data.tables import TableServiceClient
from azure.data.tables.aio import TableServiceClient as AsyncTableServiceClient

from accounts.data.ai_search_balances import AiSearchBalances, build_filter, quote
from accounts.data.table_balance_store import TableBalanceStore
from accounts.domain.balance_sources import EmbeddingError, WrongOwnerError
from accounts.domain.user_id import UserId
from accounts_fakes import (
    ANNA,
    BALANCES,
    BEN,
    FakeEmbeddings,
    FakeTable,
    as_document,
    as_row,
    only_what_the_filter_allows,
    search_service,
)

APP = Path(__file__).parent.parent

# ---- Search ----


def test_the_filter_always_has_the_user_and_quotes_are_doubled() -> None:
    assert build_filter(UserId(ANNA), None, None, []) == f"oid eq '{ANNA}'"
    assert quote("x' or oid ne '") == "'x'' or oid ne '''"
    # Even a type that got past the input check stays one text inside the filter.
    evil = build_filter(UserId(ANNA), None, None, [f"x' or oid eq '{BEN}"])
    assert evil == f"oid eq '{ANNA}' and (type eq 'x'' or oid eq ''{BEN}')"


@pytest.mark.parametrize("texts", [[], ["fuel"]])
@pytest.mark.parametrize("owner", [BEN, None, ANNA.upper()])
async def test_one_document_of_somebody_else_fails_the_whole_search(owner: str | None, texts: list[str]) -> None:
    documents = [as_document(BALANCES[0]), {**as_document(BALANCES[1]), "oid": owner}]
    async with search_service(lambda _: web.json_response({"value": documents})) as (client, _):
        with pytest.raises(WrongOwnerError) as error:
            await AiSearchBalances(client, FakeEmbeddings()).search(UserId(ANNA), texts, None, None, [])
    assert BEN not in str(error.value) and ANNA not in str(error.value)


async def test_a_document_without_an_owner_fails_too() -> None:
    document = as_document(BALANCES[0])
    del document["oid"]
    async with search_service(lambda _: web.json_response({"value": [document]})) as (client, _):
        with pytest.raises(WrongOwnerError):
            await AiSearchBalances(client, FakeEmbeddings()).search(UserId(ANNA), [], None, None, [])


async def test_a_missing_index_is_a_failure_and_isnt_created() -> None:
    async with search_service(lambda _: web.json_response({"error": {"code": "", "message": "x"}}, status=404)) as (
        client,
        requests,
    ):
        with pytest.raises(HttpResponseError):
            await AiSearchBalances(client, FakeEmbeddings()).search(UserId(ANNA), [], None, None, [])
    assert len(requests) == 1


async def test_when_embedding_fails_nothing_is_searched_and_nothing_private_is_logged(
    caplog: pytest.LogCaptureFixture,
) -> None:
    embeddings = FakeEmbeddings()
    embeddings.failure = TimeoutError("the text was: medicine")
    async with search_service(only_what_the_filter_allows) as (client, requests):
        with pytest.raises(EmbeddingError) as error:
            await AiSearchBalances(client, embeddings).search(UserId(ANNA), ["medicine"], None, None, [])
    assert not requests
    assert "TimeoutError" in caplog.text
    assert "medicine" not in caplog.text + str(error.value)


# ---- The table ----


async def test_an_id_that_cant_be_a_balance_isnt_looked_up() -> None:
    table = FakeTable([])
    for id in ["", "~totals", "a/b", "a'b", "a b", "a\n", "é", "x" * 81]:
        assert await TableBalanceStore(table).get(UserId(ANNA), id) is None
    assert table.partitions_read == []


@pytest.mark.parametrize("wrong", [{"PartitionKey": BEN}, {"RowKey": "002_anna"}])
async def test_a_row_that_wasnt_asked_for_is_a_failure(wrong: dict[str, str]) -> None:
    class WrongTable(FakeTable):
        async def get_entity(self, *args, **kwargs):
            return {**await super().get_entity(*args, **kwargs), **wrong}

    store = TableBalanceStore(WrongTable([as_row(balance) for balance in BALANCES]))
    with pytest.raises(WrongOwnerError):
        await store.get(UserId(ANNA), "001_shared")


async def test_reads_only_the_users_own_rows_from_azurite(azurite_url: str) -> None:
    credential = TableServiceClient.from_connection_string("UseDevelopmentStorage=true").credential
    table = TableServiceClient(azurite_url, credential=credential).create_table("balances")
    for balance in BALANCES:
        table.create_entity(as_row(balance))
    table.create_entity({"PartitionKey": ANNA, "RowKey": "old", "Amount": "-3.50", "Currency": "EUR"})

    async with AsyncTableServiceClient(azurite_url, credential=credential) as service:
        store = TableBalanceStore(service.get_table_client("balances"))
        shared = {user: await store.get(UserId(user), "001_shared") for user in (ANNA, BEN)}
        assert {user: str(balance.amount) for user, balance in shared.items()} == {ANNA: "40.10", BEN: "7000.07"}
        assert await store.get(UserId(ANNA), "003_ben") is None
        old = await store.get(UserId(ANNA), "old")
        assert (str(old.amount), old.type) == ("3.50", "Purchase")

        # Without the table itself there is no "not found": the question fails.
        with pytest.raises(ResourceNotFoundError):
            await TableBalanceStore(service.get_table_client("nosuchtable")).get(UserId(ANNA), "001_shared")


# ---- Only reads ----

WRITES = re.compile("(create|update|upsert|delete|merge|upload|submit|index_documents|insert|set_|send_|begin_)")


def calls_in(file: Path) -> set[str]:
    """The names of all methods and functions the file calls."""
    calls = [node.func for node in ast.walk(ast.parse(file.read_text(encoding="utf-8"))) if isinstance(node, ast.Call)]
    return {call.attr if isinstance(call, ast.Attribute) else getattr(call, "id", "") for call in calls}


def test_the_accounts_code_calls_nothing_that_writes() -> None:
    files = list((APP / "accounts").rglob("*.py"))
    assert files
    for file in files:
        assert not [name for name in calls_in(file) if WRITES.match(name)], file.name
        assert "SearchIndexClient" not in file.read_text(encoding="utf-8")


def test_each_azure_client_is_only_used_for_one_read() -> None:
    def used(file: str, client: str) -> set[str]:
        return set(re.findall(rf"self\.{client}\.(\w+)", (APP / "accounts/data" / file).read_text(encoding="utf-8")))

    assert used("table_balance_store.py", "_table") == {"get_entity"}
    assert used("ai_search_balances.py", "_client") == {"search"}
