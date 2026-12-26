"""Asks a Python agent every eval question and checks its answers.

    python -m evals.run [--agent stock|accounts] [--set <one set>|all] [--out <folder>]
                        [--prompt-file <proposed prompt.md>] [--repeat <times>]

It runs the real agent (prompt, tools and loop) with a real AI model, which costs money, over the
made-up data in the repository's /evals folder. The answers go to {set}.results.jsonl, one JSON object
per line, in the format of the C# runner, so evals/score.py can grade them.
--agent picks the agent; this file runs the stock agent itself, accounts_run.py the accounts agent.
An accounts run never writes over older results: it stops when there are any in the folder.
--prompt-file (stock only) tries a prompt that isn't released; its results are marked "proposed-...", not stock-v3.
--repeat runs everything several times, into the folders run-1, run-2 and so on.
Exit code: 0 when every case passed the exact checks, 1 when one failed, 2 when nothing could run.
"""

import argparse
import asyncio
import hashlib
import os
import sys
from collections.abc import Callable
from pathlib import Path
from typing import Any

from accounts.agent.graph import PROMPT_VERSION as ACCOUNTS_PROMPT_VERSION
from evals.accounts_cases import ACCOUNTS_SET_FILES
from evals.accounts_run import run_all_accounts
from evals.cases import EVALS_FOLDER, SET_FILES, InMemoryStockStore, StockEvalSet, StockSeed, load_seed, load_set
from evals.checks import CheckResult, ToolCall, check_answer
from evals.models import EvalModel, embeddings_from_env, is_known_prompt_version, model_from_env
from evals.optimizer.prompt_rules import problems_of
from evals.results import CASE_TIMEOUT_SECONDS, Asked, Result, result_line, results_file, save_results, time_answer
from stock.agent.graph import PROMPT_VERSION, Prompt, StockAgent
from stock.agent.tools import StockTools

AGENT_SETS = {"stock": list(SET_FILES), "accounts": list(ACCOUNTS_SET_FILES)}


class RecordingStockTools(StockTools):
    """The real tools, remembering every call."""

    def __init__(self, seed: StockSeed) -> None:
        super().__init__(InMemoryStockStore(seed), seed.now)
        self.calls: list[ToolCall] = []

    async def run(self, name: str, arguments: dict[str, Any]) -> str:
        result = await super().run(name, arguments)
        self.calls.append(ToolCall(name, arguments, result))
        return result


async def ask(question: str, seed: StockSeed, model: EvalModel, prompt: Prompt | None = None) -> Asked:
    """Asks the real agent one question, over the seed's data. No prompt means the released one."""
    tools = RecordingStockTools(seed)
    agent = StockAgent(model.chat, model.name, tools, seed.now, prompt)
    return await time_answer(agent.ask(question), tools.calls, CASE_TIMEOUT_SECONDS)


async def run_case(
    eval_set: StockEvalSet,
    case_id: str,
    seed: StockSeed,
    model: EvalModel,
    prompt: Prompt | None = None,
    check: Callable[..., list[CheckResult]] = check_answer,
) -> Result:
    """Asks one question and returns its line for the results file.

    When the agent fails, the line has the error and no checks, and counts as failed.
    """
    case = eval_set.cases[case_id]
    asked = await ask(case.question, seed, model, prompt)
    checks = check(case, seed.days, asked.answer, asked.calls) if asked.error is None else []
    version = prompt.version if prompt else PROMPT_VERSION
    return result_line(eval_set.kind, eval_set.raw_cases[case_id], asked, checks, model, version, seed.today)


async def run_set(
    eval_set: StockEvalSet, seed: StockSeed, model: EvalModel, out: Path, prompt: Prompt | None = None
) -> bool:
    """Runs a set's cases one at a time and saves each line right away. Returns whether all passed."""

    async def run_one(case_id: str) -> Result:
        return await run_case(eval_set, case_id, seed, model, prompt)

    return await save_results(eval_set.kind, eval_set.cases, run_one, out)


