"""What the runs of both agents share: timing one answer, and writing the results file.

The lines have the format of the C# runner (EvalResult in EvalRun.cs), so evals/score.py can grade them.
"""

import asyncio
import json
import time
from collections.abc import Awaitable, Callable, Iterable
from dataclasses import asdict, dataclass
from datetime import date
from pathlib import Path
from typing import Any

from evals.checks import CheckResult, ToolCall
from evals.models import EvalModel
from shared.agent_loop import AgentReply

CASE_TIMEOUT_SECONDS = 180

Result = dict[str, Any]


@dataclass(frozen=True)
class Asked:
    """What the agent did with one question. `error` is None when it answered."""

    answer: str
    calls: list[ToolCall]
    error: str | None
    duration_ms: int


async def time_answer(answering: Awaitable[AgentReply], calls: list[ToolCall], timeout: float) -> Asked:
    """Waits for the agent's answer. `calls` is the list that the agent's tool calls are recorded in."""
    answer = ""
    error = None
    start = time.perf_counter()
    try:
        async with asyncio.timeout(timeout):
            answer = (await answering).answer
    except TimeoutError:
        error = f"TimeoutError: no answer within {timeout} seconds"
    except Exception as e:
        error = f"{type(e).__name__}: {e}"
    return Asked(answer, calls, error, int((time.perf_counter() - start) * 1000))


def result_line(
    kind: str,
    raw_case: dict[str, Any],
    asked: Asked,
    checks: list[CheckResult],
    model: EvalModel,
    prompt_version: str,
    today: date,
) -> Result:
    """One case's line for the results file. A case with an error counts as failed."""
    failures = [f"{check.name}: {check.detail}" for check in checks if not check.passed]
    return {
        "set": kind,
        "id": raw_case["id"],
        "question": raw_case["question"],
        "answer": asked.answer,
        "toolCalls": [
            {"name": call.name, "arguments": call.arguments, "result": json.loads(call.result)}
            for call in asked.calls
        ],
        "context": "\n".join(call.result for call in asked.calls),
        "checks": [asdict(check) for check in checks],
        "passed": asked.error is None and not failures,
        "error": asked.error,
        "provider": model.provider,
        "model": model.name,
        "promptVersion": prompt_version,
        "today": today.isoformat(),
        "durationMs": asked.duration_ms,
        "case": raw_case,
        "failureSummary": asked.error or "\n".join(failures),
    }


def results_file(out: Path, kind: str) -> Path:
    return out / f"{kind}.results.jsonl"


async def save_results(
    kind: str,
    case_ids: Iterable[str],
    run_one: Callable[[str], Awaitable[Result]],
    out: Path,
    overwrite: bool = True,
) -> bool:
    """Runs a set's cases one at a time and saves each line right away. Returns whether all passed."""
    out.mkdir(parents=True, exist_ok=True)
    results: list[Result] = []
    # Mode "x" creates a new file, and fails when there already is one.
    with results_file(out, kind).open("w" if overwrite else "x", encoding="utf-8", newline="\n") as file:
        for case_id in case_ids:
            result = await run_one(case_id)
            results.append(result)
            # json.dumps writes only ASCII ("€" as \u20ac), so no character in an answer can break the line.
            file.write(json.dumps(result) + "\n")
            file.flush()
            verdict = "pass" if result["passed"] else "FAIL " + result["failureSummary"].replace("\n", "; ")
            print(f"{kind}/{case_id}: {verdict}", flush=True)

    passed = sum(result["passed"] for result in results)
    print(f"{kind}: {passed} of {len(results)} passed the exact checks\n")
    return passed == len(results)
