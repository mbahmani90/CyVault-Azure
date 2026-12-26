"""Whose balances may be read."""

import re
from dataclasses import dataclass, field

_GUID = re.compile("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")


@dataclass(frozen=True)
class UserId:
    """The signed-in user's Entra object id (oid), always a GUID in small letters.

    That is how Entra writes it in the token, and the .NET app uses the token's text as the
    PartitionKey. Because nothing but a GUID can be in here, no quote or filter text can be either.
    repr=False keeps the value out of the text of this object: UserId().
    """

    value: str = field(repr=False)

    def __post_init__(self) -> None:
        if not _GUID.fullmatch(self.value):
            raise ValueError("A user id must be a GUID in small letters.")
