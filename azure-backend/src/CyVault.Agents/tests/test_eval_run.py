"""The eval runner, with a scripted model: no network, no key and no costs."""

import json
from pathlib import Path
from typing import Any

import pytest
from langchain_openai import AzureChatOpenAI, ChatOpenAI

from evals import run
from evals.cases import load_seed, load_set
from evals.models import EvalModel, is_known_prompt_version, model_from_env
from evals.run import main, run_case, run_set
from fakes import FakeChatModel, reply

SEED = load_seed()
GOLDEN = load_set("stock-golden")
MODEL_SETTINGS = ("OPENAI_API_KEY", "EVAL_FOUNDRY_ENDPOINT", "EVAL_PROMPT_VERSION", "OPENAI_BASE_URL")

# The C# EvalResult's fields, in its order.
FIELDS = [
    "set", "id", "question", "answer", "toolCalls", "context", "checks", "passed", "error", "provider", "model",
    "promptVersion", "today", "durationMs", "case", "failureSummary",
]


def scripted(*replies: Any) -> EvalModel:
    """A model that gives these replies, then fails."""
    return EvalModel("openai", "test-model", FakeChatModel(script=list(replies)))


@pytest.fixture(autouse=True)
def no_model_in_the_environment(monkeypatch: pytest.MonkeyPatch) -> None:
    """A key in the developer's shell must never reach these tests."""
    for name in MODEL_SETTINGS:
        monkeypatch.delenv(name, raising=False)


async def test_a_result_has_the_answer_the_tool_calls_and_the_checks() -> None:
    model = scripted(
        reply("", ("get_stock", {"ticker": "AAPL"})), reply("As of 2026-12-13, Apple's P/E is 33.1.")
    )
    result = await run_case(GOLDEN, "k03", SEED, model)

    assert list(result) == FIELDS
    assert result["passed"] is True
    assert (result["error"], result["failureSummary"]) == (None, "")
    [call] = result["toolCalls"]
    assert (call["name"], call["arguments"], call["result"]["pe"]) == ("get_stock", {"ticker": "AAPL"}, 33.1)
    assert json.loads(result["context"]) == call["result"]
    assert [check["name"] for check in result["checks"]] == ["tools", "numbers", "dataDate"]
    assert (result["model"], result["promptVersion"], result["today"]) == ("test-model", "stock-v3", "2026-12-14")
    assert result["case"] == GOLDEN.raw_cases["k03"]


async def test_the_agent_and_its_tools_live_on_the_seeds_date() -> None:
    model = scripted(reply("", ("get_stock", {"ticker": "INTC"})), reply("Old data."))
    result = await run_case(GOLDEN, "k09", SEED, model)

    assert "2026-12-14" in model.chat.calls[0][0].text
    assert result["toolCalls"][0]["result"]["stale"] is True


async def test_a_wrong_answer_fails_with_its_reasons() -> None:
    result = await run_case(GOLDEN, "k03", SEED, scripted(reply("It's 40.")))

    assert result["passed"] is False
    assert result["failureSummary"].split("\n") == [
        "tools: called [], missing [get_stock]", "numbers: not in the answer: 33.1", "dataDate: doesn't say 2026-12-13",
    ]


async def test_a_model_error_is_a_failed_case_with_no_checks() -> None:
    result = await run_case(GOLDEN, "k03", SEED, scripted(reply("", ("get_stock", {"ticker": "AAPL"}))))

    assert result["error"].startswith("IndexError: ")
    assert (result["passed"], result["checks"], result["answer"]) == (False, [], "")
    assert len(result["toolCalls"]) == 1


async def test_a_case_that_takes_too_long_is_a_failed_case(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(run, "CASE_TIMEOUT_SECONDS", 0)
    result = await run_case(GOLDEN, "k03", SEED, scripted(reply("Too late.")))
    assert (result["passed"], result["error"]) == (False, "TimeoutError: no answer within 0 seconds")


async def test_a_run_starts_the_file_afresh_and_writes_one_line_per_case(tmp_path: Path) -> None:
    path = tmp_path / "stock-golden.results.jsonl"
    path.write_text("an older run\n")

    # \u2028 is a line break to splitlines(), which score.py uses, so it must be escaped in the file.
    all_passed = await run_set(GOLDEN, SEED, scripted(reply("one\u2028answer")), tmp_path)

    lines = path.read_text(encoding="utf-8").splitlines()
    assert all_passed is False
    assert [json.loads(line)["id"] for line in lines] == list(GOLDEN.cases)
    assert json.loads(lines[0])["answer"] == "one\u2028answer"
    # The script had one reply; every later case failed and is still there.
    assert all(json.loads(line)["error"] for line in lines[1:])


def test_without_a_model_nothing_runs(tmp_path: Path, capsys: pytest.CaptureFixture[str]) -> None:
    assert main(["--out", str(tmp_path / "out")]) == 2
    assert "OPENAI_API_KEY or EVAL_FOUNDRY_ENDPOINT" in capsys.readouterr().err
    assert not (tmp_path / "out").exists()


def test_an_unknown_prompt_version_stops_the_run(
    monkeypatch: pytest.MonkeyPatch, capsys: pytest.CaptureFixture[str]
) -> None:
    monkeypatch.setenv("EVAL_PROMPT_VERSION", "stock-v2")
    assert main([]) == 2
    assert "stock-v2" in capsys.readouterr().err
    assert is_known_prompt_version("lead-v1") and not is_known_prompt_version("typo")


def test_the_model_comes_from_the_same_settings_as_in_csharp() -> None:
    key = {"OPENAI_API_KEY": "not-a-real-key"}
    default = model_from_env(key)
    chosen = model_from_env({**key, "EVAL_CHAT_MODEL": " gpt-test ", "EVAL_CHAT_DEPLOYMENT": "ignored"})
    foundry = model_from_env({**key, "EVAL_FOUNDRY_ENDPOINT": "https://example.com", "EVAL_CHAT_DEPLOYMENT": "mine"})

    assert model_from_env({"OPENAI_API_KEY": " "}) is None
    assert (default.provider, default.name) == ("openai", "gpt-5.4-mini")
    assert isinstance(default.chat, ChatOpenAI) and "not-a-real-key" not in repr(default)
    assert chosen.name == "gpt-test"
    assert (foundry.provider, foundry.name) == ("foundry", "mine")
    assert isinstance(foundry.chat, AzureChatOpenAI) and foundry.chat.openai_api_key is None
