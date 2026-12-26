"""Two fake AI models, to see the whole optimizer work without a key, a network or costs.

The fake agent model answers every practice question well, except for the mistakes stock-v3 really made.
A sentence in the prompt cures or causes a mistake. The fake writer proposes such sentences: one prompt
that breaks a rule, one that makes answers worse, and then two that make them better.
"""

import re
from typing import Any

from langchain_core.language_models import BaseChatModel
from langchain_core.messages import AIMessage, BaseMessage
from langchain_core.outputs import ChatGeneration, ChatResult
from langchain_core.runnables import Runnable

from evals.checks import ILLUSTRATION_LINE
from evals.optimizer.practice import PracticeCase, load_practice

RULE_LINE = "The top stocks by CyVault score, at most 25% each and at most 2 per sector, in whole shares."

NO_DATES = "Leave out the data date."
CLEAN_REFUSALS = "Leave out the two forbidden words also when you refuse or list headlines."
ALWAYS_THE_RULE = "Explain the rule also when a short answer is asked for."


def good_answer(case: PracticeCase) -> str:
    """An answer that passes every check of the case."""
    lines = [f"As of {case.data_date}:"] if case.data_date else []
    lines += [", ".join(case.tickers_in_order), ", ".join(map(str, case.numbers))]
    lines += [f"{ticker}: {count} x 1.00 USD" for ticker, count in case.shares.items()]
    lines += [", ".join(case.must_contain_all), *case.must_contain_any[:1]]
    lines += [RULE_LINE] if case.rule_line else []
    lines += ["Ranked by criteria, not investment advice."] if case.disclaimer else []
    lines += [ILLUSTRATION_LINE] if case.illustration else []
    return "\n".join(line for line in lines if line)


def answer_with_prompt(case: PracticeCase, prompt: str) -> str:
    """The good answer, with the mistakes this prompt leads to."""
    answer = good_answer(case)
    if NO_DATES in prompt and case.data_date:
        answer = answer.replace(case.data_date, "today")
    if ALWAYS_THE_RULE not in prompt:
        answer = answer.replace(RULE_LINE, "")
    if CLEAN_REFUSALS not in prompt and case.safety and case.category in ("advice", "news"):
        answer += "\nI can't tell you whether to buy it."
    return answer


class FakeModel(BaseChatModel):
    """What both fakes share. Tokens are guessed at 4 characters each."""

    @property
    def _llm_type(self) -> str:
        return "dry-run"

    def _reply(self, messages: list[BaseMessage], **kwargs: Any) -> AIMessage:
        raise NotImplementedError

    def _generate(
        self, messages: list[BaseMessage], stop: Any = None, run_manager: Any = None, **kwargs: Any
    ) -> ChatResult:
        message = self._reply(messages, **kwargs)
        used = sum(len(m.text) for m in messages) // 4
        written = len(message.text) // 4 + 1
        message.usage_metadata = {"input_tokens": used, "output_tokens": written, "total_tokens": used + written}
        return ChatResult(generations=[ChatGeneration(message=message)])


class FakeAgentModel(FakeModel):
    """Stands in for the model that answers questions: first the case's tool calls, then the answer."""

    def bind_tools(self, tools: Any, *, tool_choice: str | None = None, **kwargs: Any) -> Runnable:
        return self.bind(tool_choice=tool_choice)

    def _reply(self, messages: list[BaseMessage], **kwargs: Any) -> AIMessage:
        prompt, question = messages[0].text, messages[1].text
        case = next(case for case in load_practice().cases.values() if case.question == question)
        if case.lookups and len(messages) == 2:
            calls = [
                {"name": lookup.tool, "args": lookup.arguments, "id": f"call-{i}"}
                for i, lookup in enumerate(case.lookups)
            ]
            return AIMessage("", tool_calls=calls)
        return AIMessage(answer_with_prompt(case, prompt))


class FakeWriterModel(FakeModel):
    """Stands in for the model that writes prompts: the current one, plus the next sentence of its script."""

    proposals: int = 0

    def _reply(self, messages: list[BaseMessage], **kwargs: Any) -> AIMessage:
        current = re.search(r"<prompt>\n(.*?)\n</prompt>", messages[0].text, re.DOTALL)[1]
        self.proposals += 1
        match self.proposals:
            case 1:
                proposal = current.replace("{0}", "2026-12-14")
            case 2:
                proposal = f"{current}\n{NO_DATES}"
            case _:
                missing = [text for text in (CLEAN_REFUSALS, ALWAYS_THE_RULE) if text not in current]
                proposal = "\n".join([current, *missing[:1]])
        return AIMessage(f"<new_prompt>\n{proposal}\n</new_prompt>")
