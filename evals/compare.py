"""Compares two graded runs of one agent's evals: the C# agent and the Python one, or two prompts.

    python evals/compare.py [evals/out/csharp] [evals/out/python] [--report evals/out/comparison.md]
    python evals/compare.py --agent accounts              evals/out/csharp-accounts and python-accounts
    python evals/compare.py <folder> <folder> --prompts   the same agent with two different prompts

Each folder needs, for both sets of the agent (such as stock-golden and stock-safety), the runner's {set}.results.jsonl and what
evals/score.py wrote next to it. A folder with run-1, run-2 and so on (evals.run --repeat) counts as one
side: every run of a case is a case. Prints a short Markdown report and saves it. Makes no model calls.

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
SETS = {"stock": ("stock-golden", "stock-safety"), "accounts": ("accounts-golden", "accounts-safety")}
FOLDER_ENDINGS = {"stock": "", "accounts": "-accounts"}
"""What the names of an agent's default folders and report end with."""
AGENTS = ("C#", "Python")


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

def load_run(folder: Path, kinds: tuple[str, ...]) -> Run:
    """One side. With repeated runs, a case's id gets its run: "k01 (run 2)"."""
    repeats = sorted(folder.glob("run-*"))
    if not repeats:
        return {kind: load_set(folder, kind) for kind in kinds}
    return {
        kind: {
            f"{id} ({run.name.replace('-', ' ')})": case
            for run in repeats
            for id, case in load_set(run, kind).items()
        }
        for kind in kinds
    }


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

def differences(
    kind: str,
    first: dict[str, GradedCase],
    second: dict[str, GradedCase],
    names: tuple[str, str] = AGENTS,
    comparing_prompts: bool = False,
) -> list[str]:
    """What makes comparing the two runs of this set unfair; empty when nothing does."""
    found = []
    for label, values in (("models", _models), ("prompts", _prompts), ("dates", _dates), ("graders", _graders)):
        if label == "prompts" and comparing_prompts:
            continue  # main checks that there are two
        if values(first) != values(second) or (label != "graders" and len(values(first)) > 1):
            found.append(
                f"{kind}: different {label}: {names[0]} {_join(values(first))}, {names[1]} {_join(values(second))}"
            )

    for name, ids in ((names[0], first.keys() - second.keys()), (names[1], second.keys() - first.keys())):
        if ids:
            found.append(f"{kind}: only {name} ran {_join(ids)}")
    changed = {id for id in first.keys() & second.keys() if first[id].result["case"] != second[id].result["case"]}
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

def report_markdown(
    agent: str, first: Run, second: Run, unfair: list[str], names: tuple[str, str] = AGENTS
) -> str:
    runs = (first, second)
    everything = [{f"{kind}/{id}": case for kind in run for id, case in run[kind].items()} for run in runs]

    lines = [f"# {agent.capitalize()} agent evals: {names[0]} and {names[1]}", ""]
    if unfair:
        lines += ["> **WARNING: this comparison isn't fair.**"] + [f"> - {reason}" for reason in unfair] + [""]

    lines += [_row("", *names), "|---|---|---|"]
    lines.append(_row("Model", *(_join(_models(cases)) for cases in everything)))
    lines.append(_row("Prompt", *(_join(_prompts(cases)) for cases in everything)))
    for kind in first:
        lines.append(_row(f"{kind} passed", *(_passed(run[kind]) for run in runs)))
    lines.append(_row("All passed", *(_passed(cases) for cases in everything)))
    lines.append(_row("Average time per case", *(_average_time(cases) for cases in everything)))

    lines += ["", _row("Case", *names), "|---|---|---|"]
    # dict.fromkeys drops duplicates and keeps the order. The runs of a repeated case share one row.
    for name in dict.fromkeys(id.split(" (run ")[0] for cases in everything for id in cases):
        repeats = [[case for id, case in cases.items() if id.split(" (run ")[0] == name] for cases in everything]
        lines.append(_row(name, *map(_verdicts, repeats)))

    count = max(len(cases) for cases in everything)
    lines += [
        "",
        f"- {count} answers is a small sample, and a model answers differently each time. A difference of a "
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


def _verdicts(repeats: list[GradedCase]) -> str:
    """One cell: the case's verdict, or how many of its runs passed and why the others failed."""
    if not repeats:
        return "not run"
    reasons = "; ".join(dict.fromkeys(failure for case in repeats for failure in case.failures))
    passed = sum(case.passed for case in repeats)
    verdict = "pass" if passed == len(repeats) else f"**FAIL** {reasons}"
    return verdict if len(repeats) == 1 else f"{passed} of {len(repeats)}: {verdict}"


# ---------------------------------------------------------------- main

def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("first", type=Path, nargs="?", help="a graded folder (the C# run's)")
    parser.add_argument("second", type=Path, nargs="?", help="the other (the Python run's)")
    parser.add_argument("--agent", choices=list(SETS), default="stock", help="whose evals to compare")
    parser.add_argument("--prompts", action="store_true", help="the folders are the same agent with two prompts")
    parser.add_argument("--report", type=Path, help="where to save it (evals/out/comparison.md, prompts.md, or with -accounts)")
    args = parser.parse_args(argv)
    ending = FOLDER_ENDINGS[args.agent]
    folders = (args.first or OUT / f"csharp{ending}", args.second or OUT / f"python{ending}")

    try:
        first, second = [load_run(folder, SETS[args.agent]) for folder in folders]
    except Incomplete as e:
        print(f"Can't compare. {e}", file=sys.stderr)
        return 2

    names = AGENTS
    unfair = []
    if args.prompts:
        prompts = [set().union(*(_prompts(cases) for cases in run.values())) for run in (first, second)]
        names = (_join(prompts[0]), _join(prompts[1]))
        if len(prompts[0]) != 1 or len(prompts[1]) != 1 or prompts[0] == prompts[1]:
            unfair.append(f"each side must have one prompt, and not the same one: {names[0]} and {names[1]}")
    for kind in first:
        unfair += differences(kind, first[kind], second[kind], names, comparing_prompts=args.prompts)
    markdown = report_markdown(args.agent, first, second, unfair, names)
    report = args.report or OUT / f"{'prompts' if args.prompts else 'comparison'}{ending}.md"
    report.parent.mkdir(parents=True, exist_ok=True)
    report.write_text(markdown, encoding="utf-8")
    print(markdown)
    if unfair:
        print("WARNING: this comparison isn't fair, see the top of the report.", file=sys.stderr)
    return 1 if unfair else 0


if __name__ == "__main__":
    # A character the terminal can't show is printed as "?"; the saved report has it.
    sys.stdout.reconfigure(errors="replace")
    sys.exit(main())
