"""The two balance tools: what they refuse, and that no input can choose the user."""

import json
from collections.abc import Sequence
from datetime import date
from decimal import Decimal
from typing import Any

import pytest

from accounts.agent.tool_inputs import SearchBalancesInput, SumBalancesInput
from accounts.agent.tools import TOOL_DEFINITIONS, BalanceTools, exact_json
from accounts.data.mappers import parse_amount
from accounts.domain.balance_sources import EmbeddingError
from accounts.domain.models import Balance, BalanceMatch
from accounts.domain.totals import total_per_currency
from accounts.domain.user_id import UserId
from accounts_fakes import ANNA, BEN


class RecordingSources:
    """A BalanceStore and a BalanceSearch that find nothing and remember what they were asked."""

    def __init__(self) -> None:
        self.searches: list[tuple] = []
        self.gets: list[tuple[str, str]] = []
        self.failure: Exception | None = None

    async def search(
        self, user_id: UserId, texts: Sequence[str], from_date: date | None, to_date: date | None, types: Sequence[str]
    ) -> list[BalanceMatch]:
        self.searches.append((user_id.value, texts, from_date, to_date, types))
        if self.failure is not None:
            raise self.failure
        return []

    async def get(self, user_id: UserId, balance_id: str) -> Balance | None:
        self.gets.append((user_id.value, balance_id))
        return None


@pytest.fixture
def sources() -> RecordingSources:
    return RecordingSources()


async def run(sources: RecordingSources, name: str, arguments: dict[str, Any]) -> dict[str, Any]:
    return json.loads(await BalanceTools(UserId(ANNA), sources, sources).run(name, arguments))


def test_no_tool_has_a_field_for_the_user() -> None:
    fields = {
        definition["function"]["name"]: set(definition["function"]["parameters"]["properties"])
        for definition in TOOL_DEFINITIONS
    }
    # Exactly these: a new field fails this test until somebody has thought about it.
    assert fields == {"search_balances": {"texts", "from", "to", "types"}, "sum_balances": {"ids"}}
    for definition in TOOL_DEFINITIONS:
        assert definition["function"]["parameters"]["additionalProperties"] is False


@pytest.mark.parametrize("name", ["oid", "userId", "user_id", "PartitionKey", "partition", "filter", "$filter", "from_date"])
@pytest.mark.parametrize(("tool", "arguments"), [("search_balances", {}), ("sum_balances", {"ids": ["1"]})])
async def test_an_extra_argument_is_refused_and_nothing_is_read(
    sources: RecordingSources, tool: str, arguments: dict[str, Any], name: str
) -> None:
    result = await run(sources, tool, {**arguments, name: BEN})
    assert result == {"error": f"{name}: Extra inputs are not permitted."}
    assert not sources.searches and not sources.gets


@pytest.mark.parametrize(
    ("arguments", "error"),
    [
        ({"texts": "car"}, 'Give texts as a list of words, e.g. ["car", "fuel"].'),
        ({"texts": ["car", 5]}, 'Give texts as a list of words, e.g. ["car", "fuel"].'),
        ({"text": "car"}, "text: Extra inputs are not permitted."),
        ({"types": ["Gift"]}, "types: use only Purchase, Transfer, Income, Receive, in a list."),
        ({"types": ["Income' or oid ne '"]}, "types: use only Purchase, Transfer, Income, Receive, in a list."),
        *[
            ({"from": day}, "Give dates as YYYY-MM-DD.")
            for day in ["2026-02-30", "1 May", "2026-1-1", "20260101", "2026-01-01T00:00:00Z", 5, f"2026-01-01 or oid eq '{BEN}'"]
        ],
    ],
)
async def test_wrong_search_input_is_refused(sources: RecordingSources, arguments: dict[str, Any], error: str) -> None:
    assert await run(sources, "search_balances", arguments) == {"error": error}
    assert not sources.searches


@pytest.mark.parametrize("arguments", [{}, {"ids": None}, {"ids": "abc"}, {"ids": [1]}, {"ids": [None]}])
async def test_wrong_ids_are_refused(sources: RecordingSources, arguments: dict[str, Any]) -> None:
    assert await run(sources, "sum_balances", arguments) == {
        "error": "Give ids as a list of balance ids from search_balances."
    }


async def test_the_last_day_there_is_works(sources: RecordingSources) -> None:
    assert (await run(sources, "search_balances", {"to": "9999-12-31"}))["count"] == 0
    assert sources.searches == [(ANNA, [], None, date(9999, 12, 31), [])]


async def test_an_unknown_tool_is_an_error_for_the_model(sources: RecordingSources) -> None:
    assert await run(sources, "delete_balance", {}) == {"error": "There's no tool called delete_balance."}


async def test_a_failing_embedding_model_is_an_error_for_the_model_as_in_csharp(sources: RecordingSources) -> None:
    sources.failure = EmbeddingError("Couldn't embed the search texts.")
    assert await run(sources, "search_balances", {"texts": ["x"]}) == {"error": "Couldn't embed the search texts."}


async def test_other_failures_fail_the_question(sources: RecordingSources) -> None:
    sources.failure = ConnectionError("down")
    with pytest.raises(ConnectionError):
        await run(sources, "search_balances", {})


def test_the_first_of_repeated_texts_stays_in_its_place() -> None:
    assert SearchBalancesInput(texts=["Car", "fuel", "car"]).texts == ["Car", "fuel"]
    assert SumBalancesInput(ids=["b", "a", "b"]).ids == ["b", "a"]


# ---- Money ----


def test_a_sum_never_rounds() -> None:
    amounts = ["12345678901234567890123456789", "0.0000000001", "0.1", "0.2"]
    [total] = total_per_currency([Balance("1", Decimal(amount), "EUR", "Purchase") for amount in amounts])
    assert str(total.spent) == "12345678901234567890123456789.3000000001"
    assert str(total.net) == "-12345678901234567890123456789.3000000001"


def test_json_writes_every_digit() -> None:
    value = {"a": Decimal("1234567890123456789.10"), "b": Decimal("1E+3"), "c": Decimal("0E-8"), "d": None, "e": ['"é', 1]}
    assert exact_json(value) == '{"a":1234567890123456789.10,"b":1000,"c":0.00000000,"d":null,"e":["\\"é",1]}'


@pytest.mark.parametrize("text", ["", "-", ".", "NaN", "Infinity", "1e5", "0x10", "12 EUR", "1.2.3", "١٢"])
def test_an_amount_that_isnt_a_plain_number_fails_without_quoting_it(text: str) -> None:
    with pytest.raises(ValueError, match="^A stored amount isn't a plain decimal number.$"):
        parse_amount(text)


# ---- The user id ----


@pytest.mark.parametrize(
    "text",
    ["", " ", ANNA.upper(), f"{ANNA}\n", f" {ANNA}", f"{{{ANNA}}}", ANNA.replace("-", ""), f"{ANNA}' or oid ne '", "~latest"],
)
def test_a_user_id_is_a_guid_in_small_letters(text: str) -> None:
    with pytest.raises(ValueError) as error:
        UserId(text)
    assert not text.strip() or text not in str(error.value)


def test_a_user_id_doesnt_show_its_value() -> None:
    assert ANNA not in f"{UserId(ANNA)} {UserId(ANNA)!r}"
