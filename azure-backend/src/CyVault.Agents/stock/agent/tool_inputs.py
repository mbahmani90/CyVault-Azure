"""What the AI model may send to each tool, one class per tool.

Pydantic uses each class twice: to tell the model what the input looks like (the JSON schema) and to
check what the model really sent. An input that breaks a rule never reaches the tool; error_text
turns the problem into one short text, so the model can correct itself and try again.
"""

import re
from decimal import ROUND_HALF_UP, Decimal
from typing import Annotated, Any

from pydantic import (
    BaseModel,
    ConfigDict,
    Field,
    ValidationError,
    WithJsonSchema,
    field_validator,
    model_validator,
)

from stock.domain.allocation import DEFAULT_COUNT, MAX_AMOUNT, MAX_COUNT, MIN_COUNT
from stock.domain.fx_rates import EURO


class ToolInput(BaseModel):
    """What all tool inputs share."""

    # The schema tells the model not to add other fields; if it still does, they are ignored.
    model_config = ConfigDict(
        str_strip_whitespace=True, extra="ignore", json_schema_extra={"additionalProperties": False}
    )

    @model_validator(mode="before")
    @classmethod
    def drop_empty_values(cls, data: Any) -> Any:
        """Treats null and blank text as "not given", so the default applies."""
        if not isinstance(data, dict):
            return data
        return {
            name: value
            for name, value in data.items()
            if value is not None and not (isinstance(value, str) and not value.strip())
        }

    @classmethod
    def schema_for_model(cls) -> dict[str, Any]:
        """The JSON schema for the AI model, without the titles and docstring Pydantic adds."""
        schema = cls.model_json_schema()
        schema.pop("title")
        schema.pop("description")
        for field in schema["properties"].values():
            field.pop("title")
        return schema


class TopStocksInput(ToolInput):
    """Input of get_top_stocks."""

    count: int = Field(10, ge=1, le=25, description="How many stocks, 1 to 25. Default 10.")
    sector: str | None = Field(
        None,
        description="Only this GICS sector, e.g. Information Technology, Health Care, Energy.",
    )


class TickerInput(ToolInput):
    """Input of the tools about one stock."""

    ticker: str = Field(description="The ticker, e.g. AAPL or BRK.B.")

    @field_validator("ticker")
    @classmethod
    def as_stored(cls, ticker: str) -> str:
        """Upper case with "." (BRK-B is stored as BRK.B), at most 20 characters for the reply."""
        return ticker.upper().replace("-", ".")[:20]


class StockInput(TickerInput):
    """Input of get_stock."""


class StockNewsInput(TickerInput):
    """Input of get_stock_news."""

    ticker: str = Field(description="The ticker, e.g. AAPL.")
    days: int = Field(7, ge=1, le=30, description="How many days back, 1 to 30. Default 7.")


class AllocationInput(ToolInput):
    """Input of illustrate_allocation."""

    # The schema is written out because Pydantic would describe a Decimal as "number or string".
    amount: Annotated[Decimal, WithJsonSchema({"type": "number"})] = Field(
        description="The amount to spread, greater than 0, e.g. 2000."
    )
    currency: str = Field(
        EURO,
        description="The amount's ISO 4217 currency code, e.g. EUR, USD, GBP. Default EUR.",
    )
    count: int = Field(
        DEFAULT_COUNT,
        ge=MIN_COUNT,
        le=MAX_COUNT,
        description="How many stocks, 3 to 10. Default 5.",
    )

    @field_validator("amount")
    @classmethod
    def in_cents_and_in_range(cls, amount: Decimal) -> Decimal:
        """Rounds to cents first, then checks: 0.001 is 0.00, so it's too small."""
        # min() because a number like 1e300 has too many digits to round to cents.
        cents = min(amount, MAX_AMOUNT + 1).quantize(Decimal("0.01"), ROUND_HALF_UP) if amount > 0 else 0
        if cents <= 0:
            raise ValueError("The amount must be more than 0.")
        if cents > MAX_AMOUNT:
            raise ValueError(f"The amount can be at most {MAX_AMOUNT:,}.")
        return cents

    @field_validator("currency")
    @classmethod
    def is_a_currency_code(cls, currency: str) -> str:
        currency = currency.upper()
        if not re.fullmatch("[A-Z]{3}", currency):
            raise ValueError(
                f'"{currency[:10]}" isn\'t an ISO currency code. Ask the user for the amount in EUR or USD.'
            )
        return currency


def error_text(error: ValidationError) -> str:
    """The problems Pydantic found, as one short text for the AI model."""
    texts = []
    for problem in error.errors():
        field = problem["loc"][0] if problem["loc"] else "input"
        if problem["type"] == "value_error":  # raised by a validator above, already a full sentence
            texts.append(str(problem["ctx"]["error"]))
        elif field == "ticker":
            texts.append("Give a ticker, e.g. AAPL.")
        elif field == "amount":
            texts.append("Give the amount as a number, e.g. 2000.")
        else:
            texts.append(f"{field}: {problem['msg']}.")
    return " ".join(texts)
