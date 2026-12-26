"""The stock agent: its prompt and tools, run by the loop in shared/agent_loop.py.

Diagram: docs/azure/python-stock-agent-architecture.svg.
"""

from pathlib import Path

from langchain_core.language_models import BaseChatModel

# MAX_ROUNDS, TokenUsage and usage_of aren't used here: the evals and the tests import them from this file.
from shared.agent_loop import MAX_ROUNDS, AgentLoop, AgentReply, Prompt, TokenUsage, read_prompt, usage_of
from stock.agent.tools import TOOL_DEFINITIONS, Clock, StockTools, utc_now

__all__ = [
    "MAX_ROUNDS", "PROMPT_VERSION", "AgentReply", "Prompt", "StockAgent", "TokenUsage", "load_prompt", "usage_of",
]

PROMPT_VERSION = "stock-v3"


class StockAgent:
    """Answers questions about S&P 500 stocks. It keeps nothing between questions.

    The app uses the released prompt. Only the evals pass another one, to try it out.
    """

    def __init__(
        self,
        model: BaseChatModel,
        model_name: str,
        tools: StockTools,
        clock: Clock = utc_now,
        prompt: Prompt | None = None,
    ) -> None:
        self._tools = tools
        prompt = prompt or Prompt(PROMPT_VERSION, load_prompt())
        self._loop = AgentLoop("StockAgent", model, model_name, TOOL_DEFINITIONS, prompt, clock)

    async def ask(self, question: str) -> AgentReply:
        """Runs the loop for one question."""
        return await self._loop.run(question, self._tools.run)


def load_prompt() -> str:
    """The stock agent's instructions, with {0} where today's date goes."""
    return read_prompt(Path(__file__).parent / "prompts" / f"{PROMPT_VERSION}.md")
