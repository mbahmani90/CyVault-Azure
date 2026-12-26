"""The prompt is a copy of the C# one: this fails when the two drift apart."""

from pathlib import Path

import pytest

from stock.agent.graph import PROMPT_VERSION, load_prompt

PYTHON_FILE = Path(__file__).parent.parent / f"stock/agent/prompts/{PROMPT_VERSION}.md"
CSHARP_FILE = (
    Path(__file__).parents[2] / f"CyVault.Api/Assistant/Prompts/stock/{PROMPT_VERSION}.md"
)


@pytest.mark.skipif(not CSHARP_FILE.exists(), reason="the C# project isn't next to this one")
def test_the_prompt_is_the_same_as_the_csharp_one() -> None:
    # read_text turns every line ending into \n, so Windows and Linux checkouts compare equal.
    assert PYTHON_FILE.read_text(encoding="utf-8") == CSHARP_FILE.read_text(encoding="utf-8")


def test_the_only_placeholder_is_the_date() -> None:
    prompt = load_prompt()
    assert "Today is {0}." in prompt
    assert not {"{", "}"} & set(prompt.replace("{0}", ""))
