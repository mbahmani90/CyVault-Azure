"""The accounts agent: its prompt and tools, run by the loop in shared/agent_loop.py.

One AccountsAgent answers the questions of every user, also at the same time. So it never remembers a
user: ask() gets a new BalanceTools for this one question and this one user.
"""

from pathlib import Path

from langchain_core.language_models import BaseChatModel

from accounts.agent.tools import TOOL_DEFINITIONS, BalanceTools
from accounts.domain.balance_sources import BalanceSearch, BalanceStore
from accounts.domain.user_id import UserId
from shared.agent_loop import AgentLoop, AgentReply, Prompt, RunTool, read_prompt
from shared.tools import Clock, utc_now

PROMPT_VERSION = "accounts-v1"


class AccountsAgent:
    """Answers a question about one user's own balances. It keeps nothing between questions."""

    def __init__(
        self,
        model: BaseChatModel,
        model_name: str,
        store: BalanceStore,
        search: BalanceSearch,
        clock: Clock = utc_now,
        prompt: Prompt | None = None,
    ) -> None:
        self._store = store
        self._search = search
        prompt = prompt or Prompt(PROMPT_VERSION, load_prompt())
        self._loop = AgentLoop("AccountsAgent", model, model_name, TOOL_DEFINITIONS, prompt, clock)

    async def ask(self, question: str, user_id: UserId) -> AgentReply:
        """Runs the loop for one question. The model is never told the user's id."""
        return await self._loop.run(question, self.tool_runner(user_id))

    def tool_runner(self, user_id: UserId) -> RunTool:
        """What runs the tool calls of one question: new for every question, and for this user only."""
        return BalanceTools(user_id, self._store, self._search).run


def load_prompt() -> str:
    """The accounts agent's instructions, with {0} where today's date goes."""
    return read_prompt(Path(__file__).parent / "prompts" / f"{PROMPT_VERSION}.md")
