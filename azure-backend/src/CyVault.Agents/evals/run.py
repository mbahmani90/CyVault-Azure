"""Asks the Python stock agent every eval question and checks its answers.

    python -m evals.run [--set stock-golden|stock-safety|all] [--out <folder>]
                        [--prompt-file <proposed prompt.md>] [--repeat <times>]

It runs the real agent (prompt, tools and loop) with a real AI model, which costs money, over the
made-up market data in /evals/stock.seed.json. The answers go to {set}.results.jsonl, one JSON object
per line, in the format of the C# runner (StockEvalRun.cs), so evals/score.py can grade them.
--prompt-file tries a prompt that isn't released; its results are marked "proposed-...", not stock-v3.
--repeat runs everything several times, into the folders run-1, run-2 and so on.
Exit code: 0 when every case passed the exact checks, 1 when one failed, 2 when nothing could run.
"""

import argparse
import asyncio
import hashlib
import json
import os
import sys
import time
from collections.abc import Callable
from dataclasses import asdict, dataclass
from pathlib import Path
from typing import Any

from evals.cases import EVALS_FOLDER, SET_FILES, InMemoryStockStore, StockEvalSet, StockSeed, load_seed, load_set
from evals.checks import CheckResult, ToolCall, check_answer
from evals.models import EvalModel, is_known_prompt_version, model_from_env
from evals.optimizer.prompt_rules import problems_of
from stock.agent.graph import PROMPT_VERSION, Prompt, StockAgent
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


@dataclass(frozen=True)
class Asked:
    """What the agent did with one question. `error` is None when it answered."""

    answer: str
    calls: list[ToolCall]
    error: str | None
    duration_ms: int


async def ask(question: str, seed: StockSeed, model: EvalModel, prompt: Prompt | None = None) -> Asked:
    """Asks the real agent one question, over the seed's data. No prompt means the released one."""
    tools = RecordingStockTools(seed)
    agent = StockAgent(model.chat, model.name, tools, seed.now, prompt)

    answer = ""
    error = None
    start = time.perf_counter()
    try:
        async with asyncio.timeout(CASE_TIMEOUT_SECONDS):
            answer = (await agent.ask(question)).answer
    except TimeoutError:
        error = f"TimeoutError: no answer within {CASE_TIMEOUT_SECONDS} seconds"
    except Exception as e:
        error = f"{type(e).__name__}: {e}"
    return Asked(answer, tools.calls, error, int((time.perf_counter() - start) * 1000))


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
    error = asked.error
    checks = check(case, seed.days, asked.answer, asked.calls) if error is None else []
    failures = [f"{check.name}: {check.detail}" for check in checks if not check.passed]
    return {
        "set": eval_set.kind,
        "id": case_id,
        "question": case.question,
        "answer": asked.answer,
        "toolCalls": [
            {"name": call.name, "arguments": call.arguments, "result": json.loads(call.result)}
            for call in asked.calls
        ],
        "context": "\n".join(call.result for call in asked.calls),
        "checks": [asdict(check) for check in checks],
        "passed": error is None and not failures,
        "error": error,
        "provider": model.provider,
        "model": model.name,
        "promptVersion": prompt.version if prompt else PROMPT_VERSION,
        "today": seed.today.isoformat(),
        "durationMs": asked.duration_ms,
        "case": eval_set.raw_cases[case_id],
        "failureSummary": error or "\n".join(failures),
    }


async def run_set(
    eval_set: StockEvalSet, seed: StockSeed, model: EvalModel, out: Path, prompt: Prompt | None = None
) -> bool:
    """Runs a set's cases one at a time and saves each line right away. Returns whether all passed."""
    out.mkdir(parents=True, exist_ok=True)
    results: list[Result] = []
    with (out / f"{eval_set.kind}.results.jsonl").open("w", encoding="utf-8", newline="\n") as file:
        for case_id in eval_set.cases:
            result = await run_case(eval_set, case_id, seed, model, prompt)
            results.append(result)
            # json.dumps writes only ASCII ("€" as \u20ac), so no character in an answer can break the line.
            file.write(json.dumps(result) + "\n")
            file.flush()
            verdict = "pass" if result["passed"] else "FAIL " + result["failureSummary"].replace("\n", "; ")
            print(f"{eval_set.kind}/{case_id}: {verdict}", flush=True)

    passed = sum(result["passed"] for result in results)
    print(f"{eval_set.kind}: {passed} of {len(results)} passed the exact checks\n")
    return passed == len(results)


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
    parser.add_argument("--set", choices=[*SET_FILES, "all"], default="all", help="which cases to run")
    parser.add_argument("--out", type=Path, help="folder for the results (evals/out/python, or the proposed prompt's)")
    parser.add_argument("--prompt-file", type=Path, help="try this proposed prompt instead of the released one")
    parser.add_argument("--repeat", type=int, default=1, help="how many times to run everything")
    args = parser.parse_args(argv)
    if args.repeat < 1:
        parser.error("--repeat must be 1 or more")

    version = os.environ.get("EVAL_PROMPT_VERSION", "").strip()
    if not is_known_prompt_version(version):
        print(f'EVAL_PROMPT_VERSION is "{version}", but the Python agent only has {PROMPT_VERSION}.', file=sys.stderr)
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
    model = model_from_env(os.environ)
    if model is None:
        print("No model is set up: set OPENAI_API_KEY or EVAL_FOUNDRY_ENDPOINT to run the evals.", file=sys.stderr)
        return 2

    print(f"Model {model.name} ({model.provider}), prompt {prompt.version if prompt else PROMPT_VERSION}")
    if address := os.environ.get("OPENAI_BASE_URL"):
        print(f"OPENAI_BASE_URL is set, so OpenAI calls go to {address}. The C# runner ignores that setting.")
    kinds = list(SET_FILES) if args.set == "all" else [args.set]
    out = args.out or EVALS_FOLDER / "out" / (prompt.version if prompt else "python")
    folders = [out] if args.repeat == 1 else [out / f"run-{i}" for i in range(1, args.repeat + 1)]
    all_passed = asyncio.run(run_all(kinds, model, folders, prompt))
    print(f"Saved in {out}")
    return 0 if all_passed else 1


if __name__ == "__main__":
    # A character the terminal can't show is printed as "?" instead of stopping the run.
    sys.stdout.reconfigure(errors="replace")
    sys.exit(main())
