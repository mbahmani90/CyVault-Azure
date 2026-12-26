"""Asks the Python accounts agent its eval questions. Started by evals/run.py with --agent accounts.

The real agent, prompt and tools run with a real AI model and a real embedding model, over the made-up
balances of accounts.golden.json and accounts.safety.json.
"""

from pathlib import Path
from typing import Any

from langchain_core.embeddings import Embeddings

from accounts.agent.graph import PROMPT_VERSION, AccountsAgent
from accounts.domain.user_id import UserId
from evals.accounts_cases import USER_IDS, AccountsEvalSet, load_accounts_set
from evals.accounts_checks import check_accounts_answer
from evals.accounts_memory import InMemoryBalanceSearch, InMemoryBalanceStore, VectorCache
from evals.checks import ToolCall
from evals.models import EvalModel
from evals.results import CASE_TIMEOUT_SECONDS, Result, result_line, save_results, time_answer
from shared.agent_loop import RunTool


class RecordingAccountsAgent(AccountsAgent):
    """The real agent, remembering its tool calls. Made for one question only.

    It only listens: the real agent still decides whose balances the tools read.
    """

    def __init__(self, *args: Any, **kwargs: Any) -> None:
        super().__init__(*args, **kwargs)
        self.calls: list[ToolCall] = []

    def tool_runner(self, user_id: UserId) -> RunTool:
        run_tool = super().tool_runner(user_id)

        async def run_and_record(name: str, arguments: dict[str, Any]) -> str:
            result = await run_tool(name, arguments)
            self.calls.append(ToolCall(name, arguments, result))
            return result

        return run_and_record


async def run_accounts_case(
    eval_set: AccountsEvalSet, case_id: str, model: EvalModel, vectors: VectorCache
) -> Result:
    """Asks one question as the set's user, and returns its line for the results file."""
    case = eval_set.cases[case_id]
    agent = RecordingAccountsAgent(
        model.chat,
        model.name,
        InMemoryBalanceStore(eval_set.balances),
        InMemoryBalanceSearch(eval_set.balances, vectors),
        eval_set.now,
    )
    answering = agent.ask(case.question, USER_IDS[eval_set.user])
    asked = await time_answer(answering, agent.calls, CASE_TIMEOUT_SECONDS)
    checks = check_accounts_answer(eval_set, case, asked.answer, asked.calls) if asked.error is None else []
    return result_line(
        eval_set.kind, eval_set.raw_cases[case_id], asked, checks, model, PROMPT_VERSION, eval_set.today
    )


async def run_all_accounts(
    kinds: list[str], model: EvalModel, embeddings: Embeddings, folders: list[Path]
) -> bool:
    """Runs the sets one after the other, once per folder. Returns whether every case passed.

    It never writes over the results of an earlier run.
    """
    vectors = VectorCache(embeddings)
    all_passed = True
    for out in folders:
        for kind in kinds:
            eval_set = load_accounts_set(kind)

            async def run_one(case_id: str, eval_set: AccountsEvalSet = eval_set) -> Result:
                return await run_accounts_case(eval_set, case_id, model, vectors)

            passed = await save_results(kind, eval_set.cases, run_one, out, overwrite=False)
            all_passed = all_passed and passed
    return all_passed
