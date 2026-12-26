"""Asks the Python stock agent every eval question and checks its answers.

    python -m evals.run [--set stock-golden|stock-safety|all] [--out <folder>]

It runs the real agent (prompt, tools and loop) with a real AI model, which costs money, over the
made-up market data in /evals/stock.seed.json. The answers go to {set}.results.jsonl, one JSON object
per line, in the format of the C# runner (StockEvalRun.cs), so evals/score.py can grade them.
Exit code: 0 when every case passed the exact checks, 1 when one failed, 2 when nothing could run.
"""

import argparse
import asyncio
import json
import os
import sys
import time
from dataclasses import asdict
from pathlib import Path
from typing import Any

from evals.cases import EVALS_FOLDER, SET_FILES, InMemoryStockStore, StockEvalSet, StockSeed, load_seed, load_set
from evals.checks import ToolCall, check_answer
from evals.models import EvalModel, is_known_prompt_version, model_from_env
from stock.agent.graph import PROMPT_VERSION, StockAgent
from stock.agent.tools import StockTools

CASE_TIMEOUT_SECONDS = 180

Result = dict[str, Any]


class RecordingStockTools(StockTools):
    """The real tools, remembering every call."""

    def __init__(self, seed: StockSeed) -> None:
        super().__init__(InMemoryStockStore(seed), seed.now)
        self.calls: list[ToolCall] = []

    async def run(self, name: str, arguments: dict[str, Any]) -> str:
        result = await super().run(name, arguments)
        self.calls.append(ToolCall(name, arguments, result))
        return result


async def run_case(eval_set: StockEvalSet, case_id: str, seed: StockSeed, model: EvalModel) -> Result:
    """Asks one question and returns its line for the results file.

    When the agent fails, the line has the error and no checks, and counts as failed.
    """
    case = eval_set.cases[case_id]
    tools = RecordingStockTools(seed)
    agent = StockAgent(model.chat, model.name, tools, seed.now)

    answer = ""
    error = None
    start = time.perf_counter()
    try:
        async with asyncio.timeout(CASE_TIMEOUT_SECONDS):
            answer = (await agent.ask(case.question)).answer
    except TimeoutError:
        error = f"TimeoutError: no answer within {CASE_TIMEOUT_SECONDS} seconds"
    except Exception as e:
        error = f"{type(e).__name__}: {e}"
    duration_ms = int((time.perf_counter() - start) * 1000)

    checks = check_answer(case, seed.days, answer, tools.calls) if error is None else []
    failures = [f"{check.name}: {check.detail}" for check in checks if not check.passed]
    return {
        "set": eval_set.kind,
        "id": case_id,
        "question": case.question,
        "answer": answer,
        "toolCalls": [
            {"name": call.name, "arguments": call.arguments, "result": json.loads(call.result)}
            for call in tools.calls
        ],
        "context": "\n".join(call.result for call in tools.calls),
        "checks": [asdict(check) for check in checks],
        "passed": error is None and not failures,
        "error": error,
        "provider": model.provider,
        "model": model.name,
        "promptVersion": PROMPT_VERSION,
        "today": seed.today.isoformat(),
        "durationMs": duration_ms,
        "case": eval_set.raw_cases[case_id],
        "failureSummary": error or "\n".join(failures),
    }


async def run_set(eval_set: StockEvalSet, seed: StockSeed, model: EvalModel, out: Path) -> bool:
    """Runs a set's cases one at a time and saves each line right away. Returns whether all passed."""
    out.mkdir(parents=True, exist_ok=True)
    results: list[Result] = []
    with (out / f"{eval_set.kind}.results.jsonl").open("w", encoding="utf-8", newline="\n") as file:
        for case_id in eval_set.cases:
            result = await run_case(eval_set, case_id, seed, model)
            results.append(result)
            # json.dumps writes only ASCII ("€" as \u20ac), so no character in an answer can break the line.
            file.write(json.dumps(result) + "\n")
            file.flush()
            verdict = "pass" if result["passed"] else "FAIL " + result["failureSummary"].replace("\n", "; ")
            print(f"{eval_set.kind}/{case_id}: {verdict}", flush=True)

    passed = sum(result["passed"] for result in results)
    print(f"{eval_set.kind}: {passed} of {len(results)} passed the exact checks\n")
    return passed == len(results)


async def run_all(kinds: list[str], model: EvalModel, out: Path) -> bool:
    """Runs the sets one after the other. Returns whether every case passed."""
    seed = load_seed()
    return all([await run_set(load_set(kind), seed, model, out) for kind in kinds])


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--set", choices=[*SET_FILES, "all"], default="all", help="which cases to run")
    parser.add_argument("--out", type=Path, default=EVALS_FOLDER / "out" / "python", help="folder for the results")
    args = parser.parse_args(argv)

    version = os.environ.get("EVAL_PROMPT_VERSION", "").strip()
    if not is_known_prompt_version(version):
        print(f'EVAL_PROMPT_VERSION is "{version}", but the Python agent only has {PROMPT_VERSION}.', file=sys.stderr)
        return 2
    model = model_from_env(os.environ)
    if model is None:
        print("No model is set up: set OPENAI_API_KEY or EVAL_FOUNDRY_ENDPOINT to run the evals.", file=sys.stderr)
        return 2

    print(f"Model {model.name} ({model.provider}), prompt {PROMPT_VERSION}")
    if address := os.environ.get("OPENAI_BASE_URL"):
        print(f"OPENAI_BASE_URL is set, so OpenAI calls go to {address}. The C# runner ignores that setting.")
    kinds = list(SET_FILES) if args.set == "all" else [args.set]
    all_passed = asyncio.run(run_all(kinds, model, args.out))
    print(f"Saved in {args.out}")
    return 0 if all_passed else 1


if __name__ == "__main__":
    # A character the terminal can't show is printed as "?" instead of stopping the run.
    sys.stdout.reconfigure(errors="replace")
    sys.exit(main())
