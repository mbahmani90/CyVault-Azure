# CyVault.Agents

The stock agent in Python: a port of the C# `StockAgent` in `../CyVault.Api`. It answers questions about
S&P 500 stocks from the tables the C# nightly job fills. It only reads them.

**Status: phase 1, local only. Do not deploy it yet.** The endpoint is protected by a function key for now.
Managed Identity / Entra sign-in between the .NET app and this one comes in the phase that connects them.

Diagram: [python-stock-agent-architecture.svg](../../../docs/azure/python-stock-agent-architecture.svg)

## How it fits together

| Folder | What it does | Uses |
|---|---|---|
| `function_app.py` | The HTTP endpoint, and the code that connects the parts | everything |
| `stock/api` | The JSON of the request and the response | Pydantic |
| `stock/agent` | The loop, the prompt, the four tools and the checks on their input | LangGraph, Pydantic |
| `stock/domain` | The data classes, the allocation rule and the `StockStore` interface | plain Python only |
| `stock/data` | Reads Table Storage and turns rows into domain classes | Azure SDK |

`tests/test_layers.py` fails when a layer imports something it shouldn't.

A question goes through `stock/agent/graph.py`: the **model** node asks the AI model, the **tools** node runs
the tools it asked for, and they take turns until the model answers. There are at most 5 model calls, and in
the 5th the model may not ask for tools.

## Set up

You need Python 3.11, and for running it Azure Functions Core Tools v4 and Azurite. In PowerShell, from this folder:

```powershell
python -m venv .venv
.venv\Scripts\Activate.ps1
pip install -r requirements-dev.txt
```

## Test

```powershell
python -m pytest
```

No network, no real AI model and no costs. One test starts Azurite on free ports by itself, and is skipped when
Azurite isn't installed.

## Run

```powershell
Copy-Item local.settings.sample.json local.settings.json   # git-ignored
azurite --location ../../.azurite                          # in another terminal
func start --port 7072
```

```powershell
Invoke-RestMethod http://localhost:7072/api/stock/ask -Method Post -ContentType application/json `
  -Body '{"question": "Which stocks score best?"}'
```

With the sample settings no model is set up, so a valid question gets a 503. For real answers, set
`Assistant__Provider` to `openai` and `Assistant__OpenAIApiKey` in `local.settings.json`; those calls cost money.
The stock tables must exist and have data: the .NET app creates them locally, and its nightly job fills them.

## The endpoint

`POST /api/stock/ask` with `{ "question": "..." }`, 1 to 1000 characters.

| Status | Body |
|---|---|
| 200 | `{ "answer", "promptVersion", "usage": { "model", "inputTokens", "cachedInputTokens", "outputTokens" } }` |
| 400 | `{ "error": "invalid_question", "message" }`: not JSON, wrong length or unknown fields |
| 502 | `{ "error": "agent_failed", "message" }`: the model or storage failed; the details are only in the log |
| 503 | `{ "error": "not_configured", "message" }`: no model is set up |

## Settings

The names are the .NET app's.

| Setting | Meaning |
|---|---|
| `StockStorage__ConnectionString` | Local only (Azurite). When it's set, the next one isn't used |
| `StockStorage__TableServiceUri` | The table service in Azure, read with the Managed Identity |
| `StockStorage__DailyTableName`, `StockStorage__NewsTableName` | Default `stockdaily` and `stocknews` |
| `StockAgent__Model` | The model; when empty, `Assistant__DefaultModel` |
| `Assistant__Provider` | `openai` uses the OpenAI API with `Assistant__OpenAIApiKey`; anything else uses Azure OpenAI |
| `Assistant__Endpoint` | The Azure OpenAI address, used with the Managed Identity |

## Differences from the C# agent

The tools, their results and the allocation are the same; `tests/golden_csharp.json` has results made by the C#
code to compare with. What is different:

- **Wrong tool input is refused, not repaired.** For `count: 50`, C# quietly uses 25. Here Pydantic refuses it and
  the model gets `{ "error": "count: Input should be less than or equal to 25." }`, so it can try again. The same
  goes for values of the wrong type, which C# rounds or ignores, and for an amount written as `"2,000"`.
- Arguments that are valid JSON but not an object (such as `[1]`) fail the request with a 502. LangChain refuses
  them before our code sees them.
- When the model sends broken JSON for one of several calls, LangChain moves that call to the end of the round.
- The model name is used as it is. The .NET app checks it against its `Assistant__Models` list; this one doesn't.
- A model that is busy or too slow is a 502 here; the .NET endpoint returns 503 or 504.

The prompt is a copy of the C# `stock-v3.md`, and a test fails when the two are no longer equal.
