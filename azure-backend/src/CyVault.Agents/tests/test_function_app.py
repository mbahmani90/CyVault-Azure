"""The HTTP endpoint and the choice of model from the settings."""

import json
import logging
from collections.abc import Iterator

import azure.functions as func
import pytest
from langchain_openai import AzureChatOpenAI, ChatOpenAI

import function_app
from fakes import FakeChatModel, FakeStockStore, fixed_clock, make_day, reply
from stock.agent.graph import StockAgent
from stock.agent.tools import StockTools

QUESTION = "Top 2 stocks, please?"
ANSWER = "MSFT ranks first."
MODEL_SETTINGS = (
    "StockAgent__Model", "Assistant__DefaultModel", "Assistant__Provider", "Assistant__Endpoint", "Assistant__OpenAIApiKey",
)

# The endpoint as Azure Functions finds it.
[ENDPOINT] = function_app.app.get_functions()


@pytest.fixture(autouse=True)
def no_settings(monkeypatch: pytest.MonkeyPatch) -> Iterator[None]:
    """Every test starts without model settings and without a remembered agent."""
    for name in MODEL_SETTINGS:
        monkeypatch.delenv(name, raising=False)
    forget_agent = function_app.get_agent.cache_clear
    forget_agent()
    yield
    forget_agent()


async def post(body: bytes) -> tuple[int, dict]:
    request = func.HttpRequest("POST", "/api/stock/ask", body=body)
    response = await ENDPOINT.get_user_function()(request)
    assert response.mimetype == "application/json"
    return response.status_code, json.loads(response.get_body())


def use_agent(monkeypatch: pytest.MonkeyPatch, *script, store: FakeStockStore | None = None) -> None:
    store = store or FakeStockStore()
    agent = StockAgent(FakeChatModel(script=list(script)), "gpt-test", StockTools(store, fixed_clock), fixed_clock)
    monkeypatch.setattr(function_app, "get_agent", lambda: agent)


async def test_200_has_the_answer_and_its_usage(
    monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    caplog.set_level(logging.INFO)
    store = FakeStockStore()
    store.days = [make_day("MSFT", 80)]
    use_agent(monkeypatch, reply("", ("get_top_stocks", {})), reply(ANSWER, cached=800), store=store)

    assert await post(json.dumps({"question": f"  {QUESTION} "}).encode()) == (
        200,
        {
            "answer": ANSWER,
            "promptVersion": "stock-v3",
            "usage": {
                "model": "gpt-test", "modelCalls": 2,
                "inputTokens": 2000, "cachedInputTokens": 800, "outputTokens": 200,
            },
        },
    )
    assert "get_top_stocks" in caplog.text
    assert QUESTION not in caplog.text and ANSWER not in caplog.text


@pytest.mark.parametrize(
    "body",
    [
        b"", b"not json", b"[]", b"{}", b'{"question": 5}', b'{"question": "   "}', b'{"question": null}',
        b'{"question": "Top 10?", "userId": "me"}', json.dumps({"question": "x" * 2001}).encode(),
    ],
)
async def test_400_for_an_invalid_body(body: bytes) -> None:
    status, error = await post(body)
    assert status == 400
    assert error["error"] == "invalid_question"
    assert "1-2000 characters" in error["message"]


async def test_2000_characters_after_trimming_are_fine(monkeypatch: pytest.MonkeyPatch) -> None:
    use_agent(monkeypatch, reply(ANSWER))
    status, _ = await post(json.dumps({"question": " " + "x" * 2000 + " "}).encode())
    assert status == 200


async def test_503_without_a_model() -> None:
    status, error = await post(b'{"question": "Top 10?"}')
    assert status == 503
    assert error["error"] == "not_configured"


async def test_502_when_something_fails_without_the_details(
    monkeypatch: pytest.MonkeyPatch, caplog: pytest.LogCaptureFixture
) -> None:
    store = FakeStockStore()
    store.failure = TimeoutError("secret-host timed out")
    use_agent(monkeypatch, reply("", ("get_top_stocks", {})), store=store)

    status, error = await post(json.dumps({"question": QUESTION}).encode())

    assert (status, error["error"]) == (502, "agent_failed")
    assert "secret-host" not in json.dumps(error)
    assert "secret-host timed out" in caplog.text  # the log has it, for us
    assert QUESTION not in caplog.text


async def test_the_openai_provider_needs_a_real_key(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("Assistant__Provider", "OpenAI")
    assert function_app.create_model("gpt-test") is None
    monkeypatch.setenv("Assistant__OpenAIApiKey", "@Microsoft.KeyVault(VaultName=v;SecretName=s)")
    assert function_app.create_model("gpt-test") is None

    monkeypatch.setenv("Assistant__OpenAIApiKey", "not-a-real-key")
    model = function_app.create_model("gpt-test")
    assert isinstance(model, ChatOpenAI)
    assert (model.model_name, model.request_timeout) == ("gpt-test", 30)


async def test_other_providers_use_azure_with_the_managed_identity(monkeypatch: pytest.MonkeyPatch) -> None:
    assert function_app.create_model("gpt-test") is None
    monkeypatch.setenv("Assistant__Endpoint", "https://example.openai.azure.com/")
    model = function_app.create_model("gpt-test")
    assert isinstance(model, AzureChatOpenAI)
    assert (model.deployment_name, model.request_timeout) == ("gpt-test", 30)
    assert model.azure_ad_async_token_provider is not None
    assert model.openai_api_key is None


async def test_the_stock_agents_own_model_goes_before_the_default(monkeypatch: pytest.MonkeyPatch) -> None:
    asked_for: list[str] = []
    monkeypatch.setattr(function_app, "create_model", lambda name: asked_for.append(name))
    monkeypatch.setenv("Assistant__DefaultModel", "default-model")
    function_app.get_agent()
    function_app.get_agent.cache_clear()
    monkeypatch.setenv("StockAgent__Model", "stock-model")
    function_app.get_agent()
    assert asked_for == ["default-model", "stock-model"]
