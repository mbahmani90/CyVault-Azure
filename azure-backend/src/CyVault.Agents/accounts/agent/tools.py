"""The accounts agent's two tools: what the AI model is told about them, and the code that runs them.

They only read. The names, descriptions and results are the same as in the C# AssistantTools
(accounts-tools-v1).
"""

import asyncio
import json
from decimal import Decimal
from typing import Any

from pydantic import ValidationError

from accounts.agent.tool_inputs import SearchBalancesInput, SumBalancesInput
from accounts.domain.balance_sources import BalanceSearch, BalanceStore, EmbeddingError
from accounts.domain.matching import MAX_MATCHES
from accounts.domain.totals import total_per_currency
from accounts.domain.user_id import UserId
from shared.tools import error_text, tool_definition

Result = dict[str, Any]

FIELD_HINTS = {
    "texts": "Give texts as a list of words, e.g. [\"car\", \"fuel\"].",
    "ids": "Give ids as a list of balance ids from search_balances.",
    "types": "types: use only Purchase, Transfer, Income, Receive, in a list.",
}

TOOL_DEFINITIONS: list[Result] = [
    tool_definition(
        "search_balances",
        "Finds the user's balances (purchases, income, transfers, receives). With texts, those whose name "
        "or description is close in meaning to any of them, e.g. 'car', 'fruit', 'rent', most similar "
        "first; words don't have to match: 'fruit' finds 'banana'. Each text is searched on its own and "
        "the results merged, each balance once. Without texts, all of them, newest first: use that for "
        "all spending or all income in a period. Narrow by dates and types. Returns up to 100 matches; "
        "with texts some may not fit, so check them.",
        SearchBalancesInput,
    ),
    tool_definition(
        "sum_balances",
        "Adds up the user's balances with the given ids, exactly, per currency: money spent (purchases and "
        "transfers), money received (income and receives) and the count. Use it for every total; never "
        "add numbers yourself.",
        SumBalancesInput,
    ),
]


class BalanceTools:
    """Runs the tool calls of one question, for one user.

    A new object is made for every question and is gone after it. The user is set here, by our code;
    the model's arguments never decide whose balances are read.
    """

    def __init__(self, user_id: UserId, store: BalanceStore, search: BalanceSearch) -> None:
        self._user_id = user_id
        self._store = store
        self._search = search

    async def run(self, name: str, arguments: dict[str, Any]) -> str:
        """Runs one tool call and returns its result as JSON for the model.

        The model's own mistakes come back as {"error"}, so it can correct them. So does a failing
        embedding model, as in C#: a search without texts still works then. Any other failure, such
        as storage being down, is raised and fails the whole request.
        """
        try:
            match name:
                case "search_balances":
                    result = await self._search_balances(SearchBalancesInput.model_validate(arguments))
                case "sum_balances":
                    result = await self._sum_balances(SumBalancesInput.model_validate(arguments))
                case _:
                    result = {"error": f"There's no tool called {name}."}
        except ValidationError as error:
            result = {"error": error_text(error, FIELD_HINTS)}
        except EmbeddingError as error:
            result = {"error": str(error)}
        return exact_json(result)

    async def _search_balances(self, tool_input: SearchBalancesInput) -> Result:
        from_date, to_date = tool_input.from_date, tool_input.to_date
        if from_date and to_date and from_date > to_date:
            return {"error": "from must be on or before to."}

        matches = await self._search.search(
            self._user_id, tool_input.texts, from_date, to_date, tool_input.types
        )
        note = None
        if len(matches) == MAX_MATCHES:
            note = "There may be more matches than these: search a shorter date range to see them all."
        return {
            "count": len(matches),
            "note": note,
            "matches": [
                {
                    "id": match.id,
                    "name": match.name,
                    "description": match.description,
                    "amount": match.amount,
                    "currency": match.currency,
                    "type": match.type,
                    "date": match.date.isoformat() if match.date else None,
                }
                for match in matches
            ],
        }

    async def _sum_balances(self, tool_input: SumBalancesInput) -> Result:
        ids = tool_input.ids
        # From the table, not the search index: the index is a copy and may be a moment behind.
        found = await asyncio.gather(*(self._store.get(self._user_id, id) for id in ids))
        totals = total_per_currency(balance for balance in found if balance is not None)
        return {
            "totals": [
                {
                    "currency": total.currency,
                    "spent": total.spent,
                    "received": total.received,
                    "net": total.net,
                    "count": total.count,
                }
                for total in totals
            ],
            "notFound": [id for id, balance in zip(ids, found) if balance is None],
        }


def exact_json(value: Any) -> str:
    """Compact JSON that writes a Decimal digit by digit, never through a float.

    Python's json module can't write a Decimal. Fields that are None are written as null, as in C#.
    """
    if isinstance(value, Decimal):
        return f"{value:f}"
    if isinstance(value, dict):
        return "{" + ",".join(f"{exact_json(key)}:{exact_json(item)}" for key, item in value.items()) + "}"
    if isinstance(value, list):
        return "[" + ",".join(exact_json(item) for item in value) + "]"
    return json.dumps(value, ensure_ascii=False)
