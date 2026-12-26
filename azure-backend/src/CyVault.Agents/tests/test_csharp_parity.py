"""Compares this port with the C# code it comes from.

golden_csharp.json holds made-up stock data, tool calls on it, and what the C# StockAgentTools
(stock-v3) returned for them. If the C# rules change on purpose, the file has to be made again.
"""

import json
from datetime import date, datetime
from pathlib import Path
from typing import Any

import pytest

from fakes import FakeStockStore, fixed_clock
from stock.agent.tools import TOOL_DEFINITIONS, StockTools
from stock.domain.fx_rates import FxRates
from stock.domain.models import StockDay, StockMetrics, StockNewsItem, StockScore

GOLDEN = json.loads((Path(__file__).parent / "golden_csharp.json").read_text(encoding="utf-8"))


def load_store(name: str) -> FakeStockStore:
    data = GOLDEN["stores"][name]
    store = FakeStockStore()
    store.days = [
        StockDay(
            **{
                **day,
                "date": date.fromisoformat(day["date"]),
                "metrics": StockMetrics(**day["metrics"]),
                "score": StockScore(*day["score"]),
            }
        )
        for day in data["days"]
    ]
    store.news = [
        StockNewsItem(
            **{**item, "published_at": datetime.fromisoformat(item["published_at"])}, source="AP", url="u"
        )
        for item in data["news"]
    ]
    if data["fx"]:
        store.fx_rates = FxRates(date.fromisoformat(data["fx"]["date"]), data["fx"]["per_euro"])
    return store


@pytest.mark.parametrize("case", GOLDEN["cases"], ids=lambda case: f"{case['store']}-{case['tool']}")
async def test_a_tool_call_returns_what_csharp_returns(case: dict[str, Any]) -> None:
    result = json.loads(
        await StockTools(load_store(case["store"]), fixed_clock).run(case["tool"], case["arguments"])
    )
    assert result == case["result"]
    assert list(result) == list(case["result"])  # the same order too: it's what the model reads


@pytest.mark.parametrize("index", range(4))
def test_the_model_is_told_the_same_as_in_csharp(index: int) -> None:
    python, csharp = TOOL_DEFINITIONS[index]["function"], GOLDEN["definitions"][index]

    assert (python["name"], python["description"]) == (csharp["name"], csharp["description"])
    assert python["parameters"].get("required") == csharp["parameters"].get("required")
    python_fields = python["parameters"]["properties"]
    csharp_fields = csharp["parameters"]["properties"]
    assert {name: field["description"] for name, field in python_fields.items()} == {
        name: field["description"] for name, field in csharp_fields.items()
    }
