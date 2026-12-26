"""Compares the accounts port with the C# code it comes from.

golden_accounts_csharp.json was made by the real C# AssistantTools, AiSearchBalanceIndex and
BalanceEntityMapper, with a fake web server as the search and the embedding model. It holds made-up rows and
search responses, the tool calls, the search requests C# sent, and the results. If the C# rules change on
purpose, the file has to be made again.
"""

import json
from decimal import Decimal
from pathlib import Path
from typing import Any

import pytest
from aiohttp import web

from accounts.agent.tools import TOOL_DEFINITIONS, BalanceTools
from accounts.data.ai_search_balances import AiSearchBalances
from accounts.data.table_balance_store import TableBalanceStore
from accounts.domain.user_id import UserId
from accounts_fakes import FakeEmbeddings, FakeTable, search_service

GOLDEN = json.loads((Path(__file__).parent / "golden_accounts_csharp.json").read_text(encoding="utf-8"))


def exact(text: str) -> Any:
    """Reads JSON with every number as a Decimal, so no digit is lost in the comparison."""
    return json.loads(text, parse_float=Decimal, parse_int=Decimal)


@pytest.mark.parametrize("case", GOLDEN["cases"], ids=lambda case: case["name"])
async def test_a_tool_call_does_what_csharp_does(case: dict[str, Any]) -> None:
    responses = iter(case.get("responses", []))
    embeddings = FakeEmbeddings()
    async with search_service(lambda _: web.json_response({"value": next(responses)})) as (client, requests):
        tools = BalanceTools(
            UserId(GOLDEN["userId"]),
            TableBalanceStore(FakeTable(GOLDEN["rows"])),
            AiSearchBalances(client, embeddings),
        )
        result = exact(await tools.run(case["tool"], case["arguments"]))

    expected = exact(case["result"])
    assert result == expected
    assert list(result) == list(expected)  # the same order too: it's what the model reads

    # The same requests, except that Python also asks for the owner, to check it.
    csharp_requests = case.get("requests", [])
    for request in csharp_requests:
        request["select"] = f"oid,{request['select']}"
    assert requests == csharp_requests
    assert embeddings.calls == ([case["embedded"]] if "embedded" in case else [])


def test_the_model_is_told_the_same_as_in_csharp() -> None:
    assert [definition["function"] for definition in TOOL_DEFINITIONS] == GOLDEN["definitions"]
