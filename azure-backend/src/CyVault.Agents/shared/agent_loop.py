"""The loop both agents share, as a LangGraph graph.

    START -> model -> (did the model ask for a tool?) -- no --> END
               ^                    |
               |                   yes
               +------ tools <------+

The model never reads the data itself. It asks for a tool, our code runs it, and the result goes
back to the model, until it has enough to write the answer.
Diagram: docs/azure/python-stock-agent-architecture.svg.
"""

import asyncio
import logging
import operator
from collections.abc import Awaitable, Callable
from dataclasses import dataclass
from pathlib import Path
from typing import Annotated, Any, Literal, TypedDict

from langchain_core.language_models import BaseChatModel
from langchain_core.messages import (
    AIMessage,
    AnyMessage,
    HumanMessage,
    InvalidToolCall,
    SystemMessage,
    ToolCall,
    ToolMessage,
)
from langgraph.graph import END, START, StateGraph
from langgraph.graph.message import add_messages
from langgraph.runtime import Runtime
from langsmith import tracing_context

from shared.tools import Clock, to_json

logger = logging.getLogger(__name__)

MAX_ROUNDS = 5
"""Most model calls for one question; in the last one the model may not ask for tools."""

RunTool = Callable[[str, dict[str, Any]], Awaitable[str]]
"""Runs one tool call: takes the tool's name and arguments, returns its result as JSON."""


@dataclass(frozen=True)
class Prompt:
    """The agent's instructions, with {0} where today's date goes, and the name they are recorded under."""

    version: str
    text: str


@dataclass(frozen=True)
class TokenUsage:
    """Tokens used. Cached input tokens are part of input_tokens, as the API counts them."""

    input_tokens: int = 0
    cached_input_tokens: int = 0
    output_tokens: int = 0

    def __add__(self, other: "TokenUsage") -> "TokenUsage":
        return TokenUsage(
            self.input_tokens + other.input_tokens,
            self.cached_input_tokens + other.cached_input_tokens,
            self.output_tokens + other.output_tokens,
        )


class AgentState(TypedDict):
    """What the loop remembers.

    A node returns only what is new. The function in each Annotated says how LangGraph adds that to
    the state: messages are appended, rounds and usage are summed.
    """

    messages: Annotated[list[AnyMessage], add_messages]
    rounds: Annotated[int, operator.add]
    usage: Annotated[TokenUsage, operator.add]


@dataclass(frozen=True)
class QuestionContext:
    """What belongs to one question only. LangGraph hands it to the nodes and then forgets it.

    One loop answers many questions at the same time, so this must never be kept on the loop itself:
    for the accounts agent, run_tool knows whose balances to read.
    """

    run_tool: RunTool


@dataclass(frozen=True)
class AgentReply:
    """The agent's answer and what it took to get it."""

    answer: str
    prompt_version: str
    model: str
    model_calls: int
    usage: TokenUsage


class AgentLoop:
    """Runs questions through one agent's model, prompt and tools. It keeps nothing between questions."""

    def __init__(
        self,
        agent_name: str,
        model: BaseChatModel,
        model_name: str,
        tool_definitions: list[dict[str, Any]],
        prompt: Prompt,
        clock: Clock,
    ) -> None:
        self._agent_name = agent_name
        self._model = model.bind_tools(tool_definitions)
        self._model_last_round = model.bind_tools(tool_definitions, tool_choice="none")
        self._model_name = model_name
        self._tool_names = {definition["function"]["name"] for definition in tool_definitions}
        self._prompt = prompt
        self._clock = clock

        graph = StateGraph(AgentState, context_schema=QuestionContext)
        graph.add_node("model", self._model_node)
        graph.add_node("tools", self._tools_node)
        graph.add_edge(START, "model")
        graph.add_conditional_edges("model", _next_step, {"tools": "tools", "end": END})
        graph.add_edge("tools", "model")
        self._graph = graph.compile()

    async def run(self, question: str, run_tool: RunTool) -> AgentReply:
        """Runs the loop for one question, with run_tool for the tool calls of this question only."""
        today = self._clock().strftime("%Y-%m-%d")
        start: AgentState = {
            "messages": [SystemMessage(self._prompt.text.replace("{0}", today)), HumanMessage(question)],
            "rounds": 0,
            "usage": TokenUsage(),
        }
        # LangChain can send whole conversations to LangSmith, a service of another company, when an
        # environment variable (LANGSMITH_TRACING) says so. This switches it off, whatever is set.
        with tracing_context(enabled=False):
            end = await self._graph.ainvoke(start, context=QuestionContext(run_tool))
        usage: TokenUsage = end["usage"]
        logger.info(
            "%s (%s) answered with prompt %s after %d model calls with %d input and %d output tokens",
            self._agent_name, self._model_name, self._prompt.version, end["rounds"],
            usage.input_tokens, usage.output_tokens,
        )
        answer = end["messages"][-1].text.strip()
        return AgentReply(answer, self._prompt.version, self._model_name, end["rounds"], usage)

    async def _model_node(self, state: AgentState) -> AgentState:
        """Sends the conversation so far to the AI model."""
        is_last_round = state["rounds"] + 1 == MAX_ROUNDS
        model = self._model_last_round if is_last_round else self._model
        message = await model.ainvoke(state["messages"])
        return {"messages": [message], "rounds": 1, "usage": usage_of(message)}

    async def _tools_node(
        self, state: AgentState, runtime: Runtime[QuestionContext]
    ) -> dict[str, list[ToolMessage]]:
        """Runs every tool call of the model's last message, all at the same time."""
        calls = _tool_calls(state["messages"][-1])
        for call in calls:
            # The model writes the name, so a made-up one could hold anything: it isn't logged.
            name = call["name"] if call["name"] in self._tool_names else "an unknown tool"
            logger.info("%s calls %s (round %d)", self._agent_name, name, state["rounds"])
        # gather returns the results in the order of the calls, whichever finishes first.
        results = await asyncio.gather(*(_run(call, runtime.context.run_tool) for call in calls))
        return {
            "messages": [
                ToolMessage(result, tool_call_id=call["id"]) for call, result in zip(calls, results)
            ]
        }


async def _run(call: ToolCall | InvalidToolCall, run_tool: RunTool) -> str:
    if call["type"] == "invalid_tool_call":
        return to_json({"error": "The arguments aren't valid JSON."})
    return await run_tool(call["name"], call["args"])


def _next_step(state: AgentState) -> Literal["tools", "end"]:
    """The conditional edge: on to the tools if the model asked for any, else the answer is ready."""
    wants_tools = bool(_tool_calls(state["messages"][-1]))
    return "tools" if wants_tools and state["rounds"] < MAX_ROUNDS else "end"


def _tool_calls(message: AIMessage) -> list[ToolCall | InvalidToolCall]:
    """The tool calls in a message.

    LangChain keeps calls whose arguments aren't valid JSON in a list of their own. They need a
    result too: the API refuses a conversation in which a tool call has none.
    """
    return [*message.tool_calls, *message.invalid_tool_calls]


def usage_of(message: AIMessage) -> TokenUsage:
    usage = message.usage_metadata
    if usage is None:
        return TokenUsage()
    cached = usage.get("input_token_details", {}).get("cache_read", 0)
    return TokenUsage(usage["input_tokens"], cached, usage["output_tokens"])


def read_prompt(file: Path) -> str:
    """An agent's instructions, with {0} where today's date goes.

    The file is a copy of the C# one, and a test keeps them equal. As in C#, one final line break
    isn't part of the prompt.
    """
    return file.read_text(encoding="utf-8").removesuffix("\n")
