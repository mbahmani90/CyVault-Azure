"""The JSON of POST /api/stock/ask. The parts both endpoints have are in shared/schemas.py."""

from shared.schemas import MAX_QUESTION_LENGTH, AgentAnswer, ApiModel, ErrorResponse, QuestionText, Usage

__all__ = ["MAX_QUESTION_LENGTH", "ErrorResponse", "StockAnswer", "StockQuestion", "Usage"]


class StockQuestion(ApiModel):
    """The request body."""

    question: QuestionText


class StockAnswer(AgentAnswer):
    """The response body of a 200."""
