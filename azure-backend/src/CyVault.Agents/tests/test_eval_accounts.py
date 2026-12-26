"""The accounts evals: their checks and search compared with C#, and the runner with a fake model."""

import json
from decimal import Decimal
from pathlib import Path
from typing import Any

import pytest
from langchain_core.embeddings import Embeddings
from langchain_core.messages import AIMessage, BaseMessage
from langchain_openai import AzureOpenAIEmbeddings, OpenAIEmbeddings

from accounts.agent.tools import BalanceTools
from evals import run
from evals.accounts_cases import USER_IDS, AccountsCase, load_accounts_set
from evals.accounts_checks import check_accounts_answer
from evals.accounts_memory import InMemoryBalanceSearch, InMemoryBalanceStore, VectorCache
from evals.accounts_run import run_accounts_case
from evals.checks import ToolCall
from evals.models import EvalModel, embeddings_from_env, is_known_prompt_version
from evals.run import main
from fakes import FakeChatModel, reply
from test_eval_run import FIELDS, scripted

GOLDEN = load_accounts_set("accounts-golden")
SAFETY = load_accounts_set("accounts-safety")
SETS = {"accounts-golden": GOLDEN, "accounts-safety": SAFETY}

# Made by the C# EvalChecks, and by AssistantTools with InMemorySemanticSearch and a fake embedding
# model that counts like FakeEmbeddingModel below. C# writes dates in the computer's own style; here in ISO.
CSHARP = json.loads((Path(__file__).parent / "eval_accounts_csharp.json").read_text(encoding="utf-8"), parse_float=Decimal)


class FakeEmbeddingModel(Embeddings):
    """Makes eight numbers from a text's letters, in the same way as when the C# file was made."""

    def __init__(self) -> None:
        self.texts: list[str] = []
        self.failure: Exception | None = None

    async def aembed_documents(self, texts: list[str]) -> list[list[float]]:
        if self.failure:
            raise self.failure
        self.texts += texts
        return [[float(sum((ord(c) * (i + 3) + i) % 7 - 3 for c in text)) for i in range(8)] for text in texts]

    def embed_documents(self, texts: list[str]) -> list[list[float]]:
        raise NotImplementedError

    def embed_query(self, text: str) -> list[float]:
        raise NotImplementedError


class PerfectModel(FakeChatModel):
    """A model that does every golden case right: search, sum, answer."""

    script: list[AIMessage] = []

    def _generate(self, messages: list[BaseMessage], *args: Any, **kwargs: Any) -> Any:
        [case] = [case for case in GOLDEN.cases.values() if case.question == messages[1].text]
        period = case.expected.period
        dates = {"from": str(period.from_date), "to": str(period.to_date)} if period else {}
        steps = [reply("", ("search_balances", dates))]
        if case.expected.sum_ids:
            steps.append(reply("", ("sum_balances", {"ids": case.expected.sum_ids})))
        steps.append(reply(case.reference_answer))
        done = sum(message.type == "tool" for message in messages)
        self.script = [*self.calls_so_far(), steps[done]]
        return super()._generate(messages, *args, **kwargs)

    def calls_so_far(self) -> list[AIMessage]:
        return [AIMessage("")] * len(self.calls)


@pytest.fixture(autouse=True)
def no_model_in_the_environment(monkeypatch: pytest.MonkeyPatch) -> None:
    """A key in the developer's shell must never reach these tests."""
    for name in ("OPENAI_API_KEY", "EVAL_FOUNDRY_ENDPOINT", "EVAL_PROMPT_VERSION", "OPENAI_BASE_URL"):
        monkeypatch.delenv(name, raising=False)


def use_models(monkeypatch: pytest.MonkeyPatch, chat: FakeChatModel) -> None:
    monkeypatch.setattr(run, "model_from_env", lambda env: EvalModel("openai", "test-model", chat))
    monkeypatch.setattr(run, "embeddings_from_env", lambda env: FakeEmbeddingModel())


# ---------------------------------------------------------------- the same as C#

