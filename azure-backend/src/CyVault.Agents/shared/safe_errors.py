"""Describes an error for the log without its message.

The message of an Azure or OpenAI error can quote the request: a table address with the user's id, a
search filter, or a tool result with balances. The type, the HTTP status and the lines of our own
code are enough to find the problem, and hold nothing about a user.
"""

import traceback
from pathlib import Path

APP_FOLDER = Path(__file__).resolve().parent.parent
MAX_CAUSES = 5


def describe(error: BaseException) -> str:
    """For example: HttpResponseError (status 403) at tools.py:71, ai_search_balances.py:64."""
    texts = []
    current: BaseException | None = error
    while current is not None and len(texts) < MAX_CAUSES:
        texts.append(_describe_one(current))
        current = current.__cause__ or current.__context__
    return "; caused by ".join(texts)


def _describe_one(error: BaseException) -> str:
    text = type(error).__name__
    status = getattr(error, "status_code", None)
    if isinstance(status, int):
        text += f" (status {status})"
    lines = [
        f"{Path(frame.filename).name}:{frame.lineno}"
        for frame in traceback.extract_tb(error.__traceback__)
        if _is_our_code(Path(frame.filename))
    ]
    return f"{text} at {', '.join(lines)}" if lines else text


def _is_our_code(file: Path) -> bool:
    # The packages are inside the app's folder too: .venv locally, .python_packages in Azure.
    if not file.is_relative_to(APP_FOLDER):
        return False
    return "site-packages" not in file.parts
