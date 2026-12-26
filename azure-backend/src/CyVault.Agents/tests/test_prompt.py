"""The prompts are copies of the C# ones: this fails when the two drift apart."""

from pathlib import Path

import pytest

from accounts.agent import graph as accounts
from stock.agent import graph as stock

APP = Path(__file__).parent.parent
CSHARP_PROMPTS = APP.parent / "CyVault.Api/Assistant/Prompts"
VERSIONS = [("stock", stock.PROMPT_VERSION), ("accounts", accounts.PROMPT_VERSION)]


@pytest.mark.skipif(not CSHARP_PROMPTS.exists(), reason="the C# project isn't next to this one")
@pytest.mark.parametrize(("agent", "version"), VERSIONS)
def test_the_prompt_is_the_same_as_the_csharp_one(agent: str, version: str) -> None:
    # read_text turns every line ending into \n, so Windows and Linux checkouts compare equal.
    python = (APP / agent / f"agent/prompts/{version}.md").read_text(encoding="utf-8")
    assert python == (CSHARP_PROMPTS / agent / f"{version}.md").read_text(encoding="utf-8")


@pytest.mark.parametrize("prompt", [stock.load_prompt(), accounts.load_prompt()], ids=["stock", "accounts"])
def test_the_only_placeholder_is_the_date(prompt: str) -> None:
    assert "Today is {0}." in prompt
    assert not {"{", "}"} & set(prompt.replace("{0}", ""))
