"""What the tools of both agents have in common: the input checks, the definitions and the JSON."""

import json
from collections.abc import Callable, Mapping
from datetime import datetime, timezone
from decimal import Decimal
from typing import Any

from pydantic import BaseModel, ConfigDict, ValidationError, model_validator

Clock = Callable[[], datetime]


def utc_now() -> datetime:
    """The real clock; the tests pass a fixed one instead."""
    return datetime.now(timezone.utc)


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


def tool_definition(name: str, description: str, input_type: type[ToolInput]) -> dict[str, Any]:
    """One tool in the format the OpenAI API expects."""
    return {
        "type": "function",
        "function": {
            "name": name,
            "description": description,
            "parameters": input_type.schema_for_model(),
        },
    }


def error_text(error: ValidationError, hints: Mapping[str, str]) -> str:
    """The problems Pydantic found, as one short text for the AI model.

    hints has a clearer sentence for some fields, by field name.
    """
    texts = []
    for problem in error.errors():
        field = problem["loc"][0] if problem["loc"] else "input"
        if problem["type"] == "value_error":  # raised by our own validator, already a full sentence
            texts.append(str(problem["ctx"]["error"]))
        elif field in hints:
            texts.append(hints[field])
        else:
            texts.append(f"{field}: {problem['msg']}.")
    return " ".join(texts)


def to_json(value: Any) -> str:
    """Compact JSON. Fields that are None are left out and whole numbers have no ".0", as in C#."""
    return json.dumps(_clean(value), ensure_ascii=False, separators=(",", ":"))


def _clean(value: Any) -> Any:
    if isinstance(value, dict):
        return {key: _clean(item) for key, item in value.items() if item is not None}
    if isinstance(value, list):
        return [_clean(item) for item in value]
    if isinstance(value, (float, Decimal)):
        return int(value) if value == int(value) else float(value)
    return value
