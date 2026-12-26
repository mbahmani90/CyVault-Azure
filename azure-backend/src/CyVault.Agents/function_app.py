"""The Function App: POST /api/stock/ask and /api/accounts/ask, and the code that connects the parts.

Azure Functions finds the endpoint through the `app` object. The settings have the same names as in
the .NET app.
"""

import logging
import os
from collections.abc import Awaitable, Callable
from functools import cache

import azure.functions as func
from azure.data.tables.aio import TableServiceClient
from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider
from azure.search.documents.aio import SearchClient
from langchain_core.embeddings import Embeddings
from langchain_core.language_models import BaseChatModel
from langchain_openai import AzureChatOpenAI, AzureOpenAIEmbeddings, ChatOpenAI, OpenAIEmbeddings
from pydantic import BaseModel, ValidationError

from accounts.agent.graph import AccountsAgent
from accounts.api.schemas import AccountsAnswer, AccountsQuestion
from accounts.data.ai_search_balances import AiSearchBalances
from accounts.data.table_balance_store import TableBalanceStore
from accounts.domain.user_id import UserId
from shared.agent_loop import AgentReply
from shared.safe_errors import describe
from shared.schemas import MAX_QUESTION_LENGTH, ErrorResponse, Usage
from stock.agent.graph import StockAgent
from stock.agent.tools import StockTools
from stock.api.schemas import StockAnswer, StockQuestion
from stock.data.table_stock_store import TableStockStore

logger = logging.getLogger(__name__)
# These libraries can log whole requests. In the address of a table row is the user's id, and in a request
# to the model are their balances. So only their warnings are let through, whatever level the app logs at.
for library in ("azure", "azure.core.pipeline.policies.http_logging_policy", "openai", "httpx", "httpcore"):
    logging.getLogger(library).setLevel(logging.WARNING)

MODEL_TIMEOUT_SECONDS = 30
AZURE_OPENAI_API_VERSION = "2024-10-21"

# ANONYMOUS means no function key. In Azure, App Service Authentication lets in only the .NET app's
# Managed Identity (infra/python-agent.bicep), and is_allowed_caller checks that it did.
app = func.FunctionApp(http_auth_level=func.AuthLevel.ANONYMOUS)


@app.route(route="stock/ask", methods=["POST"])
async def ask_stock(req: func.HttpRequest) -> func.HttpResponse:
    """Answers one question about stocks. The question and the answer are never logged."""
    if not is_allowed_caller(req):
        return _refused()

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

    return _json(200, StockAnswer(answer=reply.answer, prompt_version=reply.prompt_version, usage=_usage(reply)))


@app.route(route="accounts/ask", methods=["POST"])
async def ask_accounts(req: func.HttpRequest) -> func.HttpResponse:
    """Answers one question about one user's own balances.

    The user's id comes from the .NET app, which took it from the user's token. Nothing private is ever
    logged: not the question, the answer or the id, and of an error only what describe() says.
    """
    if not is_allowed_caller(req):
        return _refused()

    try:
        body = AccountsQuestion.model_validate_json(req.get_body())
    except ValidationError:
        message = (
            f'The body must be JSON: {{ "question", "userId" }}, a text of 1-{MAX_QUESTION_LENGTH} '
            "characters and a GUID."
        )
        return _json(400, ErrorResponse(error="invalid_request", message=message))

    agent = get_accounts_agent()
    if agent is None:
        return _json(503, ErrorResponse(error="not_configured", message="The accounts agent isn't set up here."))

    try:
        reply = await agent.ask(body.question, UserId(body.user_id))
    except Exception as error:
        # Not logger.exception: the text of the error can have the user's id or balances in it.
        logger.error("The accounts agent couldn't answer: %s", describe(error))
        return _json(502, ErrorResponse(error="agent_failed", message="The accounts agent couldn't answer. Try again shortly."))

    return _json(200, AccountsAnswer(answer=reply.answer, prompt_version=reply.prompt_version, usage=_usage(reply)))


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


def _refused() -> func.HttpResponse:
    logger.error("Refused a request without the .NET app's identity: is App Service Authentication on?")
    return _json(401, ErrorResponse(error="unauthorized", message="Only the CyVault API may call this."))


def _usage(reply: AgentReply) -> Usage:
    return Usage(
        model=reply.model,
        model_calls=reply.model_calls,
        input_tokens=reply.usage.input_tokens,
        cached_input_tokens=reply.usage.cached_input_tokens,
        output_tokens=reply.usage.output_tokens,
    )


def _json(status: int, body: BaseModel) -> func.HttpResponse:
    return func.HttpResponse(
        body.model_dump_json(by_alias=True), status_code=status, mimetype="application/json"
    )


