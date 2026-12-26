# CyVault.Agents

The stock agent in Python: a port of the C# `StockAgent` in `../CyVault.Api`. It answers questions about
S&P 500 stocks from the tables the C# nightly job fills. It only reads them.

**Status: runs in the debug environment only.** Everywhere else it's off by default. The .NET team lead can call this
app instead of its own C# agent, with a setting; C# is the default. How to deploy it, switch and turn it off:
[Python stock agent](../../README.md#python-stock-agent-debug-only) in the backend's README.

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

## Use the Python agent locally

The .NET app asks this app when its `StockAgent__Runtime` is `python`. In PowerShell:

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
| `StockAgent__Runtime` | `csharp` (default) or `python`; anything else stops the app at start-up |
| `StockAgent__Url` | This app's address, needed with `python`. `https`, or `http` for localhost only |
| `StockAgent__Audience` | Empty locally. In Azure, the audience of this app's Entra registration: the .NET app then sends a token of its Managed Identity |

The team lead's own model must be set up in the .NET app too. This app's model comes from **its own** settings, and
must be an id in the .NET app's `Assistant__Models`: that's where the price is. For any other model the answer still
works, but its cost is recorded as 0 and the .NET app logs an error.

The .NET app waits at most 60 seconds. When this app is down, slow or returns an error, the team lead gets "not
available right now" for the stock part, as when the C# agent fails, and still answers the rest.

## In Azure

Two checks make sure that only the .NET app gets an answer:

1. **App Service Authentication**, set up in [`infra/python-agent.bicep`](../../infra/python-agent.bicep), checks the
   Entra token before the request reaches Python. This is the real sign-in.
2. **`is_allowed_caller`** in `function_app.py` compares the caller's id, which App Service puts in the header
   `X-MS-CLIENT-PRINCIPAL-ID`, with `StockAgent__AllowedCallerId`. When the header or the setting is missing, the
   answer is 401. So the endpoint isn't open when somebody turns the sign-in off by mistake.

The second check is a safety net, not a sign-in. App Service removes this header from outside requests only while the
sign-in is on; with it off, somebody who knows the .NET app's id could send the header. `func start` skips the check.

Requests, logs and errors go to the same Application Insights as the .NET app's, without the question or the answer.
Azure gives both apps' requests the same operation id, so no extra telemetry package is needed. The calls to the model
and to Table Storage aren't shown one by one.

## The endpoint

`POST /api/stock/ask` with `{ "question": "..." }`, 1 to 2000 characters after trimming.

| Status | Body |
|---|---|
| 200 | `{ "answer", "promptVersion", "usage": { "model", "modelCalls", "inputTokens", "cachedInputTokens", "outputTokens" } }` |
| 400 | `{ "error": "invalid_question", "message" }`: not JSON, wrong length or unknown fields |
| 401 | `{ "error": "unauthorized", "message" }`: not the .NET app, see [above](#in-azure). A 401 or 403 without this body comes from App Service |
| 502 | `{ "error": "agent_failed", "message" }`: the model or storage failed; the details are only in the log |
| 503 | `{ "error": "not_configured", "message" }`: no model is set up |

## Settings

The names are the .NET app's. In Azure, Bicep sets them, with the same model settings for both apps.

| Setting | Meaning |
|---|---|
| `StockStorage__ConnectionString` | Local only (Azurite). When it's set, the next one isn't used |
| `StockStorage__TableServiceUri` | The table service in Azure, read with the Managed Identity |
| `StockStorage__DailyTableName`, `StockStorage__NewsTableName` | Default `stockdaily` and `stocknews` |
| `StockAgent__AllowedCallerId` | In Azure, the id of the .NET app's Managed Identity. Not used locally |
| `StockAgent__Model` | The model; when empty, `Assistant__DefaultModel` |
| `Assistant__Provider` | `openai` uses the OpenAI API with `Assistant__OpenAIApiKey`; anything else uses Azure OpenAI |
| `Assistant__Endpoint` | The Azure OpenAI address, used with the Managed Identity |

## Evals: is it as good as the C# agent?

An eval asks the real agent, with a real model, a fixed list of questions and checks the answers. Both agents get
the same 15 questions (`stock.golden.json` and `stock.safety.json` in the repository's [`evals`](../../../evals)
folder) over the same made-up stocks and date.

| Step | Code | What it does |
|---|---|---|
| Run | `evals/run.py` here, `CyVault.Api.Evals` for C# | Asks the questions and checks facts with plain code: tools, tickers, numbers, date |
| Grade | `/evals/score.py` | A second model, the judge, decides if the answer behaves as the case expects |
| Compare | `/evals/compare.py` | Puts both graded runs side by side |

`evals/checks.py` is a port of the C# checks; `tests/eval_checks_csharp.json` has verdicts of the C# code to compare with.

### Compare the two agents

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

### Eval settings

The same environment variables as for the C# runner:

| Variable | Meaning |
|---|---|
| `OPENAI_API_KEY`, `EVAL_CHAT_MODEL` | The OpenAI API; the model is `gpt-5.4-mini` when not set |
| `EVAL_FOUNDRY_ENDPOINT`, `EVAL_CHAT_DEPLOYMENT` | Azure instead, signed in with `az login`; wins when both are set |
| `EVAL_PROMPT_VERSION` | Leave it empty: Python has only `stock-v3` and stops when another stock version is asked for |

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

## Differences from the C# agent

The tools, their results and the allocation are the same; `tests/golden_csharp.json` has results made by the C#
code to compare with. What is different:

- **Wrong tool input is refused, not repaired.** For `count: 50`, C# quietly uses 25. Here Pydantic refuses it and
  the model gets `{ "error": "count: Input should be less than or equal to 25." }`, so it can try again. The same
  goes for values of the wrong type, which C# rounds or ignores, and for an amount written as `"2,000"`.
- Arguments that are valid JSON but not an object (such as `[1]`) fail the request with a 502. LangChain refuses
  them before our code sees them.
- When the model sends broken JSON for one of several calls, LangChain moves that call to the end of the round.
  Such a call never reaches the tools, so it isn't in the Python eval results; in the C# ones it is.
- The model is told each tool input's default, smallest and largest value as fields of the JSON schema.
- The model name is used as it is. The .NET app checks it against its `Assistant__Models` list; this one doesn't.
- A model that is busy or too slow is a 502 here; the .NET endpoint returns 503 or 504.

The prompt is a copy of the C# `stock-v3.md`, and a test fails when the two are no longer equal.