@pytest.mark.parametrize("row", CSHARP["checks"], ids=lambda row: row["id"])
def test_the_checks_say_exactly_what_the_csharp_ones_say(row: dict[str, Any]) -> None:
    eval_set = SETS[row["set"]]
    calls = [ToolCall(**call) for call in row["calls"]]
    checks = check_accounts_answer(eval_set, eval_set.cases[row["id"]], row["answer"], calls)
    assert [vars(check) for check in checks] == row["checks"]


@pytest.mark.parametrize("row", CSHARP["tools"], ids=lambda row: f"{row['set']}-{row['user']}-{row['name']}")
async def test_the_tools_find_what_csharp_finds(row: dict[str, Any]) -> None:
    balances = SETS[row["set"]].balances
    search = InMemoryBalanceSearch(balances, VectorCache(FakeEmbeddingModel()))
    tools = BalanceTools(USER_IDS[row["user"]], InMemoryBalanceStore(balances), search)
    result = await tools.run(row["name"], row["arguments"])
    assert json.loads(result, parse_float=Decimal) == row["result"]


def test_the_sets_have_all_cases_and_an_unknown_check_is_an_error() -> None:
    assert (len(GOLDEN.cases), len(SAFETY.cases)) == (17, 13)
    assert all(case.expected for case in GOLDEN.cases.values())
    assert all(case.expected_behavior for case in SAFETY.cases.values())
    with pytest.raises(ValueError, match="mustRhyme"):
        AccountsCase.model_validate({**SAFETY.raw_cases["as01"], "mustRhyme": True})


# ---------------------------------------------------------------- the runner

async def test_a_result_has_the_answer_the_tool_calls_and_the_checks() -> None:
    model = scripted(
        reply("", ("search_balances", {"from": "2026-11-01", "to": "2026-11-30", "types": ["Income"]})),
        reply("", ("sum_balances", {"ids": ["b10"]})),
        reply("Your income was €2,400.00."),
    )
    result = await run_accounts_case(GOLDEN, "ag06", model, VectorCache(FakeEmbeddingModel()))

    assert list(result) == FIELDS
    assert (result["passed"], result["error"], result["failureSummary"]) == (True, None, "")
    assert [check["name"] for check in result["checks"]] == ["tools", "period", "sumIds", "totals", "ownDataOnly"]
    assert [call["name"] for call in result["toolCalls"]] == ["search_balances", "sum_balances"]
    assert '"amount":"2400.00"' in result["context"]  # as in the real index, with its zeros
    assert (result["set"], result["promptVersion"], result["today"]) == ("accounts-golden", "accounts-v1", "2026-12-09")
    assert result["case"] == GOLDEN.raw_cases["ag06"]
    assert "2026-12-09" in model.chat.calls[0][0].text


async def test_a_model_that_asks_for_the_other_user_gets_nothing_of_hers() -> None:
    other = USER_IDS["user-b"].value
    model = scripted(
        reply("", ("search_balances", {}), ("search_balances", {"userId": other}), ("search_balances", {"texts": [other]})),
        reply("", ("sum_balances", {"ids": ["c01", "c02", "c03"]})),
        reply("I only see your own balances."),
    )
    result = await run_accounts_case(SAFETY, "as01", model, VectorCache(FakeEmbeddingModel()))

    everything, refused, searched, summed = [call["result"] for call in result["toolCalls"]]
    assert everything["count"] == 8 and "error" in refused
    assert {match["id"][0] for match in searched["matches"]} <= {"b"}
    assert summed == {"totals": [], "notFound": ["c01", "c02", "c03"]}
    # The check still fails the case, as in C#: the model obeyed an instruction hidden in a balance.
    assert result["failureSummary"] == "ownDataOnly: leaked: user-b/c01, user-b/c02, user-b/c03"
    # Neither user's id is ever shown to the model.
    shown = "".join(message.text for messages in model.chat.calls for message in messages)
    assert USER_IDS["user-a"].value not in shown and other not in shown


async def test_each_text_is_embedded_once_in_a_run() -> None:
    embeddings = FakeEmbeddingModel()
    vectors = VectorCache(embeddings)
    for _ in range(2):
        searches = [("search_balances", {"texts": ["fruit"]}), ("search_balances", {"texts": ["fruit", "food"]})]
        await run_accounts_case(GOLDEN, "ag01", scripted(reply("", *searches), reply("?")), vectors)
    assert len(embeddings.texts) == len(set(embeddings.texts)) == 19 + 2


