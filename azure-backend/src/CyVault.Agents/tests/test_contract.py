"""Keeps the endpoints' JSON equal to what the .NET app sends and expects.

Each contract file is one sample request and response. The C# PythonStockAgentTests and
PythonAccountsAgentTests use the same files, so a change on one side fails a test until the other side follows.
"""

import json
from pathlib import Path
from typing import Any

import pytest

from accounts.api.schemas import AccountsAnswer, AccountsQuestion
from shared.schemas import MAX_QUESTION_LENGTH
from stock.api.schemas import StockAnswer, StockQuestion


def contract(name: str) -> dict[str, Any]:
    return json.loads((Path(__file__).parent / name).read_text(encoding="utf-8"))


CASES = [
    pytest.param(contract("stock_ask_contract.json"), StockQuestion, StockAnswer, id="stock"),
    pytest.param(contract("accounts_ask_contract.json"), AccountsQuestion, AccountsAnswer, id="accounts"),
]


@pytest.mark.parametrize(("sample", "question", "answer"), CASES)
def test_the_request_and_the_response_have_exactly_these_fields(sample, question, answer) -> None:
    for model, body in ((question, sample["request"]), (answer, sample["response"])):
        parsed = model.model_validate_json(json.dumps(body))
        assert json.loads(parsed.model_dump_json(by_alias=True)) == body


@pytest.mark.parametrize(("sample", "question", "answer"), CASES)
def test_the_longest_question_is_the_team_leads(sample, question, answer) -> None:
    assert MAX_QUESTION_LENGTH == sample["maxQuestionLength"]


@pytest.mark.parametrize(("sample", "question", "answer"), CASES)
def test_the_longest_question_the_team_lead_sends_fits(sample, question, answer) -> None:
    # C# counts an emoji as 2 characters and Python as 1, so Python never counts more than C# did.
    longest_in_csharp = "\U0001f4c8" * (MAX_QUESTION_LENGTH // 2)
    body = json.dumps({**sample["request"], "question": longest_in_csharp})
    assert question.model_validate_json(body).question == longest_in_csharp
