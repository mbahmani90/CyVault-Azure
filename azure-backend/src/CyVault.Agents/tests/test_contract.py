"""Keeps the endpoint's JSON equal to what the .NET app sends and expects.

stock_ask_contract.json is one sample request and response. The C# PythonStockAgentTests use the same
file, so a change on one side fails a test until the other side follows.
"""

import json
from pathlib import Path

from stock.api.schemas import MAX_QUESTION_LENGTH, StockAnswer, StockQuestion

CONTRACT = json.loads((Path(__file__).parent / "stock_ask_contract.json").read_text(encoding="utf-8"))


def test_the_request_is_accepted() -> None:
    body = StockQuestion.model_validate_json(json.dumps(CONTRACT["request"]))
    assert body.question == CONTRACT["request"]["question"]


def test_the_response_has_exactly_these_fields() -> None:
    answer = StockAnswer.model_validate(CONTRACT["response"])
    assert json.loads(answer.model_dump_json(by_alias=True)) == CONTRACT["response"]


def test_the_longest_question_is_the_team_leads() -> None:
    assert MAX_QUESTION_LENGTH == CONTRACT["maxQuestionLength"]


def test_the_longest_question_the_team_lead_sends_fits() -> None:
    # C# counts an emoji as 2 characters and Python as 1, so Python never counts more than C# did.
    longest_in_csharp = "\U0001f4c8" * (MAX_QUESTION_LENGTH // 2)
    assert StockQuestion(question=longest_in_csharp).question == longest_in_csharp
