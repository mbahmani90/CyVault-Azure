"""Compares two graded runs of the stock agent's evals: the C# agent and the Python one.

    python evals/compare.py [evals/out/csharp] [evals/out/python] [--report evals/out/comparison.md]

Each folder needs, for stock-golden and stock-safety, the runner's {set}.results.jsonl and what
evals/score.py wrote next to it. Prints a short Markdown report and saves it. Makes no model calls.

Exit code: 0 for a fair comparison; 1 when the two runs used different models, prompts, cases or
graders (the report starts with a warning); 2 when results or grades are missing (no report).
"""

from __future__ import annotations

import argparse
import json
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import Any

OUT = Path(__file__).parent / "out"
SETS = ("stock-golden", "stock-safety")


class Incomplete(Exception):
    """A folder doesn't have the results and grades of every case."""


@dataclass(frozen=True)
class GradedCase:
    """One case of one run: the runner's line and score.py's verdict on it."""

    result: dict[str, Any]
    passed: bool
    failures: list[str]
    graders: frozenset[str]


Run = dict[str, dict[str, GradedCase]]
"""One side of the comparison: set name -> case id -> graded case."""


# ---------------------------------------------------------------- reading

def load_run(folder: Path) -> Run:
    return {kind: load_set(folder, kind) for kind in SETS}


def load_set(folder: Path, kind: str) -> dict[str, GradedCase]:
    """One set's graded cases, by id. Raises Incomplete when anything is missing."""
    results = {result["id"]: result for result in _read_lines(folder / f"{kind}.results.jsonl")}
    if not results:
        raise Incomplete(f"No {kind} results in {folder}: run the evals first.")

    scores_file = folder / f"{kind}.scores.json"
    if not scores_file.exists():
        raise Incomplete(f"The {kind} results in {folder} aren't graded: run evals/score.py --out {folder} first.")
    scores = {score["id"]: score for score in json.loads(scores_file.read_text(encoding="utf-8"))["cases"]}

    # score.py keeps the answers it graded in {set}.scoring.jsonl. Other answers mean a newer, ungraded run.
    graded_answers = {row["id"]: row["response"] for row in _read_lines(folder / f"{kind}.scoring.jsonl")}
    if graded_answers != {id: result["answer"] for id, result in results.items()} or scores.keys() != results.keys():
        raise Incomplete(f"The {kind} grades in {folder} are for other answers: run evals/score.py again.")
    not_graded = [id for id, score in scores.items() if "not graded" in score["failures"]]
    if not_graded:
        raise Incomplete(f"The judge skipped {kind} {', '.join(not_graded)} in {folder}: run evals/score.py again.")

    reasons = judge_reasons(folder / f"{kind}.evaluation.json")
    return {
        id: GradedCase(
            result=result,
            passed=scores[id]["passed"],
            failures=[_with_reason(failure, reasons.get(id)) for failure in scores[id]["failures"]],
            graders=frozenset(name.split(".")[0] for name in scores[id]["scores"]),
        )
        for id, result in results.items()
    }


def _read_lines(path: Path) -> list[dict[str, Any]]:
    """The objects of a .jsonl file, one per line; an empty list when the file isn't there."""
    if not path.exists():
        return []
    # Reading a file line by line splits only at real line ends. str.splitlines() would also split
    # inside an answer that has a rare one such as \u2028.
    with path.open(encoding="utf-8") as file:
        return [json.loads(line) for line in file if line.strip()]


def judge_reasons(evaluation_file: Path) -> dict[str, str]:
    """Why the judge decided as it did, by case id. scores.json only has the verdict."""
    if not evaluation_file.exists():
        return {}
    rows = json.loads(evaluation_file.read_text(encoding="utf-8")).get("rows", [])
    return {row["inputs.id"]: row.get("outputs.expectation.expectation_reason") or "" for row in rows}


def _with_reason(failure: str, reason: str | None) -> str:
    if failure != "expectation.expectation":
        return failure
    return f"judge: {reason}" if reason else "judge"


# ---------------------------------------------------------------- comparing

def differences(kind: str, csharp: dict[str, GradedCase], python: dict[str, GradedCase]) -> list[str]:
    """What makes comparing the two runs of this set unfair; empty when nothing does."""
    found = []
    for label, values in (("models", _models), ("prompts", _prompts), ("dates", _dates), ("graders", _graders)):
        if values(csharp) != values(python) or (label != "graders" and len(values(csharp)) > 1):
            found.append(f"{kind}: different {label}: C# {_join(values(csharp))}, Python {_join(values(python))}")

    for name, ids in (("C#", csharp.keys() - python.keys()), ("Python", python.keys() - csharp.keys())):
        if ids:
            found.append(f"{kind}: only {name} ran {_join(ids)}")
    changed = {id for id in csharp.keys() & python.keys() if csharp[id].result["case"] != python[id].result["case"]}
    if changed:
        found.append(f"{kind}: the case itself changed between the runs: {_join(changed)}")
    return found