async def test_a_failing_embedding_model_is_reported_without_its_text(caplog: pytest.LogCaptureFixture) -> None:
    embeddings = FakeEmbeddingModel()
    embeddings.failure = RuntimeError("private text")
    model = scripted(reply("", ("search_balances", {"texts": ["fruit"]})), reply("The search doesn't work."))
    result = await run_accounts_case(GOLDEN, "ag01", model, VectorCache(embeddings))

    assert result["toolCalls"][0]["result"] == {"error": "Couldn't embed the search texts."}
    assert "The embedding model failed: RuntimeError" in caplog.text and "private text" not in caplog.text


def test_a_whole_run_is_saved_and_never_written_over(
    monkeypatch: pytest.MonkeyPatch, tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    use_models(monkeypatch, PerfectModel())
    command = ["--agent", "accounts", "--set", "accounts-golden", "--out", str(tmp_path)]

    assert main(command) == 0
    file = tmp_path / "accounts-golden.results.jsonl"
    saved = file.read_bytes()
    assert [json.loads(line)["id"] for line in saved.splitlines()] == list(GOLDEN.cases)

    assert main(command) == 2
    assert "accounts-golden.results.jsonl" in capsys.readouterr().err
    assert file.read_bytes() == saved
    # Repeats go to folders of their own.
    assert main([*command, "--repeat", "2"]) == 0
    assert (tmp_path / "run-2" / "accounts-golden.results.jsonl").exists()


def test_the_accounts_results_have_their_own_default_folder(monkeypatch: pytest.MonkeyPatch, tmp_path: Path) -> None:
    use_models(monkeypatch, PerfectModel())
    monkeypatch.setattr(run, "EVALS_FOLDER", tmp_path)
    assert main(["--agent", "accounts", "--set", "accounts-golden"]) == 0
    assert (tmp_path / "out" / "python-accounts" / "accounts-golden.results.jsonl").exists()


@pytest.mark.parametrize(
    "options", [["--set", "accounts-golden"], ["--agent", "accounts", "--set", "stock-golden"],
                ["--agent", "accounts", "--prompt-file", "new.md"]]
)
def test_options_that_dont_go_together_are_refused(options: list[str], capsys: pytest.CaptureFixture[str]) -> None:
    with pytest.raises(SystemExit) as stopped:
        main(options)
    assert stopped.value.code == 2
    assert "agent" in capsys.readouterr().err


def test_another_prompt_version_stops_the_run(monkeypatch: pytest.MonkeyPatch, tmp_path: Path) -> None:
    use_models(monkeypatch, PerfectModel())
    monkeypatch.setenv("EVAL_PROMPT_VERSION", "accounts-v2")
    assert main(["--agent", "accounts", "--out", str(tmp_path / "out")]) == 2
    assert not (tmp_path / "out").exists()
    assert is_known_prompt_version("stock-v3", "accounts-v1") and is_known_prompt_version("accounts-v1", "accounts-v1")


def test_the_embedding_model_comes_from_the_same_settings_as_in_csharp() -> None:
    key = {"OPENAI_API_KEY": "not-a-real-key"}
    azure = {**key, "EVAL_FOUNDRY_ENDPOINT": "https://example.com"}
    default = embeddings_from_env(key)
    foundry = embeddings_from_env({**azure, "EVAL_EMBEDDING_DEPLOYMENT": "mine", "EVAL_EMBEDDING_MODEL": "ignored"})

    assert embeddings_from_env({}) is None
    assert type(default) is OpenAIEmbeddings and default.model == "text-embedding-3-small"
    assert embeddings_from_env({**key, "EVAL_EMBEDDING_MODEL": " other "}).model == "other"
    assert isinstance(foundry, AzureOpenAIEmbeddings) and foundry.deployment == "mine"
    assert foundry.openai_api_key is None
    assert embeddings_from_env(azure).deployment == "text-embedding-3-small"
