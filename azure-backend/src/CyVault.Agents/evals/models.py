"""Which AI model the evals use, from the same environment variables as the C# runner (EvalModels.cs).

    EVAL_FOUNDRY_ENDPOINT [+ EVAL_CHAT_DEPLOYMENT]   Azure (Foundry), signed in with `az login`
    otherwise OPENAI_API_KEY [+ EVAL_CHAT_MODEL]     the OpenAI API
"""

from collections.abc import Mapping
from dataclasses import dataclass

from azure.identity.aio import DefaultAzureCredential, get_bearer_token_provider
from langchain_core.language_models import BaseChatModel
from langchain_openai import AzureChatOpenAI, ChatOpenAI

from stock.agent.graph import PROMPT_VERSION

DEFAULT_MODEL = "gpt-5.4-mini"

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
            api_version="2024-10-21",
            api_key=None,  # else LangChain picks up OPENAI_API_KEY, which isn't for Azure
            azure_ad_async_token_provider=get_bearer_token_provider(
                DefaultAzureCredential(), "https://cognitiveservices.azure.com/.default"
            ),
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


def is_known_prompt_version(version: str) -> bool:
    """Whether EVAL_PROMPT_VERSION can be used here.

    Python has one stock prompt. A lead-* or accounts-* version is for another agent and changes
    nothing here, as in C#.
    """
    return version in ("", PROMPT_VERSION) or version.startswith(("lead-", "accounts-"))