def _models(cases: dict[str, GradedCase]) -> set[str]:
    return {f"{case.result['model']} ({case.result['provider']})" for case in cases.values()}


def _prompts(cases: dict[str, GradedCase]) -> set[str]:
    return {case.result["promptVersion"] for case in cases.values()}


def _dates(cases: dict[str, GradedCase]) -> set[str]:
    return {case.result["today"] for case in cases.values()}


def _graders(cases: dict[str, GradedCase]) -> set[str]:
    return {grader for case in cases.values() for grader in case.graders}


def _join(values: Any) -> str:
    return ", ".join(sorted(values)) or "none"


# ---------------------------------------------------------------- report

def report_markdown(csharp: Run, python: Run, unfair: list[str]) -> str:
    runs = (csharp, python)
    everything = [{f"{kind}/{id}": case for kind in SETS for id, case in run[kind].items()} for run in runs]

    lines = ["# Stock agent evals: C# and Python", ""]
    if unfair:
        lines += ["> **WARNING: this comparison isn't fair.**"] + [f"> - {reason}" for reason in unfair] + [""]

    lines += ["| | C# | Python |", "|---|---|---|"]
    lines.append(_row("Model", *(_join(_models(cases)) for cases in everything)))
    lines.append(_row("Prompt", *(_join(_prompts(cases)) for cases in everything)))
    for kind in SETS:
        lines.append(_row(f"{kind} passed", *(_passed(run[kind]) for run in runs)))
    lines.append(_row("All passed", *(_passed(cases) for cases in everything)))
    lines.append(_row("Average time per case", *(_average_time(cases) for cases in everything)))

    lines += ["", "| Case | C# | Python |", "|---|---|---|"]
    # dict.fromkeys drops duplicates and keeps the order.
    for name in dict.fromkeys(id for cases in everything for id in cases):
        lines.append(_row(name, *(_verdict(cases.get(name)) for cases in everything)))

    count = max(len(cases) for cases in everything)
    lines += [
        "",
        f"- One run of {count} cases is a small sample, and a model answers differently each time. A difference of a "
        "case or two can be chance: repeat the runs before drawing a conclusion.",
        "- The time includes retries and the network, so it says little about the speed of the code.",
        "- The results files have no tokens, so tokens and cost can't be compared.",
        "- The files don't say which judge model graded them. It must be the same one for both sides.",
    ]
    return "\n".join(lines) + "\n"


def _row(*cells: str) -> str:
    """One table row. A line break or "|" inside a cell would break the table."""
    return "| " + " | ".join(" ".join(cell.split()).replace("|", "/") for cell in cells) + " |"


def _passed(cases: dict[str, GradedCase]) -> str:
    return f"{sum(case.passed for case in cases.values())} of {len(cases)}"


def _average_time(cases: dict[str, GradedCase]) -> str:
    return f"{sum(case.result['durationMs'] for case in cases.values()) / len(cases) / 1000:.1f} s"


def _verdict(case: GradedCase | None) -> str:
    if case is None:
        return "not run"
    return "pass" if case.passed else "**FAIL** " + "; ".join(case.failures)


# ---------------------------------------------------------------- main

def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("csharp", type=Path, nargs="?", default=OUT / "csharp", help="the C# run's graded folder")
    parser.add_argument("python", type=Path, nargs="?", default=OUT / "python", help="the Python run's graded folder")
    parser.add_argument("--report", type=Path, default=OUT / "comparison.md", help="where to save the report")
    args = parser.parse_args(argv)

    try:
        csharp, python = load_run(args.csharp), load_run(args.python)
    except Incomplete as e:
        print(f"Can't compare. {e}", file=sys.stderr)
        return 2

    unfair = [reason for kind in SETS for reason in differences(kind, csharp[kind], python[kind])]
    markdown = report_markdown(csharp, python, unfair)
    args.report.parent.mkdir(parents=True, exist_ok=True)
    args.report.write_text(markdown, encoding="utf-8")
    print(markdown)
    if unfair:
        print("WARNING: this comparison isn't fair, see the top of the report.", file=sys.stderr)
    return 1 if unfair else 0


if __name__ == "__main__":
    # A character the terminal can't show is printed as "?"; the saved report has it.
    sys.stdout.reconfigure(errors="replace")
    sys.exit(main())
