"""The Function App: POST /api/stock/ask, and the code that connects the parts.

Azure Functions finds the endpoint through the `app` object. The settings have the same names as in
the .NET app.
"""

import logging
import os
from functools import cache

import azure.functions as func
from azure.data.tables.aio import TableServiceClient
from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider
from langchain_core.language_models import BaseChatModel
from langchain_openai import AzureChatOpenAI, ChatOpenAI
from pydantic import BaseModel, ValidationError

from stock.agent.graph import StockAgent
from stock.agent.tools import StockTools
from stock.api.schemas import MAX_QUESTION_LENGTH, ErrorResponse, StockAnswer, StockQuestion, Usage
from stock.data.table_stock_store import TableStockStore

logger = logging.getLogger(__name__)
# The Azure SDK logs every storage request with all its headers; only its warnings are useful here.
logging.getLogger("azure.core.pipeline.policies.http_logging_policy").setLevel(logging.WARNING)

MODEL_TIMEOUT_SECONDS = 30

# ANONYMOUS means no function key. In Azure, App Service Authentication lets in only the .NET app's
# Managed Identity (infra/python-agent.bicep), and is_allowed_caller checks that it did.
app = func.FunctionApp(http_auth_level=func.AuthLevel.ANONYMOUS)


@app.route(route="stock/ask", methods=["POST"])
async def ask_stock(req: func.HttpRequest) -> func.HttpResponse:
    """Answers one question about stocks. The question and the answer are never logged."""
    if not is_allowed_caller(req):
        logger.error("Refused a request without the .NET app's identity: is App Service Authentication on?")
        return _json(401, ErrorResponse(error="unauthorized", message="Only the CyVault API may call this."))

    try:
        body = StockQuestion.model_validate_json(req.get_body())
    except ValidationError:
        message = f'The body must be JSON: {{ "question" }}, a text of 1-{MAX_QUESTION_LENGTH} characters.'
        return _json(400, ErrorResponse(error="invalid_question", message=message))

    agent = get_agent()
    if agent is None:
        return _json(503, ErrorResponse(error="not_configured", message="The stock agent isn't set up here."))

    try:
        reply = await agent.ask(body.question)
    except Exception:
        # Whatever failed (the model, a timeout, storage), the details go to the log, not to the caller.
        logger.exception("The stock agent couldn't answer")
        return _json(502, ErrorResponse(error="agent_failed", message="The stock agent couldn't answer. Try again shortly."))

    usage = Usage(
        model=reply.model,
        model_calls=reply.model_calls,
        input_tokens=reply.usage.input_tokens,
        cached_input_tokens=reply.usage.cached_input_tokens,
        output_tokens=reply.usage.output_tokens,
    )
    return _json(200, StockAnswer(answer=reply.answer, prompt_version=reply.prompt_version, usage=usage))


def is_allowed_caller(req: func.HttpRequest) -> bool:
    """True when App Service Authentication says the .NET app is calling, and always on your own computer.

    App Service checks the token and puts the caller's id in this header; it removes one that a caller
    sends. This is a safety net for when that sign-in is off or lets in too many. It isn't a sign-in of
    its own: with the sign-in off, someone who knows the .NET app's id could send the header themselves.
    """
    # Core Tools (`func start`) sets this. It's never Development in Azure, so there the check always runs.
    if _setting("AZURE_FUNCTIONS_ENVIRONMENT") == "Development":
        return True
    allowed = _setting("StockAgent__AllowedCallerId").lower()
    caller = req.headers.get("X-MS-CLIENT-PRINCIPAL-ID", "").strip().lower()
    return bool(allowed) and caller == allowed


def _json(status: int, body: BaseModel) -> func.HttpResponse:
    return func.HttpResponse(
        body.model_dump_json(by_alias=True), status_code=status, mimetype="application/json"
    )


# @cache runs a function once and then returns the same object, so the clients below are created on
# the first question and reused for every later one.


@cache
def get_agent() -> StockAgent | None:
    """The stock agent; None when no model is set up, as in local runs."""
    model_name = _setting("StockAgent__Model") or _setting("Assistant__DefaultModel")
    model = create_model(model_name) if model_name else None
    if model is None:
        return None
    return StockAgent(model, model_name, StockTools(create_store()))


def create_model(name: str) -> BaseChatModel | None:
    """The chat model client: the OpenAI API with a key, else Azure OpenAI with the Managed Identity."""
    if _setting("Assistant__Provider").lower() == "openai":
        key = _setting("Assistant__OpenAIApiKey")
        # A Key Vault reference that couldn't be resolved stays as its text: that's no key.
        if not key or key.startswith("@Microsoft.KeyVault"):
            return None
        # use_responses_api=False: the Chat Completions API, as the .NET app uses.
        return ChatOpenAI(
            model=name, api_key=key, timeout=MODEL_TIMEOUT_SECONDS, use_responses_api=False
        )

    endpoint = _setting("Assistant__Endpoint")
    if not endpoint:
        return None
    return AzureChatOpenAI(
        azure_endpoint=endpoint,
        azure_deployment=name,  # the .NET app's Bicep names each deployment after its model
        api_version="2024-10-21",
        azure_ad_async_token_provider=get_bearer_token_provider(
            get_credential(), "https://cognitiveservices.azure.com/.default"
        ),
        timeout=MODEL_TIMEOUT_SECONDS,
        use_responses_api=False,
    )


def create_store() -> TableStockStore:
    """The stock tables: a connection string locally (Azurite), the Managed Identity in Azure."""
    connection_string = _setting("StockStorage__ConnectionString")
    service_uri = _setting("StockStorage__TableServiceUri")
    if connection_string:
        service = TableServiceClient.from_connection_string(connection_string)
    elif service_uri:
        service = TableServiceClient(service_uri, credential=get_credential())
    else:
        raise RuntimeError("Set StockStorage__TableServiceUri or StockStorage__ConnectionString.")
    return TableStockStore(
        daily=service.get_table_client(_setting("StockStorage__DailyTableName") or "stockdaily"),
        news=service.get_table_client(_setting("StockStorage__NewsTableName") or "stocknews"),
    )


@cache
def get_credential() -> DefaultAzureCredential:
    """The Managed Identity in Azure, your `az login` locally."""
    return DefaultAzureCredential()


def _setting(name: str) -> str:
    """A setting's value, or "" when it isn't set."""
    return os.environ.get(name, "").strip()
