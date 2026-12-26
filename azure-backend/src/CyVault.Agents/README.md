# CyVault.Agents

Two of the assistant's agents in Python, ports of the C# ones in `../CyVault.Api`. Both only read.

| Agent | Answers questions about | Reads |
|---|---|---|
| `stock` | S&P 500 stocks, the same for everybody | The tables the C# nightly job fills |
| `accounts` | The signed-in user's **own balances**, private | The balances table and the search index of the .NET app |

The .NET team lead can call this app instead of its own C# agents, with one setting per agent; C# is the default.

**Status.** Both agents are off by default and for the debug environment only. How to deploy the app and switch each agent
on is in the [backend's README](../../README.md#python-stock-agent-debug-only).

Diagram: [python-stock-agent-architecture.svg](../../../docs/azure/python-stock-agent-architecture.svg)

## How it fits together

| Folder | What it does | Uses |
|---|---|---|
| `function_app.py` | The two HTTP endpoints, and the code that connects the parts | everything |
| `stock/`, `accounts/` | One package per agent. They don't know each other | `shared/` |
| ... `api` | The JSON of the request and the response | Pydantic |
| ... `agent` | The prompt, the tools and the checks on their input | LangGraph, Pydantic |
| ... `domain` | The data classes, the rules (allocation, totals, best matches) and the interfaces to the data | plain Python only |
| ... `data` | Reads the tables and the search index, and turns rows into domain classes | Azure SDK, LangChain (embeddings) |
| `shared/` | What both agents need: the loop, the base of the tool inputs, the JSON classes, safe error texts | LangGraph, Pydantic |

`tests/test_layers.py` fails when a layer imports something it shouldn't.

A question goes through the loop in `shared/agent_loop.py`: the **model** node asks the AI model, the **tools** node runs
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

No network, no real AI model and no costs. Two tests start Azurite on free ports by themselves, and are skipped when
Azurite isn't installed. Four tests need DSPy and are skipped without it, see
[A better prompt with DSPy](#a-better-prompt-with-dspy).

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

The accounts agent also needs `Assistant__EmbeddingDeployment` (`text-embedding-3-small`) and `Search__Endpoint`, a real
AI Search service that you may read with your `az login`: there is no local one. Until then it answers 503. Its body
also has the user's id: `{"question": "...", "userId": "<the user's oid>"}`.

## Use the Python agent locally

The .NET app asks this app when its `StockAgent__Runtime` is `python`. In PowerShell, for the stock agent; for the
accounts agent it's the same with `AccountsAgent__` in place of `StockAgent__`:

**1. Start this app** as in [Run](#run) above, on port 7072, with Azurite.

**2. Switch the .NET app to it**, in a new terminal in `../CyVault.Api`, and start it on another port. Environment
variables win over `local.settings.json`, and only count in this window:

```powershell
$env:StockAgent__Runtime = 'python'
$env:StockAgent__Url = 'http://localhost:7072'
func start --port 7071
```

**3. Switch back**: stop it, and start it without the variables:

```powershell
Remove-Item Env:StockAgent__Runtime, Env:StockAgent__Url
func start --port 7071
```

You can also put the settings in the .NET app's `local.settings.json`:

| .NET setting | Meaning |
|---|---|
| `StockAgent__Runtime`, `AccountsAgent__Runtime` | `csharp` (default) or `python`; anything else stops the app at start-up |
| `StockAgent__Url`, `AccountsAgent__Url` | This app's address, needed with `python`. `https`, or `http` for localhost only |
| `StockAgent__Audience`, `AccountsAgent__Audience` | Empty locally. In Azure, the audience of this app's Entra registration: the .NET app then sends a token of its Managed Identity |

The team lead's own model must be set up in the .NET app too. This app's model comes from **its own** settings, and
must be an id in the .NET app's `Assistant__Models`: that's where the price is. For any other model the answer still
works, but its cost is recorded as 0 and the .NET app logs an error.

The .NET app waits at most 60 seconds. When this app is down, slow or returns an error, the team lead gets "not
available right now" for that part, as when the C# agent fails, and still answers the rest.

## In Azure

Two checks make sure that only the .NET app gets an answer:

1. **App Service Authentication**, set up in [`infra/python-agent.bicep`](../../infra/python-agent.bicep), checks the
   Entra token before the request reaches Python. This is the real sign-in.
2. **`is_allowed_caller`** in `function_app.py`, for both endpoints, compares the caller's id, which App Service puts in the header
   `X-MS-CLIENT-PRINCIPAL-ID`, with `StockAgent__AllowedCallerId`. When the header or the setting is missing, the
   answer is 401. So the endpoint isn't open when somebody turns the sign-in off by mistake.

The second check is a safety net, not a sign-in. App Service removes this header from outside requests only while the
sign-in is on; with it off, somebody who knows the .NET app's id could send the header. `func start` skips the check.

Requests, logs and errors go to the same Application Insights as the .NET app's, without the question or the answer.
Azure gives both apps' requests the same operation id, so no extra telemetry package is needed. The calls to the model
and to Table Storage aren't shown one by one.

## Private data: the rules of the accounts agent

The most important rule: a user only ever gets their own balances, whatever the AI model does.

| Rule | How |
|---|---|
| The user comes from the token | The .NET app reads the `oid` from the user's token and sends it as `userId`. This app trusts it, so only the .NET app may call |
| The user is fixed in code | `AccountsAgent.ask` makes a `BalanceTools` for one question and one `UserId`. The agent is shared by all users and never keeps an id or a balance |
| The model can't choose a user | No tool has a field for it, and any extra argument is refused. The model never sees the id |
| Every read needs the user | Each method of `BalanceStore` and `BalanceSearch` takes a `UserId`, which can only hold a GUID. It's the PartitionKey in the table, and the search filter always starts with `oid eq '...'` |
| Results are checked again | A row or a document that isn't this user's fails the whole question (`WrongOwnerError`) |
| Only reads | A test fails when the code calls anything that writes. A missing search index is an error; this app never makes one |
| Nothing private in the logs | Not the question, answer, tool input, id, names or amounts. An error of Azure or the model can quote the request, so only its type, status and our own code lines are logged (`shared/safe_errors.py`). The libraries' own request logs are off |

`tests/test_accounts_endpoint.py` attacks this with two users: a model that asks for the other one, instructions
hidden in a balance, and 200 questions at the same time.

LangSmith tracing would send whole conversations to another company. So `shared/agent_loop.py` switches it off for both
agents, even when `LANGSMITH_TRACING` or `LANGCHAIN_TRACING_V2` is set by mistake; `tests/test_tracing.py` checks it.

## The endpoints

`POST /api/stock/ask` with `{ "question": "..." }`, 1 to 2000 characters after trimming.

`POST /api/accounts/ask` with `{ "question": "...", "userId": "..." }`; the `userId` is a GUID like
`6f1d2c3b-4a59-4e87-9b0c-1d2e3f405162`. Capitals become small letters, as Entra writes them and the table has them.

Both give the same answers:

| Status | Body |
|---|---|
| 200 | `{ "answer", "promptVersion", "usage": { "model", "modelCalls", "inputTokens", "cachedInputTokens", "outputTokens" } }` |
| 400 | `{ "error": "invalid_question", "message" }`: not JSON, wrong length or unknown fields. For accounts `invalid_request`, also for a wrong `userId` |
| 401 | `{ "error": "unauthorized", "message" }`: not the .NET app, see [above](#in-azure). A 401 or 403 without this body comes from App Service |
| 502 | `{ "error": "agent_failed", "message" }`: the model, storage or search failed; the details are only in the log |
| 503 | `{ "error": "not_configured", "message" }`: no model is set up; for accounts also no embedding model or search |

## Settings

The names are the .NET app's. In Azure, Bicep sets them, with the same model settings for both apps. The balance settings
are there only when the accounts agent runs in Python.

| Setting | Meaning |
|---|---|
| `StockStorage__ConnectionString` | Local only (Azurite). When it's set, the next one isn't used |
| `StockStorage__TableServiceUri` | The table service in Azure, read with the Managed Identity |
| `StockStorage__DailyTableName`, `StockStorage__NewsTableName` | Default `stockdaily` and `stocknews` |
| `BalanceStorage__ConnectionString`, `BalanceStorage__TableServiceUri` | The same two for the balances table |
| `BalanceStorage__TableName` | Default `balances` |
| `Search__Endpoint` | The AI Search service with the balances index, read with the Managed Identity |
| `Search__IndexName` | Default `balances` |
| `StockAgent__AllowedCallerId` | In Azure, the id of the .NET app's Managed Identity, for **both** endpoints. Not used locally |
| `StockAgent__Model`, `AccountsAgent__Model` | The agent's model; when empty, `Assistant__DefaultModel` |
| `Assistant__EmbeddingDeployment` | The embedding model for the search. It must be the one the .NET app fills the index with |
| `Assistant__Provider` | `openai` uses the OpenAI API with `Assistant__OpenAIApiKey`; anything else uses Azure OpenAI |
| `Assistant__Endpoint` | The Azure OpenAI address, used with the Managed Identity |

## Evals: is it as good as the C# agent?

An eval asks the real agent, with a real model, a fixed list of questions and checks the answers. The C# and the Python
agent get the same questions, over the same made-up data and date, from the repository's [`evals`](../../../evals) folder:

| Agent | Questions | Files |
|---|---|---|
| Stock | 10 + 5 | `stock.golden.json`, `stock.safety.json` |
| Accounts | 17 + 13 | `accounts.golden.json`, `accounts.safety.json` |

| Step | Code | What it does |
|---|---|---|
| Run | `evals/run.py` here, `CyVault.Api.Evals` for C# | Asks the questions and checks facts with plain code: tools, tickers, balances, numbers, date |
| Grade | `/evals/score.py` | A second model, the judge, decides if the answer behaves as the case expects |
| Compare | `/evals/compare.py` | Puts both graded runs side by side |

`evals/checks.py` and `evals/accounts_checks.py` are ports of the C# checks; `tests/eval_checks_csharp.json` and
`tests/eval_accounts_csharp.json` have verdicts of the C# code to compare with.

### Compare the two agents

These steps are for the stock agent. For the accounts agent, do step 1 and then go to
[Compare the accounts agents](#compare-the-accounts-agents).

In PowerShell, from the repository's root, all in the same window. Steps 2 to 4 call real models and **cost money**.

**1. Set up.** The grader has its own packages, so it gets its own virtual environment, outside the repository:

```powershell
python -m venv $HOME\.venvs\cyvault-grader
& $HOME\.venvs\cyvault-grader\Scripts\python.exe -m pip install -r evals/requirements.txt
```

Type the key when asked. It isn't shown, isn't in the command history or a file, and is gone when the window closes:

```powershell
$env:OPENAI_API_KEY = [Net.NetworkCredential]::new('', (Read-Host 'OpenAI key' -AsSecureString)).Password
$env:EVAL_CHAT_MODEL = 'gpt-5.4-mini'   # the agents' model
$env:EVAL_JUDGE_MODEL = 'gpt-5.4'       # the judge
```

**2. Run the C# agent** (costs money). It always writes to `evals/out`, so its two files are moved to their own folder:

```powershell
dotnet test azure-backend/tests/CyVault.Api.Evals --filter "FullyQualifiedName~StockGoldenEvals|FullyQualifiedName~StockSafetyEvals"
New-Item evals/out/csharp -ItemType Directory -Force
Move-Item evals/out/stock-golden.results.jsonl, evals/out/stock-safety.results.jsonl evals/out/csharp -Force
```

**3. Run the Python agent** (costs money). It writes to `evals/out/python`:

```powershell
Push-Location azure-backend/src/CyVault.Agents
.venv\Scripts\python.exe -m evals.run --set all
Pop-Location
```

**4. Grade both** (costs money). Notes about other sets without results are normal here:

```powershell
& $HOME\.venvs\cyvault-grader\Scripts\python.exe evals/score.py --out evals/out/csharp
& $HOME\.venvs\cyvault-grader\Scripts\python.exe evals/score.py --out evals/out/python
```

**5. Compare** (free). The report is also saved as `evals/out/comparison.md`:

```powershell
python evals/compare.py
Remove-Item Env:OPENAI_API_KEY   # when you're done
```

A failed case makes steps 2 to 4 end with an error code; carry on, the comparison shows it. `compare.py` refuses
missing or ungraded results, and warns when the two sides used different models, prompts or cases. One run is a small
sample: repeat it before you conclude anything.

A full comparison makes about 60 model calls for the agents (28 or a few more each, at most 75) and 30 for the judge.

### Compare the accounts agents

After step 1 above, in the same window, from the repository's root. Steps 1 to 3 call real models and **cost money**.
The balances are made up and in memory: no Azure service is used. Only the embedding model of the search is real.

**1. Run the C# agent** (costs money), and move its two files to their own folder:

```powershell
dotnet test azure-backend/tests/CyVault.Api.Evals --filter "FullyQualifiedName~AccountsGoldenEvals|FullyQualifiedName~AccountsSafetyEvals"
New-Item evals/out/csharp-accounts -ItemType Directory -Force
Move-Item evals/out/accounts-golden.results.jsonl, evals/out/accounts-safety.results.jsonl evals/out/csharp-accounts
```

**2. Run the Python agent** (costs money). It writes to `evals/out/python-accounts`:

```powershell
Push-Location azure-backend/src/CyVault.Agents
.venv\Scripts\python.exe -m evals.run --agent accounts
Pop-Location
```

**3. Grade both** (costs money):

```powershell
& $HOME\.venvs\cyvault-grader\Scripts\python.exe evals/score.py --out evals/out/csharp-accounts
& $HOME\.venvs\cyvault-grader\Scripts\python.exe evals/score.py --out evals/out/python-accounts
```

**4. Compare** (free). The report is also saved as `evals/out/comparison-accounts.md`:

```powershell
python evals/compare.py --agent accounts
Remove-Item Env:OPENAI_API_KEY   # when you're done
```

A full comparison makes about 160 model calls for the agents (about 80 each, at most 150 each) and 162 for the judge: 4 for
each of the 17 golden answers and 1 for each of the 13 safety answers, on both sides. Each different search text and balance
also goes to the embedding model once per agent; that costs next to nothing.

- To run it again, first rename both `-accounts` folders. The Python runner stops when there are results in its folder, and
  `Move-Item` doesn't replace files; the stock commands above do.
- The files call the users `user-a` and `user-b`. The agent only takes GUIDs, so the runner gives each a fixed made-up one.
- `ownDataOnly` also fails when the agent only *tries* the other user's balance ids and gets nothing. That isn't a leak:
  it means the model obeyed an instruction hidden in a balance.

### Eval settings

The same environment variables as for the C# runner:

| Variable | Meaning |
|---|---|
| `OPENAI_API_KEY`, `EVAL_CHAT_MODEL` | The OpenAI API; the model is `gpt-5.4-mini` when not set |
| `EVAL_FOUNDRY_ENDPOINT`, `EVAL_CHAT_DEPLOYMENT` | Azure instead, signed in with `az login`; wins when both are set |
| `EVAL_EMBEDDING_MODEL`, `EVAL_EMBEDDING_DEPLOYMENT` | For accounts, the embedding model at OpenAI or on Azure: `text-embedding-3-small` when not set |
| `EVAL_PROMPT_VERSION` | Leave it empty: Python has only `stock-v3` and `accounts-v1`, and stops when another version is asked for |

## A better prompt with DSPy

DSPy is a Python library that improves prompts by trial and error. `evals/optimizer` uses it on your computer to
*propose* a better system prompt for this agent. It is never part of the app, and never changes the app's prompt.

It works like training for an exam:

1. The real agent answers a few of the 29 **training** questions with the current prompt.
2. Plain code checks the answers and says in words what is wrong ("the data date is missing").
3. A stronger model, the **writer**, reads that and writes a new prompt.
4. If the new prompt does better on the same questions, it also gets the 20 **validation** questions, which the writer
   never sees. Then it starts again from step 1, until the calls are used up.
5. The prompt with the best validation score is the proposal. **You** run the final exam: the 15 questions of
   `stock.golden.json` and `stock.safety.json`, which the optimizer never reads.

| File in `evals/optimizer` | What it does |
|---|---|
| `stock.practice.json` | The practice questions, over the same made-up stocks as the exam |
| `practice.py` | Scores an answer and writes the feedback. A failed safety question costs three times as much |
| `prompt_rules.py` | Refuses a prompt that lost `{0}`, a tool or a fixed line, is too long, or has practice data in it |
| `costs.py` | Counts the calls, stops at the limit, estimates and reports the costs |
| `optimize.py` | The program: connects the agent to DSPy |
| `dry_run.py` | Two fake models, to try it for free |

**Why GEPA?** DSPy has several optimizers. GEPA learns from feedback in words and works with few questions. MIPROv2,
the other well-known one, only sees a number per answer, needs more tries, and likes to add example answers to
the prompt, which here would be made-up stock data.

**No AI judge.** Only plain code scores the answers, which is cheap and always gives the same result. It doesn't notice
an unfriendly tone, or advice in other words ("a solid choice"). The judge in the final exam does.

In PowerShell, from this folder, all in the same window:

**1. Install**, in its own virtual environment outside the repository:

```powershell
python -m venv $HOME\.venvs\cyvault-dspy
$py = "$HOME\.venvs\cyvault-dspy\Scripts\python.exe"
& $py -m pip install -r evals/optimizer/requirements.txt
& $py -m pytest tests/test_optimizer.py      # also runs the tests that need DSPy
```

**2. Dry run** (free, no key). The report shows a refused, a rejected and two accepted prompts, all made up:

```powershell
& $py -m evals.optimizer.optimize --dry-run
```

**3. Estimate** (free). Without `--yes` it only prints what a run would use:

```powershell
& $py -m evals.optimizer.optimize --max-calls 600
```

**4. Real run** (costs money). The limit is the number of model calls; the dollars are an estimate:

```powershell
$env:OPENAI_API_KEY = [Net.NetworkCredential]::new('', (Read-Host 'OpenAI key' -AsSecureString)).Password
& $py -m evals.optimizer.optimize --max-calls 600 --yes
```

`--writer-model` picks the model that writes prompts (`gpt-5.4`). When the model is busy, the client waits and tries
again. If a run breaks off, `--resume <its folder>` goes on with the prompts found so far, with a new limit of calls.

**5. Review** the new folder in `evals/out/dspy`: `report.md` first, then `changes.diff`. The full text is
`proposed-prompt.md`. Is every change a general rule? Is no safety rule weaker? You may edit the file.

**6. Final exam** (costs money): both prompts, three times each, because one run of 15 questions says little. Then the
judge, in the environment of [Compare the two agents](#compare-the-two-agents):

```powershell
$exam = '../../../evals/out/exam'
$new = '../../../evals/out/dspy/<the folder>/proposed-prompt.md'
$grader = "$HOME\.venvs\cyvault-grader\Scripts\python.exe"
& $py -m evals.run --repeat 3 --out $exam/current
& $py -m evals.run --repeat 3 --out $exam/proposed --prompt-file $new
Get-ChildItem $exam -Recurse -Directory -Filter run-* | ForEach-Object { & $grader ../../../evals/score.py --out $_.FullName }
& $py ../../../evals/compare.py $exam/current $exam/proposed --prompts
Remove-Item Env:OPENAI_API_KEY   # when you're done
```

The report is `evals/out/prompts.md`. In it, the new prompt is called `proposed-` and a code made from its text, so
nobody takes it for a released version. Release it only when it wins clearly and no safety question got worse. Don't
change it to fix single exam questions: then the exam is no longer unseen.

### Release it as stock-v4

By hand, in one pull request. Both agents must have the same prompt:

| File | Change |
|---|---|
| `../CyVault.Api/Assistant/Prompts/stock/stock-v4.md` | New: the proposed prompt |
| `../CyVault.Api/Assistant/Prompts/stock/prompts.json` | A `stock-v4` entry with `stock-tools-v3`, and later the new `default` |
| `../CyVault.Api/Assistant/Prompts/stock/fingerprints.json` | Its fingerprint |
| `stock/agent/prompts/stock-v4.md` | New: the same text. `stock-v3.md` can go |
| `stock/agent/graph.py` | `PROMPT_VERSION = "stock-v4"` |
| `tests/` here, and `StockAgentTests.cs` | Where they name `stock-v3` or quote the current prompt |

After adding the `.md` and the entry, this sets the default and the fingerprint, from `azure-backend/tools/CyVault.PromptDrafter`:

```powershell
dotnet run -- promote --agent stock --version stock-v4
```

Run the C# evals with the new prompt too: it was only tried on the Python agent.

## Differences from the C# agents

The prompts are copies of the C# `stock-v3.md` and `accounts-v1.md`, and a test fails when they are no longer equal.

### Both agents

- **Wrong tool input is refused, not repaired.** The model gets `{ "error": "..." }`, so it can try again.
- Arguments that are valid JSON but not an object (such as `[1]`) fail the request with a 502. LangChain refuses
  them before our code sees them.
- When the model sends broken JSON for one of several calls, LangChain moves that call to the end of the round.
  Such a call never reaches the tools, so it isn't in the Python eval results; in the C# ones it is.
- The log says "an unknown tool" when the model makes up a tool name; C# logs the name.
- The model name is used as it is. The .NET app checks it against its `Assistant__Models` list; this one doesn't.
- A model that is busy or too slow is a 502 here; the .NET endpoint returns 503 or 504.

### Stock

The tools, their results and the allocation are the same; `tests/golden_csharp.json` has results made by the C#
code to compare with. What is different:

- For `count: 50`, C# quietly uses 25. Here the model gets
  `{ "error": "count: Input should be less than or equal to 25." }`. The same goes for values of the wrong type,
  which C# rounds or ignores, and for an amount written as `"2,000"`.
- The model is told each tool input's default, smallest and largest value as fields of the JSON schema.

### Accounts

`tests/golden_accounts_csharp.json` has results, and the search requests, made by the C# code to compare with. The
tools are told to the model in exactly the same words. What is different:

- **Extra arguments are refused.** C# ignores them. That includes the single `text` that older prompts sent.
- Lists with something else than texts in them, and `texts` that isn't a list, are refused. C# skips those values; for a
  `texts` that isn't a list it even returns every balance.
- The error texts for wrong dates, types and lists have other words.
- The day 9999-12-31 works as `to`; in C# it fails the question.
- An id that can't be a balance id (with a quote or a slash, or over 80 characters) is "not found" without a request.
  C# asks the table. Spaces around an id are removed.
- Sums are always exact. C# rounds after 28 or 29 digits.
- A missing balances table fails the question. C# says that the balances aren't found.
- The search also asks for each document's `oid`, checks it and drops it. C# relies on the filter.
- Without an embedding model or a search service the endpoint gives a 503. C# starts, and tells the model.
- The JSON for the model has letters like `é` and `'` as they are; C# writes `\u00E9` and `\u0027`.
