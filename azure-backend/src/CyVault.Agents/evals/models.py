"""Which AI model the evals use, from the same environment variables as the C# runner (EvalModels.cs).

    EVAL_FOUNDRY_ENDPOINT [+ EVAL_CHAT_DEPLOYMENT]   Azure (Foundry), signed in with `az login`
    otherwise OPENAI_API_KEY [+ EVAL_CHAT_MODEL]     the OpenAI API

The accounts agent's search also needs an embedding model, from the same place:
EVAL_EMBEDDING_DEPLOYMENT on Azure, EVAL_EMBEDDING_MODEL at OpenAI.
"""

from collections.abc import Mapping
from dataclasses import dataclass

from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider
from langchain_core.embeddings import Embeddings
from langchain_core.language_models import BaseChatModel
from langchain_openai import AzureChatOpenAI, AzureOpenAIEmbeddings, ChatOpenAI, OpenAIEmbeddings

from stock.agent.graph import PROMPT_VERSION

DEFAULT_MODEL = "gpt-5.4-mini"
DEFAULT_EMBEDDING_MODEL = "text-embedding-3-small"
"""The model the .NET app fills the search index with."""

AZURE_API_VERSION = "2024-10-21"
AZURE_SCOPE = "https://cognitiveservices.azure.com/.default"

# The .NET clients' values: the same time limit and number of tries on both sides.
MAX_RETRIES = 3
OPENAI_TIMEOUT_SECONDS = 100
FOUNDRY_TIMEOUT_SECONDS = 60


@dataclass(frozen=True)
class EvalModel:
    """The model's client, and the names the results file records."""

    provider: str
    name: str
    chat: BaseChatModel


def model_from_env(
    env: Mapping[str, str], model: str | None = None, max_retries: int = MAX_RETRIES
) -> EvalModel | None:
    """The model to run the evals with; None when no model is set up.

    `model` asks for another model (or Azure deployment) than the environment's, at the same provider.
    """

    def setting(name: str) -> str:
        return env.get(name, "").strip()

    if endpoint := setting("EVAL_FOUNDRY_ENDPOINT"):
        name = model or setting("EVAL_CHAT_DEPLOYMENT") or DEFAULT_MODEL
        chat = AzureChatOpenAI(
            azure_endpoint=endpoint,
            azure_deployment=name,
            api_version=AZURE_API_VERSION,
            api_key=None,  # else LangChain picks up OPENAI_API_KEY, which isn't for Azure
            azure_ad_async_token_provider=get_bearer_token_provider(DefaultAzureCredential(), AZURE_SCOPE),
            timeout=FOUNDRY_TIMEOUT_SECONDS,
            max_retries=max_retries,
            use_responses_api=False,
        )
        return EvalModel("foundry", name, chat)

    if key := setting("OPENAI_API_KEY"):
        name = model or setting("EVAL_CHAT_MODEL") or DEFAULT_MODEL
        chat = ChatOpenAI(
            model=name,
            api_key=key,
            timeout=OPENAI_TIMEOUT_SECONDS,
            max_retries=max_retries,
            use_responses_api=False,
        )
        return EvalModel("openai", name, chat)

    return None


def embeddings_from_env(env: Mapping[str, str]) -> Embeddings | None:
    """The embedding model, at the same provider as the chat model; None when none is set up."""

    def setting(name: str) -> str:
        return env.get(name, "").strip()

    # check_embedding_ctx_length=False sends the texts as they are. Otherwise LangChain first downloads
    # a word list to count tokens.
    if endpoint := setting("EVAL_FOUNDRY_ENDPOINT"):
        name = setting("EVAL_EMBEDDING_DEPLOYMENT") or DEFAULT_EMBEDDING_MODEL
        return AzureOpenAIEmbeddings(
            azure_endpoint=endpoint,
            azure_deployment=name,
            model=name,
            api_version=AZURE_API_VERSION,
            api_key=None,  # as for the chat model
            azure_ad_async_token_provider=get_bearer_token_provider(DefaultAzureCredential(), AZURE_SCOPE),
            timeout=FOUNDRY_TIMEOUT_SECONDS,
            max_retries=MAX_RETRIES,
            check_embedding_ctx_length=False,
        )
    if key := setting("OPENAI_API_KEY"):
        return OpenAIEmbeddings(
            model=setting("EVAL_EMBEDDING_MODEL") or DEFAULT_EMBEDDING_MODEL,
            api_key=key,
            timeout=OPENAI_TIMEOUT_SECONDS,
            max_retries=MAX_RETRIES,
            check_embedding_ctx_length=False,
        )
    return None


def is_known_prompt_version(version: str, released: str = PROMPT_VERSION) -> bool:
    """Whether EVAL_PROMPT_VERSION can be used for the agent whose one prompt is `released`.

    A version of another agent (lead-*, accounts-* or stock-*) changes nothing here, as in C#.
    """
    own_agent = released.split("-")[0]
    others = tuple(f"{agent}-" for agent in ("lead", "accounts", "stock") if agent != own_agent)
    return version in ("", released) or version.startswith(others)
