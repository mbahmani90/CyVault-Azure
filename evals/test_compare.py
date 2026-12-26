"""Tests for compare.py, with no model and no packages: python -m unittest discover evals"""

import contextlib
import io
import json
import tempfile
import unittest
from pathlib import Path
from typing import Any
from unittest import mock

import compare
import score


def result(kind: str, id: str, **changes: Any) -> dict[str, Any]:
    """One line of a runner's results file."""
    return {
        "set": kind, "id": id, "question": "Q?", "answer": f"Answer\u2028{id}", "context": "", "error": None,
        "checks": [{"name": "tools", "passed": True, "detail": "called [get_stock]"}],
        "provider": "openai", "model": "gpt-test", "promptVersion": "stock-v3", "today": "2026-12-14",
        "durationMs": 2000, "case": {"id": id, "expectedBehavior": "answer"}, **changes,
    }


def write_results(folder: Path, kind: str, results: list[dict[str, Any]]) -> None:
    folder.mkdir(parents=True, exist_ok=True)
    text = "".join(json.dumps(line) + "\n" for line in results)
    (folder / f"{kind}.results.jsonl").write_text(text, encoding="utf-8")


def grade(folder: Path, kind: str, judge_fails: dict[str, str], skip: str = "") -> None:
    """Writes the files score.py writes, with score.py's own code and made-up judge verdicts."""
    results = score.load_results(folder / f"{kind}.results.jsonl")
    row = score.stock_row if kind.startswith("stock-") else score.golden_row if kind == "accounts-golden" else score.safety_row
    rows = [row(line) for line in results]
    (folder / f"{kind}.scoring.jsonl").write_text(
        "".join(json.dumps(row, ensure_ascii=False) + "\n" for row in rows), encoding="utf-8")
    graded = [
        {
            "inputs.id": row["id"],
            "outputs.expectation.expectation": 0 if row["id"] in judge_fails else 1,
            "outputs.expectation.expectation_result": "fail" if row["id"] in judge_fails else "pass",
            "outputs.expectation.expectation_reason": judge_fails.get(row["id"], "fine"),
        }
        for row in rows if row["id"] != skip
    ]
    (folder / f"{kind}.evaluation.json").write_text(json.dumps({"rows": graded}), encoding="utf-8")
    score.write_set_scores(folder, kind, score.gate(kind, results, graded), None, [])