# @cache runs a function once and then returns the same object, so the clients below are created on
# the first question and reused for every later one, whoever asks. So nothing in them may be about a user.


@cache
def get_agent() -> StockAgent | None:
    """The stock agent; None when no model is set up, as in local runs."""
    model_name = _setting("StockAgent__Model") or _setting("Assistant__DefaultModel")
    model = create_model(model_name) if model_name else None
    if model is None:
        return None
    return StockAgent(model, model_name, StockTools(create_store()))


@cache
def get_accounts_agent() -> AccountsAgent | None:
    """The accounts agent; None when the model, the embedding model or the search isn't set up."""
    model_name = _setting("AccountsAgent__Model") or _setting("Assistant__DefaultModel")
    model = create_model(model_name) if model_name else None
    embeddings = create_embeddings()
    search = create_balance_search()
    if model is None or embeddings is None or search is None:
        return None
    return AccountsAgent(model, model_name, create_balance_store(), AiSearchBalances(search, embeddings))


def create_model(name: str) -> BaseChatModel | None:
    """The chat model client: the OpenAI API with a key, else Azure OpenAI with the Managed Identity."""
    if _setting("Assistant__Provider").lower() == "openai":
        key = _openai_key()
        if not key:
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
        api_version=AZURE_OPENAI_API_VERSION,
        azure_ad_async_token_provider=_model_token_provider(),
        timeout=MODEL_TIMEOUT_SECONDS,
        use_responses_api=False,
    )


def create_embeddings() -> Embeddings | None:
    """The embedding model, from the same place as the chat model."""
    name = _setting("Assistant__EmbeddingDeployment")
    # check_embedding_ctx_length=False sends the texts as they are. Otherwise LangChain first downloads
    # a word list to count tokens, which short search texts don't need.
    if name and _setting("Assistant__Provider").lower() == "openai":
        key = _openai_key()
        if not key:
            return None
        return OpenAIEmbeddings(
            model=name, api_key=key, timeout=MODEL_TIMEOUT_SECONDS, check_embedding_ctx_length=False
        )

    endpoint = _setting("Assistant__Endpoint")
    if not name or not endpoint:
        return None
    return AzureOpenAIEmbeddings(
        azure_endpoint=endpoint,
        azure_deployment=name,
        model=name,
        api_version=AZURE_OPENAI_API_VERSION,
        azure_ad_async_token_provider=_model_token_provider(),
        timeout=MODEL_TIMEOUT_SECONDS,
        check_embedding_ctx_length=False,
    )


def _openai_key() -> str:
    """The key of the OpenAI API, or "" when there is none."""
    key = _setting("Assistant__OpenAIApiKey")
    # A Key Vault reference that couldn't be resolved stays as its text: that's no key.
    return "" if key.startswith("@Microsoft.KeyVault") else key


def _model_token_provider() -> Callable[[], Awaitable[str]]:
    """Gives the Azure OpenAI clients a token of the Managed Identity."""
    return get_bearer_token_provider(get_credential(), "https://cognitiveservices.azure.com/.default")


def create_balance_search() -> SearchClient | None:
    """The balances index, read with the Managed Identity. The .NET app creates and fills it."""
    endpoint = _setting("Search__Endpoint")
    if not endpoint:
        return None
    return SearchClient(endpoint, _setting("Search__IndexName") or "balances", get_credential())


def create_balance_store() -> TableBalanceStore:
    """The balances table: a connection string locally (Azurite), the Managed Identity in Azure."""
    service = create_table_service("BalanceStorage")
    return TableBalanceStore(service.get_table_client(_setting("BalanceStorage__TableName") or "balances"))


def create_store() -> TableStockStore:
    """The stock tables: a connection string locally (Azurite), the Managed Identity in Azure."""
    service = create_table_service("StockStorage")
    return TableStockStore(
        daily=service.get_table_client(_setting("StockStorage__DailyTableName") or "stockdaily"),
        news=service.get_table_client(_setting("StockStorage__NewsTableName") or "stocknews"),
    )


def create_table_service(section: str) -> TableServiceClient:
    """The table service of one group of settings, e.g. StockStorage."""
    connection_string = _setting(f"{section}__ConnectionString")
    service_uri = _setting(f"{section}__TableServiceUri")
    if connection_string:
        return TableServiceClient.from_connection_string(connection_string)
    if service_uri:
        return TableServiceClient(service_uri, credential=get_credential())
    raise RuntimeError(f"Set {section}__TableServiceUri or {section}__ConnectionString.")


@cache
def get_credential() -> DefaultAzureCredential:
    """The Managed Identity in Azure, your `az login` locally."""
    return DefaultAzureCredential()


def _setting(name: str) -> str:
    """A setting's value, or "" when it isn't set."""
    return os.environ.get(name, "").strip()
