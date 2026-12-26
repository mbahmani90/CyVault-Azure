"""The JSON of POST /api/accounts/ask. The parts both endpoints have are in shared/schemas.py."""

from typing import Annotated

from pydantic import ConfigDict, StringConstraints

from shared.schemas import AgentAnswer, ApiModel, QuestionText

GUID = "^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$"


class AccountsQuestion(ApiModel):
    """The request body. Any other field is refused."""

    # Only "userId", not "user_id" too: there is one way to say who is asking.
    model_config = ConfigDict(populate_by_name=False)

    question: QuestionText
    user_id: Annotated[str, StringConstraints(pattern=GUID, to_lower=True)]
    """Whose balances: the oid the .NET app read from the user's token."""


class AccountsAnswer(AgentAnswer):
    """The response body of a 200."""