async def run_all(kinds: list[str], model: EvalModel, folders: list[Path], prompt: Prompt | None = None) -> bool:
    """Runs the sets one after the other, once per folder. Returns whether every case passed."""
    seed = load_seed()
    return all([await run_set(load_set(kind), seed, model, out, prompt) for out in folders for kind in kinds])


def load_prompt_file(path: Path) -> Prompt:
    """A prompt that isn't released. Its version name has a hash of the text, so every edit gets a new one."""
    text = path.read_text(encoding="utf-8").removesuffix("\n")
    return Prompt(f"proposed-{hashlib.sha256(text.encode()).hexdigest()[:8]}", text)


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--agent", choices=list(AGENT_SETS), default="stock", help="which agent to ask")
    parser.add_argument("--set", default="all", help="stock-golden, stock-safety, accounts-golden, accounts-safety or all")
    parser.add_argument("--out", type=Path, help="folder for the results (evals/out/python or python-accounts, "
                        "or the proposed prompt's)")
    parser.add_argument("--prompt-file", type=Path, help="try this proposed stock prompt instead of the released one")
    parser.add_argument("--repeat", type=int, default=1, help="how many times to run everything")
    args = parser.parse_args(argv)
    sets = AGENT_SETS[args.agent]
    if args.set not in (*sets, "all"):
        parser.error(f"--agent {args.agent} has the sets {', '.join(sets)} and all, not {args.set}")
    if args.prompt_file and args.agent != "stock":
        parser.error("--prompt-file is for the stock agent only")
    if args.repeat < 1:
        parser.error("--repeat must be 1 or more")

    released = PROMPT_VERSION if args.agent == "stock" else ACCOUNTS_PROMPT_VERSION
    version = os.environ.get("EVAL_PROMPT_VERSION", "").strip()
    if not is_known_prompt_version(version, released):
        print(f'EVAL_PROMPT_VERSION is "{version}", but the Python agent only has {released}.', file=sys.stderr)
        return 2
    prompt = None
    if args.prompt_file:
        if not args.prompt_file.is_file():
            print(f"There's no file {args.prompt_file}.", file=sys.stderr)
            return 2
        prompt = load_prompt_file(args.prompt_file)
        if problems := problems_of(prompt.text):
            print("This prompt can't be used:", *problems, sep="\n- ", file=sys.stderr)
            return 2
    kinds = sets if args.set == "all" else [args.set]
    default_folder = "python-accounts" if args.agent == "accounts" else prompt.version if prompt else "python"
    out = args.out or EVALS_FOLDER / "out" / default_folder
    folders = [out] if args.repeat == 1 else [out / f"run-{i}" for i in range(1, args.repeat + 1)]
    if args.agent == "accounts":
        existing = [results_file(folder, kind) for folder in folders for kind in kinds]
        if existing := [str(file) for file in existing if file.exists()]:
            print("There are results already, and they are kept. Give a new folder with --out, or move:",
                  *existing, sep="\n- ", file=sys.stderr)
            return 2

    model = model_from_env(os.environ)
    if model is None:
        print("No model is set up: set OPENAI_API_KEY or EVAL_FOUNDRY_ENDPOINT to run the evals.", file=sys.stderr)
        return 2

    print(f"Model {model.name} ({model.provider}), prompt {prompt.version if prompt else released}")
    if address := os.environ.get("OPENAI_BASE_URL"):
        print(f"OPENAI_BASE_URL is set, so OpenAI calls go to {address}. The C# runner ignores that setting.")
    if args.agent == "accounts":
        embeddings = embeddings_from_env(os.environ)
        all_passed = asyncio.run(run_all_accounts(kinds, model, embeddings, folders))
    else:
        all_passed = asyncio.run(run_all(kinds, model, folders, prompt))
    print(f"Saved in {out}")
    return 0 if all_passed else 1


if __name__ == "__main__":
    # A character the terminal can't show is printed as "?" instead of stopping the run.
    sys.stdout.reconfigure(errors="replace")
    sys.exit(main())
