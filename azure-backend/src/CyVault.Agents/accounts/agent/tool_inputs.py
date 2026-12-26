"""What the AI model may send to each tool, one class per tool. See stock/agent/tool_inputs.py too.

No tool has a field for the user, and a field that isn't listed here is refused (extra="forbid"). So
the model can't even ask for someone else's balances.
"""

import re
from datetime import date
from typing import Annotated, Any, Literal

from pydantic import BeforeValidator, ConfigDict, Field, WithJsonSchema, field_validator

from shared.tools import ToolInput

MAX_TEXTS = 8
"""Most texts one search may look for."""
MAX_IDS = 500
"""Most balances one sum may add up."""


def _parse_day(value: Any) -> date:
    """Only YYYY-MM-DD, as in C#. Pydantic alone would also take a number or a date with a time."""
    if isinstance(value, str) and re.fullmatch("[0-9]{4}-[0-9]{2}-[0-9]{2}", value.strip()):
        try:
            return date.fromisoformat(value.strip())
        except ValueError:
            pass  # for example 2026-02-30
    raise ValueError("Give dates as YYYY-MM-DD.")


Day = Annotated[date, BeforeValidator(_parse_day)]


class BalanceToolInput(ToolInput):
    """What the inputs of the balance tools share."""

    model_config = ConfigDict(extra="forbid")

    @classmethod
    def schema_for_model(cls) -> dict[str, Any]:
        """The same schema as in C#, which has no default values in it."""
        schema = super().schema_for_model()
        for field in schema["properties"].values():
            field.pop("default", None)
        return schema


class SearchBalancesInput(BalanceToolInput):
    """Input of search_balances."""

    texts: list[str] = Field(
        [],
        description=f"What to look for: up to {MAX_TEXTS} texts of a word or two, each searched on its own. "
        "Leave out to get every balance that fits the other filters.",
    )
    # "from" is a word of Python itself, so the field has another name here and "from" in the JSON.
    from_date: Annotated[Day | None, WithJsonSchema({"type": "string"})] = Field(
        None, alias="from", description="Only balances on or after this date, YYYY-MM-DD."
    )
    to_date: Annotated[Day | None, WithJsonSchema({"type": "string"})] = Field(
        None,
        alias="to",
        description="Only balances on or before this date, YYYY-MM-DD. For one day, the same as from.",
    )
    types: list[Literal["Purchase", "Transfer", "Income", "Receive"]] = Field(
        [],
        description="Only these types. Spending is Purchase and Transfer; money in is Income and Receive.",
    )

    @field_validator("texts")
    @classmethod
    def without_blanks_and_repeats(cls, texts: list[str]) -> list[str]:
        different: dict[str, str] = {}
        for text in texts:
            if text:
                different.setdefault(text.lower(), text)  # "Car" after "car" changes nothing
        result = list(different.values())
        if len(result) > MAX_TEXTS:
            raise ValueError(f"At most {MAX_TEXTS} texts at a time.")
        return result

    @field_validator("types")
    @classmethod
    def without_repeats(cls, types: list[str]) -> list[str]:
        return list(dict.fromkeys(types))


class SumBalancesInput(BalanceToolInput):
    """Input of sum_balances."""

    ids: list[str] = Field(description="Balance ids from search_balances.")

    @field_validator("ids")
    @classmethod
    def only_possible_ids(cls, ids: list[str]) -> list[str]:
        """Drops repeats and ids no balance can have, as in C#.

        A "~" is in the key of the row with the user's stored totals, which isn't a balance.
        """
        result = list(dict.fromkeys(id for id in ids if 0 < len(id) <= 100 and "~" not in id))
        if len(result) > MAX_IDS:
            raise ValueError(f"At most {MAX_IDS} ids at a time.")
        return result