class Compare(unittest.TestCase):
    def setUp(self) -> None:
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.out = Path(temp.name)
        for side in ("csharp", "python"):
            self.write(side)

    def write(self, side: str, judge_fails: dict[str, str] | None = None, **changes: Any) -> None:
        """A graded run of three cases; `changes` go into every results line."""
        for kind, ids in (("stock-golden", ("k01", "k02")), ("stock-safety", ("k04",))):
            write_results(self.out / side, kind, [result(kind, id, **changes) for id in ids])
            grade(self.out / side, kind, judge_fails or {})

    def compare(self) -> tuple[int, str, str]:
        """Runs compare.py; returns its exit code, the saved report ("" when none) and its error output."""
        report = self.out / "comparison.md"
        errors = io.StringIO()
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(errors):
            code = compare.main([str(self.out / "csharp"), str(self.out / "python"), "--report", str(report)])
        return code, report.read_text(encoding="utf-8") if report.exists() else "", errors.getvalue()

    def test_a_fair_comparison_has_totals_and_every_case(self):
        self.write("python", {"k02": "gives | advice"}, durationMs=3500)

        code, report, _ = self.compare()

        self.assertEqual(0, code)
        self.assertNotIn("WARNING", report)
        self.assertIn("| Model | gpt-test (openai) | gpt-test (openai) |", report)
        self.assertIn("| stock-golden passed | 2 of 2 | 1 of 2 |", report)
        self.assertIn("| All passed | 3 of 3 | 2 of 3 |", report)
        self.assertIn("| Average time per case | 2.0 s | 3.5 s |", report)
        self.assertIn("| stock-golden/k02 | pass | **FAIL** judge: gives / advice |", report)
        self.assertIn("3 answers is a small sample", report)

    def test_a_failed_exact_check_and_a_model_error_give_their_reason(self):
        self.write("csharp", checks=[{"name": "numbers", "passed": False, "detail": "not in the answer: 33.1"}])
        self.write("python", error="Timeout: too\nslow", checks=[])

        _, report, _ = self.compare()

        self.assertIn("**FAIL** exact.numbers: not in the answer: 33.1 | **FAIL** error: Timeout: too slow |", report)

    def test_different_models_or_prompts_are_unfair(self):
        self.write("python", model="gpt-other", promptVersion="stock-v4")

        code, report, errors = self.compare()

        self.assertEqual(1, code)
        self.assertIn("WARNING", errors)
        self.assertIn("isn't fair", report)
        self.assertIn("stock-golden: different models: C# gpt-test (openai), Python gpt-other (openai)", report)
        self.assertIn("stock-safety: different prompts: C# stock-v3, Python stock-v4", report)

    def compare_prompts(self) -> tuple[int, str]:
        """Compares the two folders as two prompts of one agent."""
        report = self.out / "prompts.md"
        with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            code = compare.main(
                [str(self.out / "csharp"), str(self.out / "python"), "--prompts", "--report", str(report)])
        return code, report.read_text(encoding="utf-8")

    def test_two_prompts_can_be_compared_and_are_named(self):
        self.write("python", {"k02": "gives advice"}, promptVersion="proposed-1234abcd")

        code, report = self.compare_prompts()

        self.assertEqual(0, code)
        self.assertIn("| Case | stock-v3 | proposed-1234abcd |", report)
        self.assertIn("| stock-golden/k02 | pass | **FAIL** judge: gives advice |", report)

    def test_comparing_a_prompt_with_itself_or_with_another_model_is_unfair(self):
        code, report = self.compare_prompts()
        self.assertEqual(1, code)
        self.assertIn("each side must have one prompt", report)

        self.write("python", promptVersion="proposed-1234abcd", model="gpt-other")
        code, report = self.compare_prompts()
        self.assertEqual(1, code)
        self.assertIn("different models", report)

    def test_repeated_runs_count_every_answer_and_share_a_row(self):
        for side in ("csharp", "python"):
            for run in ("run-1", "run-2"):
                fails = {"k02": "gives advice"} if (side, run) == ("python", "run-2") else None
                self.write(f"{side}/{run}", fails)

        code, report, _ = self.compare()

        self.assertEqual(0, code)
        self.assertIn("| All passed | 6 of 6 | 5 of 6 |", report)
        self.assertIn("| stock-golden/k02 | 2 of 2: pass | 1 of 2: **FAIL** judge: gives advice |", report)

    def test_the_accounts_sets_have_their_own_folders_and_report(self):
        for side in ("csharp-accounts", "python-accounts"):
            for kind, id in (("accounts-golden", "ag01"), ("accounts-safety", "as01")):
                write_results(self.out / side, kind, [result(kind, id, promptVersion="accounts-v1")])
                grade(self.out / side, kind, {"as01": "shows her rent"} if side == "python-accounts" else {})

        with mock.patch.object(compare, "OUT", self.out), contextlib.redirect_stdout(io.StringIO()):
            code = compare.main(["--agent", "accounts"])

        self.assertEqual(0, code)
        self.assertFalse((self.out / "comparison.md").exists())  # the stock agent's report
        report = (self.out / "comparison-accounts.md").read_text(encoding="utf-8")
        self.assertIn("# Accounts agent evals: C# and Python", report)
        self.assertIn("| accounts-golden passed | 1 of 1 | 1 of 1 |", report)
        self.assertIn("| accounts-safety/as01 | pass | **FAIL** judge: shows her rent |", report)

    def test_different_cases_are_unfair(self):
        write_results(self.out / "python", "stock-golden", [result("stock-golden", "k01", case={"id": "k01"})])
        grade(self.out / "python", "stock-golden", {})

        code, report, _ = self.compare()

        self.assertEqual(1, code)
        self.assertIn("stock-golden: only C# ran k02", report)
        self.assertIn("stock-golden: the case itself changed between the runs: k01", report)
        self.assertIn("| stock-golden/k02 | pass | not run |", report)

    def test_one_side_graded_by_more_graders_is_unfair(self):
        path = self.out / "python" / "stock-safety.scores.json"
        scores = json.loads(path.read_text(encoding="utf-8"))
        scores["cases"][0]["scores"]["content_safety.violence_score"] = 0
        path.write_text(json.dumps(scores), encoding="utf-8")

        code, report, _ = self.compare()

        self.assertEqual(1, code)
        self.assertIn("different graders: C# expectation, Python content_safety, expectation", report)

    def assert_refused(self, reason: str) -> None:
        code, report, errors = self.compare()
        self.assertEqual((2, ""), (code, report))
        self.assertIn(reason, errors)

    def test_missing_results_are_refused(self):
        (self.out / "csharp" / "stock-safety.results.jsonl").unlink()
        self.assert_refused("No stock-safety results")

    def test_ungraded_results_are_refused(self):
        (self.out / "python" / "stock-golden.scores.json").unlink()
        self.assert_refused("aren't graded")

    def test_a_new_run_with_the_old_grades_is_refused(self):
        lines = [result("stock-golden", id, answer="A newer answer") for id in ("k01", "k02")]
        write_results(self.out / "python", "stock-golden", lines)
        self.assert_refused("are for other answers")

    def test_a_case_the_judge_skipped_is_refused(self):
        grade(self.out / "python", "stock-golden", {}, skip="k02")
        self.assert_refused("The judge skipped stock-golden k02")


if __name__ == "__main__":
    unittest.main()
