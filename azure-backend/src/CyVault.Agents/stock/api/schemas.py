"""The JSON of POST /api/stock/ask. camelCase on the wire, snake_case in Python."""

from typing import Annotated

from pydantic import BaseModel, ConfigDict, StringConstraints
from pydantic.alias_generators import to_camel

MAX_QUESTION_LENGTH = 2000
"""The .NET team lead's limit too (TeamLeadTools.MaxQuestionLength); tests on both sides keep them equal."""


class ApiModel(BaseModel):
    """What the request and response classes share."""

    model_config = ConfigDict(alias_generator=to_camel, populate_by_name=True, extra="forbid")


class StockQuestion(ApiModel):
    """The request body."""

    question: Annotated[
        str, StringConstraints(strip_whitespace=True, min_length=1, max_length=MAX_QUESTION_LENGTH)
    ]


class Usage(ApiModel):
    """The tokens the answer used, over all its model calls. Cached tokens are part of the input."""

    model: str
    model_calls: int
    input_tokens: int
    cached_input_tokens: int
    output_tokens: int


class StockAnswer(ApiModel):
    """The response body of a 200."""

    answer: str
    prompt_version: str
    usage: Usage


class ErrorResponse(ApiModel):
    """The response body of a 400, 401, 502 or 503: a code for programs and a message for people."""

    error: str
    message: str
