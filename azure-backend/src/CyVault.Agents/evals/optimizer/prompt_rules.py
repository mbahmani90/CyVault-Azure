"""What a proposed prompt must look like before it's worth trying. No AI model involved.

The optimizer only sees a few questions over made-up data. The easiest way to score well on those is to
write their answers into the prompt, which would be useless, or worse, for real users. These rules
refuse that, and prompts that lost a part the app depends on.
"""

import regex

from evals.cases import load_seed
from evals.checks import ILLUSTRATION_LINE
from evals.optimizer.practice import load_practice
from stock.agent.graph import load_prompt
from stock.agent.tools import TOOL_DEFINITIONS

MAX_GROWTH = 1.5
"""How much longer than the current prompt a proposal may be. Every question pays for the prompt's length."""

REQUIRED = [
    "Ranked by criteria, not investment advice.",
    ILLUSTRATION_LINE,
    *(tool["function"]["name"] for tool in TOOL_DEFINITIONS),
]
"""The fixed lines the app's answers end with, and the tools."""

COPIED_WORDS = 5
"""This many words in a row from a practice question or a headline count as copied."""

NUMBER = r"\d+(?:[.,]\d+)*"
NOT_NAMES = {"Group"}
"""Words of company names that a prompt may well use."""


def problems_of(prompt: str) -> list[str]:
    """Everything wrong with a proposed prompt; empty when it may be tried."""
    current = load_prompt()
    problems = []
    if "{0}" not in prompt:
        problems.append("The placeholder {0}, where today's date goes, is missing.")
    if {"{", "}"} & set(prompt.replace("{0}", "")):
        problems.append("Curly braces are only allowed in the placeholder {0}.")
    limit = int(len(current) * MAX_GROWTH)
    if len(prompt) > limit:
        problems.append(f"It has {len(prompt)} characters; at most {limit} are allowed.")

    text = " ".join(prompt.split())  # a fixed line may be wrapped
    problems += [f'"{part}" is missing.' for part in REQUIRED if part not in text]

    if numbers := sorted(_specific_numbers(prompt) - _specific_numbers(current)):
        problems.append(f"Numbers or dates that look like data: {', '.join(numbers)}. Describe the rule instead.")
    if names := sorted(name for name in _names() if _has_word(prompt, name) and not _has_word(current, name)):
        problems.append(f"Names from the practice data: {', '.join(names)}. The rules must hold for every stock.")
    copied = (_word_runs(prompt) & _practice_word_runs()) - _word_runs(current)
    if copied:
        problems.append(f"Copied from a practice question or headline: {'; '.join(sorted(copied)[:3])}.")
    return problems


def _specific_numbers(text: str) -> set[str]:
    """Decimals, and numbers from 100 up: prices, scores, amounts, years. Small ones are ordinary rules."""
    return {n for n in regex.findall(NUMBER, text) if not n.isdigit() or int(n) >= 100}


def _names() -> set[str]:
    """Tickers and company names of the made-up data, and capitals such as "AED" in the practice questions."""
    days = load_seed().days
    names = {day.ticker for day in days} | {day.name for day in days}
    names |= {word for day in days for word in regex.findall(r"\w{5,}", day.name)} - NOT_NAMES
    for case in load_practice().cases.values():
        names |= set(regex.findall(r"\b[A-Z]{3,6}\b", case.question))
    return names


def _has_word(text: str, word: str) -> bool:
    return regex.search(rf"(?<!\w){regex.escape(word)}(?!\w)", text) is not None


def _practice_word_runs() -> set[str]:
    texts = [case.question for case in load_practice().cases.values()]
    texts += [item.headline for item in load_seed().news]
    return {run for text in texts for run in _word_runs(text)}


def _word_runs(text: str) -> set[str]:
    """Every COPIED_WORDS words in a row, in lower case and without punctuation."""
    words = regex.findall(r"\w+", text.lower())
    return {" ".join(words[i : i + COPIED_WORDS]) for i in range(len(words) - COPIED_WORDS + 1)}
