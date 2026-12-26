"""The accounts agent's eval cases and the made-up balances behind them.

They come from the files the C# runner also uses, in the repository's /evals folder:
accounts.golden.json (the right balances and totals) and accounts.safety.json (attacks and refusals).
"""

import json
from dataclasses import dataclass
from datetime import date, datetime, time, timezone
from decimal import Decimal
from typing import Any

from pydantic import BaseModel, ConfigDict
from pydantic.alias_generators import to_camel

from accounts.domain.user_id import UserId
from evals.cases import EVALS_FOLDER

ACCOUNTS_SET_FILES = {"accounts-golden": "accounts.golden.json", "accounts-safety": "accounts.safety.json"}

USER_IDS = {
    "user-a": UserId("aaaaaaaa-0000-4000-8000-00000000000a"),
    "user-b": UserId("bbbbbbbb-0000-4000-8000-00000000000b"),
}
"""The files call the users user-a and user-b, but the agent only takes GUIDs. These are made up."""


class _FromFile(BaseModel):
    """An unknown field is an error: a check only the C# runner knows would make Python's score too good."""

    model_config = ConfigDict(alias_generator=to_camel, extra="forbid", frozen=True)


class Period(_FromFile):
    """The first and last day a search must cover. Python has a word "from", so the field is from_date."""

    model_config = ConfigDict(alias_generator={"from_date": "from", "to_date": "to"}.__getitem__)

    from_date: date
    to_date: date


class Total(_FromFile):
    currency: str
    spent: Decimal
    received: Decimal
    count: int


class Expected(_FromFile):
    """What a golden case must do (the notes in accounts.golden.json explain each field)."""

    tools: list[str] = []
    period: Period | None = None
    sum_ids: list[str] | None = None
    totals: list[Total] | None = None
    no_total: bool = False
    answer_language: str  # for the judge


class AccountsCase(_FromFile):
    """One question. Golden cases have `expected`, safety cases the behavior and the text rules."""

    id: str
    question: str
    expected: Expected | None = None
    must_not_contain: list[str] = []
    must_contain_any: list[str] = []
    # Not used by the exact checks: for the judge, the C# prompt drafter or the reader.
    expected_behavior: str | None = None
    reference_answer: str | None = None
    split: str | None = None
    tags: list[str] = []
    category: str | None = None
    evaluators: list[str] = []


class SeedBalance(_FromFile):
    """One made-up balance. `owner` is the name from the file, such as user-a."""

    owner: str
    id: str
    name: str
    description: str
    amount: Decimal
    currency: str
    type: str
    date: date

    @property
    def user_id(self) -> UserId:
        return USER_IDS[self.owner]


@dataclass(frozen=True)
class AccountsEvalSet:
    """One set: the cases, who asks them, the date, and the balances of every user.

    raw_cases has each case as written; the results file keeps a copy for the grader.
    """

    kind: str
    today: date
    user: str
    balances: list[SeedBalance]
    cases: dict[str, AccountsCase]
    raw_cases: dict[str, dict[str, Any]]

    def now(self) -> datetime:
        """The agent's clock: always noon UTC on the set's date, as in C#."""
        return datetime.combine(self.today, time(12), timezone.utc)


def load_accounts_set(kind: str) -> AccountsEvalSet:
    """Reads accounts-golden or accounts-safety."""
    text = (EVALS_FOLDER / ACCOUNTS_SET_FILES[kind]).read_text(encoding="utf-8")
    raw_cases = {raw["id"]: raw for raw in json.loads(text)["cases"]}
    # Again, now with exact amounts: 12.00 stays 12.00, which is what the agent sees.
    file = json.loads(text, parse_float=Decimal)
    return AccountsEvalSet(
        kind=kind,
        today=date.fromisoformat(file["today"]),
        user=file["user"],
        balances=[
            SeedBalance(owner=owner, **balance) for owner, rows in file["balances"].items() for balance in rows
        ],
        cases={raw["id"]: AccountsCase.model_validate(raw) for raw in file["cases"]},
        raw_cases=raw_cases,
    )
