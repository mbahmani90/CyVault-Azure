"""Counts the model calls of an optimizer run, stops it at its limit, and works out what it costs."""

from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import regex
from langchain_core.callbacks import BaseCallbackHandler
from langchain_core.outputs import LLMResult

from stock.agent.graph import TokenUsage, usage_of

PRICES_FILE = Path(__file__).resolve().parents[4] / "infra" / "resources.bicep"
"""Where the backend's model prices are, in USD per million tokens (OpenAI's list prices)."""


class BudgetSpent(Exception):
    """The run used up its model calls. No call is made after this."""


@dataclass(frozen=True)
class Price:
    """USD per million tokens."""

    input: float
    cached_input: float
    output: float

    def of(self, usage: TokenUsage) -> float:
        new_input = usage.input_tokens - usage.cached_input_tokens
        cost = new_input * self.input + usage.cached_input_tokens * self.cached_input
        return (cost + usage.output_tokens * self.output) / 1_000_000


def price_of(model: str) -> Price | None:
    """The model's price from the Bicep file; None when it isn't listed there."""
    amount = r"'([\d.]+)'"
    found = regex.search(
        rf"id: '{regex.escape(model)}',[^}}]*?pricing: {{ input: {amount}, cachedInput: {amount}, output: {amount} }}",
        PRICES_FILE.read_text(encoding="utf-8"),
    )
    return Price(*map(float, found.groups())) if found else None


@dataclass
class Budget:
    """The most model calls a run may make, shared by all its models."""

    max_calls: int
    calls: int = 0
    errors: int = 0

    @property
    def left(self) -> int:
        return self.max_calls - self.calls


@dataclass(eq=False)
class Meter(BaseCallbackHandler):
    """Watches one model: LangChain tells it about every call, before and after.

    It refuses a call over the budget by raising, before anything is sent. A call the client repeats by
    itself, because the model was busy, counts once.
    """

    budget: Budget
    price: Price
    calls: int = 0
    usage: TokenUsage = field(default_factory=TokenUsage)

    raise_error = True  # else LangChain only logs BudgetSpent and makes the call anyway
    run_inline = True

    @property
    def cost(self) -> float:
        return self.price.of(self.usage)

    def on_chat_model_start(self, *args: Any, **kwargs: Any) -> None:
        if self.budget.left <= 0:
            raise BudgetSpent(f"all {self.budget.max_calls} model calls are used")
        self.budget.calls += 1
        self.calls += 1

    def on_llm_end(self, response: LLMResult, **kwargs: Any) -> None:
        self.usage += usage_of(response.generations[0][0].message)

    def on_llm_error(self, error: BaseException, **kwargs: Any) -> None:
        self.budget.errors += 1


# What a run takes. The results files have no tokens, so these come from their text (15 cases of stock-v3 in
# evals/out/python): 1.9 calls per question and, at 4 characters per token, 1850 tokens in and 50 out per
# call. Rounded up, because digits take more tokens and a proposed prompt may be longer.
CALLS_PER_QUESTION = 2
TASK_CALL = TokenUsage(input_tokens=2500, output_tokens=150)
# Not measured: the prompt, the rules and a few answers in; a whole new prompt and hidden reasoning out.
REFLECTION_CALL = TokenUsage(input_tokens=4000, output_tokens=5000)

MINIBATCH = 4
"""Training questions per round: enough to show a pattern, few enough to be cheap."""


@dataclass(frozen=True)
class Plan:
    """How a run divides its model calls."""

    training: int
    """How many training questions there are."""
    validation: int

    @property
    def baseline(self) -> int:
        """Calls for the current prompt's validation score, which comes first."""
        return self.validation * CALLS_PER_QUESTION

    @property
    def round(self) -> int:
        """Calls to try one proposal on a minibatch: the old prompt, the new one and the writing of it."""
        return 2 * MINIBATCH * CALLS_PER_QUESTION + 1

    @property
    def largest_round(self) -> int:
        """A round whose proposal needed a second try and went on to the validation questions."""
        return self.round + 1 + self.validation * CALLS_PER_QUESTION

    @property
    def final(self) -> int:
        """Calls kept for the end: both prompts on every practice question."""
        return 2 * (self.training + self.validation) * CALLS_PER_QUESTION

    @property
    def smallest_budget(self) -> int:
        return self.baseline + self.largest_round + self.final


def estimate(plan: Plan, max_calls: int, task: Price, reflection: Price) -> str:
    """What a run with this limit is expected to use, as text. Assumes the most rounds, so it's on the high side."""
    rounds = (max_calls - plan.baseline - plan.final) // plan.round
    task_calls = max_calls - rounds
    task_cost = task_calls * task.of(TASK_CALL)
    reflection_cost = rounds * reflection.of(REFLECTION_CALL)
    tokens_in = task_calls * TASK_CALL.input_tokens + rounds * REFLECTION_CALL.input_tokens
    tokens_out = task_calls * TASK_CALL.output_tokens + rounds * REFLECTION_CALL.output_tokens
    return (
        f"At most {max_calls} model calls: about {task_calls} by the agent and {rounds} to write prompts.\n"
        f"About {tokens_in:,} tokens in and {tokens_out:,} out.\n"
        f"About ${task_cost + reflection_cost:.2f}: ${task_cost:.2f} for the agent, ${reflection_cost:.2f} for "
        "writing prompts. An estimate, not a limit: only the number of calls is limited."
    )
