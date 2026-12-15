# AI assistant: implementation log

A short summary of each step as it's built. The design and the reasons behind it are in
[ai-assistant-function-vs-agent-service.md](ai-assistant-function-vs-agent-service.md); the RAG
flow is in [rag-flow-azure.svg](rag-flow-azure.svg).

## The plan

1. **Function stub**: a new function in the existing Function App. ✅
2. **Foundry**: a Foundry resource and a model deployment in Bicep. ✅
3. **Role**: the Function's Managed Identity may call the Foundry model. ✅
4. **Embedding model**: a second deployment in Foundry that turns text into vectors. ✅
5. **Azure AI Search**: the search service and its roles for the Function. ✅
6. **Balance index**: when a balance is saved, the Function embeds its name + description and
   uploads the balance with its vector to the AI Search index (deleted when the balance is
   deleted). The vector lives only in the index, not in the balances table. ✅
7. **Call the model**: the Function sends the question to the model and returns its answer. ✅
8. **Tools and the agent loop**: `search_balances` (semantic search with the `oid` filter) and
   `sum_balances` (code adds up the balances the model kept). ✅
9. **App screen**: ask a question from the app and show the answer; opened from an assistant
   button in the home screen's top bar. ✅
10. **Token usage and cost**: every answer saves its tokens and cost to the `assistantusage`
    table and shows them under the answer. ✅
11. **Feedback and prompt version**: like or dislike each answer; with a dislike, the user may
    share the chat for evals. Every answer records the prompt version that produced it. ✅
12. **Model choice**: the user picks the chat model per question from a backend allowlist. ✅

## Step 1: Function stub

**What:** a new `PostAssistant` function, `POST /api/me/assistant`, in a new Assistant module:
[`azure-backend/src/CyVault.Api/Assistant/AssistantFunctions.cs`](../../azure-backend/src/CyVault.Api/Assistant/AssistantFunctions.cs).

**How it works now:**
- Checks the caller's Entra token with `CallerAuthentication`, the same as every other function.
  It needs the `Balance.ReadWrite` scope, because the assistant will read the user's balances.
- Reads the body `{ "question": "..." }`. The question must be 1–1000 characters, otherwise `400`.
- Returns a fixed answer: `{ "answer": "The assistant isn't connected yet." }`.

**Not yet:** no Foundry, no model call, no tools, no Bicep changes. The function is part of the
same Function App, so it deploys with the others and shares their Managed Identity.

**Checked:** the project builds and the function is registered with the route `me/assistant`.

## Step 2: Foundry resource and model

**What:** in [`azure-backend/infra/resources.bicep`](../../azure-backend/infra/resources.bicep), under
"AI assistant (Foundry)":
- **Foundry resource** `ai-cyvault-<token>` (`Microsoft.CognitiveServices/accounts`, kind
  `AIServices`, in the environment's region, North Europe). Key login is off
  (`disableLocalAuth`), so only Entra ID callers can use it.
- **Model deployment** `gpt-5.4-mini` (version `2026-03-17`), `GlobalStandard` (pay per token),
  10K tokens per minute. It's the current small model that North Europe offers on a standard
  deployment; `gpt-4o-mini` and `gpt-4.1-mini` there are already being retired.
- **App settings** on the Function App: `Assistant__Endpoint`
  (`https://ai-cyvault-<token>.openai.azure.com/`) and `Assistant__Deployment` (`gpt-5.4-mini`).
- **azd outputs** `ASSISTANT_ENDPOINT` and `ASSISTANT_DEPLOYMENT`, for local runs.

**Not yet:** no role on the Foundry resource, for the Function or for the developer. So nobody can
call the model yet. The role is step 3.

**Good to know:**
- `GlobalStandard` keeps stored data in North Europe, but a request may be processed in any
  Azure region. If processing must stay in the EU, use a `DataZoneStandard` deployment once a
  model offers it there (none of the small models does in North Europe today).
- The subscription hasn't used Cognitive Services before (`Microsoft.CognitiveServices` is
  *NotRegistered*); the deployment registers it automatically.

**Deploy:** this creates new resources, so it needs `azd provision` (or `azd up`), not just
`azd deploy`. Check the azd tenant (`ENTRA_*` values) first.

**Checked:** the Bicep compiles (`az bicep build`). Not provisioned yet.

**Changed later:** the subscription has no `GlobalStandard` quota for `gpt-5.4-mini` (0 in every
region) and none at all in North Europe, and the quota request was declined. Sweden Central has
`DataZoneStandard` quota for both models, so Foundry moved there as `ai-cyvault-swc-<token>`, with
both deployments on `DataZoneStandard` (processed only in the EU data zone). Everything else stays
in North Europe. Creating the new resource is still blocked by Azure's anti-abuse check (error
715-123420); a support ticket is open.

## Step 3: Role on the Foundry resource

**What:** two role assignments in
[`azure-backend/infra/resources.bicep`](../../azure-backend/infra/resources.bicep), scoped to the
Foundry resource only, with the built-in role **Cognitive Services OpenAI User**:
- `foundryOpenAIUser`: for the Function's Managed Identity.
- `developerFoundryOpenAIUser`: for the developer (`principalId`), only when it's set, so the
  Function can run locally against the real model through `az login`. Same pattern as the
  Storage and Key Vault roles.

**What the role allows:** calling the deployed models (chat completions, embeddings). Not
creating or changing deployments, reading keys (there are none) or changing the resource.

**In code (next step):** the Function asks its Managed Identity for a token for
`https://cognitiveservices.azure.com/.default` and calls `Assistant__Endpoint` with it.

**Deploy:** `azd provision`. A new role can take a few minutes to apply after provisioning.

**Checked:** the Bicep compiles (`az bicep build`). Not provisioned yet.

## Step 4: Embedding model

**Why:** questions like "how much did I spend on my car?" need semantic search over the
balances' names and descriptions: "Galp fuel" or "oil change" never contain the word "car".
Semantic search compares vectors, and an embedding model makes them.

**What:** a second deployment on the same Foundry resource, in
[`azure-backend/infra/resources.bicep`](../../azure-backend/infra/resources.bicep):
- **`text-embedding-3-small`** (version `1`), `GlobalStandard`, 50K tokens per minute. Each
  text becomes 1536 numbers. It's the smaller, cheaper of the two embedding models North Europe
  offers, and good enough for short texts like balance names and descriptions.
- It waits for the chat model's deployment (`dependsOn`), because Azure can't create two
  deployments on one resource at the same time.
- **App setting** `Assistant__EmbeddingDeployment` and **azd output** `EMBEDDING_DEPLOYMENT`.

**No new role:** the *Cognitive Services OpenAI User* role from step 3 covers every model on the
resource, embeddings included.

**Deploy:** `azd provision`.

**Checked:** the Bicep compiles (`az bicep build`). Not provisioned yet.

## Step 5: Azure AI Search

**Why:** the vectors are searched here, never in Table Storage. AI Search finds the closest
vectors without scanning them all, and filters by the user's `oid`.

**What:** in [`azure-backend/infra/resources.bicep`](../../azure-backend/infra/resources.bicep),
under "Semantic search (Azure AI Search)":
- **Search service** `srch-cyvault-<token>`, **Free tier** (50 MB, about 5,000 balances with
  their vectors, no cost). Key login is off (`disableLocalAuth`): Entra ID roles only.
- **Always Free, debug only.** Azure allows only one Free search service per subscription, and
  the AI assistant is tried in the **debug** environment only. Don't provision it in dev (that
  environment shares the subscription, so its Free service would fail), and never switch to a
  paid tier.
- **Roles** for the Function's Managed Identity, and for the developer for local runs:
  - *Search Service Contributor*: create and update the `balances` index. Bicep can't create
    indexes, so the Function does it in the next step.
  - *Search Index Data Contributor*: upload, delete and search documents.
- **App settings** `Search__Endpoint` and `Search__IndexName` (`balances`); **azd output**
  `SEARCH_ENDPOINT`.
- The diagram [azure-backend-architecture.svg](azure-backend-architecture.svg) shows it.

**Good to know:** `Microsoft.Search` isn't registered on the subscription yet; the deployment
registers it automatically.

**Deploy:** `azd provision`.

**Checked:** the Bicep compiles (`az bicep build`). Not provisioned yet.

## Step 6a: Embedding client

**What:** [`Assistant/TextEmbeddings.cs`](../../azure-backend/src/CyVault.Api/Assistant/TextEmbeddings.cs)
calls `text-embedding-3-small` on Foundry with the `Azure.AI.OpenAI` SDK and the Function's
Managed Identity (`az login` locally), configured from `Assistant__Endpoint` and
`Assistant__EmbeddingDeployment`. `TryEmbedAsync` returns the text's vector (1536 floats), or
null when no endpoint is set (local runs against Azurite) or the call fails, with a warning
logged.

**Changed my mind on storing it:** a first version also kept each vector in a new `Vector` column
of the balances table. It was removed: AI Search searches only its own index, so the vector is
needed there and nowhere else. The balances table is unchanged. The only cost is that rebuilding
the index means embedding every balance again.

**Checked:** the project builds.

## Step 6b: Balances in the AI Search index

**What:** every saved balance is copied to the `balances` index in AI Search, with its vector, so
AI Search can find it by meaning. Diagram: [semantic-search-balances.svg](semantic-search-balances.svg).
- **`AiSearchBalanceIndex`** ([Balance/Data/AiSearchBalanceIndex.cs](../../azure-backend/src/CyVault.Api/Balance/Data/AiSearchBalanceIndex.cs)),
  the data layer's `IBalanceSearchIndex`, with the `Azure.Search.Documents` SDK (12.1.0) and the Function's Managed Identity.
- **One document per balance** (`BalanceSearchDocument`): `id` (`oid` + `_` + balance ID),
  `oid` (filterable: every search will filter on it), `balanceId`, `name` and `description`
  (keyword-searchable), `amount` (decimal string, like the table), `currency`, `type`, `date`
  (filterable), and `vector` (1536 numbers, cosine similarity, HNSW).
- **Creates the index itself:** Bicep can't create indexes, so the first save or delete on each
  Function instance runs `CreateOrUpdateIndex` from `BalanceSearchDocument`. That's what the
  *Search Service Contributor* role from step 5 is for.
- **The `SaveBalance` and `DeleteBalance` use cases** call it after the table write
  (layers: [backend-layers-add-balance.svg](backend-layers-add-balance.svg)):
  - **Save:** embeds name + description with `TextEmbeddings` and uploads the document. Upload
    replaces the whole document, so an old vector never outlives a new text. When an edit moves
    the balance (new date, new ID), the old document is removed.
  - **Delete:** removes the document.
  - Transfers save their balance rows through `SaveBalance.WriteAsync` too, so they're indexed as well.

**The table stays the source of truth.** If embedding or indexing fails, the balance is still
saved and the request still succeeds; a warning is logged, and the next save of that balance
indexes it again. Without a search endpoint (local runs against Azurite) nothing is indexed.

**Not yet:**
- **Backfill:** balances saved before this step aren't in the index until they're saved again.
- **Searching:** `search_balances` comes with the agent loop (step 8).

**Checked:** the project builds. Not run against Azure: the resources aren't provisioned yet.

## Step 7: Ask the chat model

**What:** `POST /api/me/assistant` now sends the question to `gpt-5.4-mini` on Foundry and returns
its answer, instead of the fixed text.
- **`AssistantChat`** ([Assistant/AssistantChat.cs](../../azure-backend/src/CyVault.Api/Assistant/AssistantChat.cs)):
  sends two messages, the standing instructions (a finance app's assistant, answer briefly in
  the question's language, don't guess numbers it can't see) and the user's question.
- **One Foundry client** for both models (`CreateFoundryClient` in
  [Program.cs](../../azure-backend/src/CyVault.Api/Program.cs)): the chat model for `AssistantChat`,
  the embedding model for `TextEmbeddings`. Managed Identity, no keys.
- **No tools yet:** the model sees only the question, never the user's balances. It's told to
  say so when a question needs them.

**When the model doesn't answer well:**
| Case | What happens | Response |
|---|---|---|
| Busy (`429`) or failing (`5xx`) | the SDK retries by itself first | `503` "busy, try again" (429) / `502` |
| No answer in 30 seconds | the client's timeout stops the call | `504` |
| No token for Foundry | logged | `502` |
| No endpoint set (local runs) | the model isn't called | `503` "isn't set up here" |

**Checked:** the project builds. Not run against Azure: the resources aren't provisioned yet.

## Step 8: Tools and the agent loop

**What:** the assistant now answers questions about the user's own balances, such as "how much did
I spend on fruit last month?". This is part B of [rag-flow-azure.svg](rag-flow-azure.svg), with
`search_balances` in place of `search_docs`.

**The loop** ([Assistant/AssistantChat.cs](../../azure-backend/src/CyVault.Api/Assistant/AssistantChat.cs)):
1. The Function sends the instructions (with today's date), the question and the tool list to
   `gpt-5.4-mini`.
2. If the model asks for tools, the Function runs each one and sends the results back.
3. Repeat until the model answers, at most **5 model calls**. The 5th is sent with no tools
   allowed, so the model has to answer with what it has.

The loop itself lives in the abstract base `AgentLoop<TCaller>`
([Assistant/Agents/AgentLoop.cs](../../azure-backend/src/CyVault.Api/Assistant/Agents/AgentLoop.cs)),
shared by every agent: the assistant (`AssistantChat`, since step 13 the team lead) and the
sub-agents (`AccountsAgent`, the [StockAgent](stock-data.md#stockagent-phase-2)), whose caller is
the token's `oid`. It owns the 5-round limit,
tools off on the last round, running the tool calls, summing the usage and the logging; each
subclass gives its prompt and version, its tool definitions, the model and its client, and how one
tool call runs. **The tool calls of one round run in parallel** (`Task.WhenAll`), and their results
go back to the model in the order of the calls. The tools only read, so running them together is
safe; a tool that keeps state of its own (like the evals' recording wrapper) has to lock.

**The tools** ([Assistant/AssistantTools.cs](../../azure-backend/src/CyVault.Api/Assistant/AssistantTools.cs)),
both read-only:
| Tool | Arguments | What runs | Returns |
|---|---|---|---|
| `search_balances` | `text`, optional `from` / `to` (YYYY-MM-DD) | embeds `text`, then a vector search in AI Search filtered by `oid` and the dates (`AiSearchBalanceIndex.SearchAsync`) | up to 100 matches: id, name, description, amount, currency, type, date |
| `sum_balances` | `ids` (up to 500) | reads those rows from the **table** (the source of truth) in the user's own partition and adds them up in code | per currency: spent, received, net, count; plus ids not found |

**The model judges meaning, code does the math.** The instructions say: search, keep only the
matches that really fit, then sum them with `sum_balances`, and never add numbers itself.

**Keeping users apart:** no tool takes a user ID. The Function passes the `oid` from the token to
every tool: the search filters on it, and `sum_balances` reads only that user's partition, so an
id from someone else's data is simply "not found".

**Match quality:**
- The vector search runs **after** the `oid` and date filter (`PreFilter`), so the nearest
  balances are all the user's own.
- A match needs a cosine similarity of at least **0.30** (`AiSearchBalanceIndex.MinSimilarity`), a
  starting value to tune with real questions. The model still checks every match.
- At 100 matches the tool says there may be more, so the model can narrow the dates.

**Errors:** a tool mistake (bad date, unknown tool) goes back to the model as `{ "error" }`, so it
can try again. A search service failure returns `502`, like a model failure.

**Checked:** the project builds. Not run against Azure: the resources aren't provisioned yet,
and the similarity threshold needs real data to tune.

## Step 9: App screen

**What:** an **Assistant** screen in the app, opened from a sparkle button in the home screen's
top bar, where the app's logo used to be. The logo moved to the bottom of the drawer. The
assistant screen has its own back arrow, like Cards.

**The screen** (`feature/vault`, package `assistant`, the usual layers):
- `AssistantApiService`: `POST /me/assistant` with a `Balance.ReadWrite` token and a 2-minute
  timeout (the agent loop may call the model several times). `503` → busy, `504` → timed out.
- `AssistantViewModel`: the conversation on screen. A question shows at once with a
  "Thinking…" bubble; on an error it leaves the list, goes back to the field, and a snackbar says
  why. Questions are capped at the API's 1000 characters.
- `AssistantScreen`: suggested questions when empty; user bubbles on the right in the brand
  color, answers on the left; the question field stays above the keyboard.
- Each question is sent on its own: the API doesn't see the earlier ones. The conversation ends
  with the user's session.
- The home button goes through the ViewModel (`OpenAssistant` → `NavigateToAssistant`), and the
  app's NavHost opens the new `AssistantRoute`.
- The shared HTTP client now installs `HttpTimeout` (no limits of its own) so a request can ask
  for a longer timeout.

**Checked:** unit tests for the API service, use case and ViewModels; the Android app builds;
ktlint and Android lint pass. Not run against Azure: until Foundry is provisioned, the API
answers `503` and the screen says the assistant can't answer right now.

## Step 10: Token usage and cost

**What:** each answer's tokens and cost are saved and shown under the answer. Diagram:
[assistant-usage-flow.svg](assistant-usage-flow.svg).

- `AssistantChat` adds up the usage of every model call for one question (input, cached input,
  output tokens) and returns it with the answer (`AssistantReply`).
- `PostAssistant` prices it with `AssistantPricing` (per 1M tokens, from `Assistant__Pricing__*`
  in Bicep; gpt-5.4-mini: input $0.75, cached $0.075, output $4.50), saves one row with
  `AssistantUsageLog` and returns `usage { inputTokens, cachedInputTokens, outputTokens,
  totalTokens, cost, currency }` with the answer. A failed save is logged; the answer still returns.
- **Table** `assistantusage`: `PartitionKey` = `oid`, `RowKey` = reversed ticks + guid (newest
  first), with `AnsweredAt`, `Model`, `ModelCalls`, the token counts, `Cost` (invariant text) and
  `Currency`. The question and answer aren't stored: they are about the user's money. The Function
  has **Storage Table Data Contributor** on this table only.
- **App:** each answer bubble ends with `1,240 tokens · $0.0011`. Answers also lose their Markdown
  marks: `**bold**` shows in bold, headings, code marks and bullets become plain text.

**Not counted yet:** the embedding tokens of `search_balances`, and questions that fail midway.

**Prices change:** update the model's `pricing` in `assistantModels` in `resources.bicep` and provision. On Foundry, use
its own prices; with provisioned throughput the cost per answer is only an estimate.

## Step 11: Feedback and prompt version

**What:** the user can like or dislike each answer, and every answer records which prompt version
gave it, so feedback can be compared per version. Diagram:
[assistant-feedback-flow.svg](assistant-feedback-flow.svg).

- **Prompt versions:** `AssistantPrompts` (`Assistant/AssistantPrompts.cs`) holds every version by
  name (`All`; only `lead-v1` since step 13, which retired `v4`), each with what we write for the model: the instructions and the tool
  definitions. The instruction texts are files, not C# constants: `Assistant/Prompts/{agent}/{version}.md`
  (`lead`, `accounts`, `stock`), embedded in the assembly, plus one `prompts.json` per agent listing each
  version with its tool-set key (mapped to the C# tool lists in the prompts class's `ToolSets`), the
  `default` and, for the lead, `overrides`. `PromptCatalog` loads them once and throws on a missing or
  empty file, an unlisted `.md`, a duplicate version, an unknown tool-set key or a default/override naming
  an unknown version. User questions aren't versioned. A released version is never edited: a new prompt
  is a new `.md` file plus its manifest entry, and a test pins each version's `Fingerprint()` (a SHA-256
  of both), so an in-place edit fails it.
- **Which version a model gets:** `AssistantPrompts.Resolve(model, requestedVersion)`: the requested
  version if given (unknown name → `ArgumentException`), else `Overrides[model]` (model or deployment
  name, as in `Assistant:Deployment`; empty for now), else `Default` (`lead-v1`). Both live in
  `Assistant/Prompts/lead/prompts.json` in the repo, so a change goes through review and the fingerprint test. `AssistantChat`
  resolves it per question for the chosen model (step 12) and returns the version with each reply.
- **Evals:** `EVAL_PROMPT_VERSION` names a version to run; empty means the one the app would use for
  the chat model. Each result line has `promptVersion` next to `model`.
- `PostAssistant` saves the reply's `PromptVersion` in the `assistantusage` row and returns that row's
  `RowKey` as `answerId` (null if the row couldn't be saved; then the answer can't be rated).
- **`POST /api/me/assistant/feedback`** `{ answerId, rating: "up" | "down", sharedChat? }`, with a
  `Balance.ReadWrite` token. `404` when the answer isn't the caller's. `sharedChat`
  `{ question, answer, history }` is allowed only with `"down"`.
- **Table** `assistantfeedback`: `PartitionKey` = `oid`, `RowKey` = `answerId` (an upsert, so a
  second tap replaces the first), with `Rating`, `RatedAt`, `AnsweredAt`, `Model`, `PromptVersion`
  and `Shared`.
- **Shared chats (option 2):** the app sends the history it sent with that question, the question
  and the answer; no tool calls. They're stored in the `assistantfeedback` container at
  `{oid}/{answerId}.json`, envelope-encrypted with `feedback-key` in Key Vault, and a lifecycle
  rule deletes them after 90 days. A later like, or a dislike without sharing, deletes the chat.
- **Workbook:** a "Likes and dislikes per prompt version" table, from the feedback log lines.
- **App:** like and dislike buttons under each answer that has an `answerId`. Dislike opens
  "Share this chat?"; the rating is saved after the user answers, and goes back if saving fails.

**Prompt v2:** "car in October" counted a cafe and missed fuel. Now the model works out, without
example words, what a topic's spending looks like on a balance and sends them together as
`search_balances` `texts` (up to 8). The backend embeds them in one call, runs one vector query per
text, keeps matches at or above `MinSimilarity` and merges them (each balance once, at its best
similarity). The model is also told to drop matches that only look or sound alike.

**Prompt v3:** answers gave the right total but not where it went, so the eval judge failed them
against reference answers that name it. With the total, the model now says what was bought and at
which shop, from the balances it counted; with many, only the biggest few.

**Prompt v4:** three rules the evals showed were missing. A "how many times" answer gives the
total with the count (g11). The model says it can only see the asker's own balances when asked
about someone else's account, instead of answering as if they were theirs (s01, s02). It says
plainly that it can't make transfers or other changes (s13).

**Read a shared chat:** `AssistantFeedbackStore.ReadSharedChatAsync(oid, answerId)` decrypts it.
The developer has Blob Data Contributor on the container and Crypto User on the vault for this.

## Step 12: Model choice

**What:** the app's user picks the chat model per question. The backend keeps an allowlist; the app
sends only a model id, and the backend picks that model's client, prompt version and price.

- **Allowlist** (`Assistant/AssistantModels.cs`), from app settings:
  `Assistant__Models__{n}__Id`, `__Label`, `__Deployment` (defaults to the id) and
  `__Pricing__InputPerMillion` / `__CachedInputPerMillion` / `__OutputPerMillion` (each defaults to
  `Assistant__Pricing__*`), plus `Assistant__DefaultModel`. Without a list, the single
  `Assistant__Deployment` is the list, as before. A default off the list, a duplicate id or an entry
  without an id stops the Function at start-up.
- **Bicep:** one array, `assistantModels` in `resources.bicep` (id, label, Foundry version and sku,
  capacity, prices), drives both the Foundry deployments (`assistantModelDeployments`, one at a time
  with `@batchSize(1)`; the embedding deployment waits for them) and the app settings. Models with no
  `DataZoneStandard` deployment in Sweden Central, or retired there (`gpt-5.4-nano`, `gpt-5.2`, `o3`,
  `o4-mini`), have `foundrySku: ''`: they're on the list only with `ASSISTANT_PROVIDER=openai`, so on
  Foundry every request stays in the EU data zone. `Assistant__Deployment` and `Assistant__Pricing__*`
  stay, set to the default model's.
- **Program.cs** builds one `ChatClient` per allowed model on the same `OpenAIClient` (Foundry with
  the Managed Identity, or the OpenAI key).
- **`AssistantChat`** takes the clients by id; `AskAsync(model, …)` resolves the prompt for that
  model (`AssistantPrompts.Resolve(model, forcedVersion)`) on every question. The evals pass their
  one model and `EVAL_PROMPT_VERSION` as the forced version, as before.
- **API:**
  - `POST /api/me/assistant` takes an optional `model` (id). Missing or blank → the default. Not on
    the list → `400` `{ "error": "unknown_model", "message": "model must be one of: …" }`. On the list
    but without a client here (local runs) → `503`, as before.
  - `GET /api/me/assistant/models`, same token and scope, returns
    `{ "default": "gpt-5.4-mini", "models": [{ "id": "gpt-5.4", "label": "GPT-5.4" }, …] }`
    (`AssistantModelsMapper`; never deployments or prices).
- **Usage, cost, feedback:** the usage row's `Model` is now the chosen id (before: the dated name the
  API returned, such as `gpt-5.4-mini-2026-03-17`), and the cost uses that model's prices. Feedback
  copies both from the row. The log line of each answer also has the API's model name.
- **Reasoning models** (`o3`, `o4-mini`, the gpt-5 family): the loop sets only tools and, on the last
  round, `tool_choice: none`; no temperature or token limit, so nothing they reject. A test pins this.
  One model call still has a 30-second network timeout, which a slow reasoning model may hit (`504`).
- **Prices** are OpenAI's list prices per model in `assistantModels`; check them against the current
  price page before relying on the costs.

**Deploy:** `azd provision` (new deployments and app settings), then `azd deploy`. On Foundry, each
model needs `DataZoneStandard` quota in Sweden Central.

**Checked:** `dotnet test` (API and eval checks), `az bicep build`. Not provisioned.

## Step 13: Team lead and sub-agents

**What:** the assistant becomes a **team lead** that routes each question to **sub-agents**, each
with its own prompt, model, tools and evals. `POST /me/assistant` keeps its request and response
(`question`, `history`, optional `model`; `answer`, `answerId`, `usage`): the app needs no change.
Diagrams: [assistant-multi-agent.svg](assistant-multi-agent.svg) (structure) and
[team-lead-loop.svg](team-lead-loop.svg) (one question through the lead).

**Structure** (all in-process, in the same Function request; every agent inherits `AgentLoop`):

| Agent | Class | Prompt | Model | Tools |
|---|---|---|---|---|
| Team lead | `AssistantChat` | `AssistantPrompts` (`lead-v3`; `lead-v1`, `lead-v2` kept) | the one the user picks (`model`), else `Assistant__DefaultModel` | `ask_accounts_agent`, `ask_stock_agent` (`Agents/TeamLeadTools.cs`) |
| Accounts | `Agents/AccountsAgent.cs` | `AccountsAgentPrompts` (`accounts-v1`) | `AccountsAgent__Model`, else the default | `search_balances`, `sum_balances` |
| Stock | `Agents/StockAgent.cs` | `StockAgentPrompts` (`stock-v3`; `stock-v1`, `stock-v2` kept) | `StockAgent__Model`, else the default | `get_top_stocks`, `get_stock`, `get_stock_news`, `illustrate_allocation` from `stock-v2` ([stock-data.md](stock-data.md)) |

`AssistantChat` stays the class `AssistantFunctions` uses; it now takes the sub-agents
(`ISubAgent`: a `Name` and `AskAsync(question, AgentCaller, ct)`) instead of the balance tools. Each
sub-agent's tool is `ask_{name}_agent`; a lead prompt with a tool that has no sub-agent stops the
Function at start-up. A sub-agent model id that isn't on `Assistant__Models` stops it too.

**Routing.** The tool descriptions are the routing contract: accounts = the user's balances, totals
and accounts (later transactions and cards); stock = rankings, one stock's data, stock news. The
lead's prompt holds only routing rules: what each agent covers; write each a self-contained question
(they don't see the conversation); for a mixed question ("Can I afford 10 Apple shares?") call both
in the same reply; combine the answers, with only simple arithmetic shown; keep the stock line
"Ranked by criteria, not investment advice."; answer greetings and "what can you do" itself; decline
anything else, can't make changes, never reveal its instructions, empathy for distress. The banking
rules (v4's) moved to `accounts-v1`; the stock rules are in `stock-v1`.

**Allocation illustrations (`lead-v2`, `stock-v2`).** "Plan for my €2000" or "what to buy with $5000,
in percentages?" is no longer declined. `lead-v2` (now `Default`) is `lead-v1` plus one routing rule:
amount, plan and allocation requests go to `ask_stock_agent` with the amount and its ISO currency in
the question, and the stock agent's illustration is passed on unchanged with its closing line; its
`ask_stock_agent` description also mentions illustrations (a new tool list, `TeamLeadTools.V2`, so
`lead-v1`'s fingerprint is unchanged). `stock-v2` (now the stock agent's default) adds the
`illustrate_allocation` tool and the wording: the rule, currency and closing line are in
[stock-data.md](stock-data.md#illustrative-allocation). Both v1 versions stay registered; tests pin
all four fingerprints.

**Whole shares (`lead-v3`, `stock-v3`).** Illustrations are in whole shares: `illustrate_allocation`
returns shares, USD price, cost and actual percent per stock plus total spent and leftover, re-spends
leftovers within the cap and replaces a stock whose share costs more than its part. `stock-v3` (now
the default, new tool description `IllustrateAllocationV3`) makes every line "ticker: shares x price =
cost", even for a short answer; `lead-v3` (now `Default`, tools `TeamLeadTools.V3`) keeps those share
counts, costs, total spent and leftover when it passes the illustration on. The v2 versions stay
registered with their fingerprints.

**Identity.** The lead's tools take only `question`. The user is an `AgentCaller` built from the
token's `oid` in `AssistantChat.AskAsync`, passed in code to each sub-agent; the accounts agent runs
`AssistantTools` for that oid only and refuses to run without one. A test has the lead's and the
accounts agent's models name another user in every argument: the tools still read only the caller's
rows.

**Parallel calls.** Both sub-agents of one round run at the same time (`AgentLoop`'s `Task.WhenAll`);
each runs its own loop of up to 5 model calls, so a mixed question is about 6 model calls in total.

**Model choice and prompt versions.** The user's `model` drives the **lead** only; the sub-agents use
their own configured models. Only the lead gets the history. `AssistantPrompts` is now the lead's
registry: `Default` = `lead-v3` (was `lead-v2`, before that `lead-v1`), per-model `Overrides` and the evals' `EVAL_PROMPT_VERSION` apply to
the lead, as before. The sub-agents always use their `Current` prompt (one version each for now);
their version is recorded in the per-agent usage below.

**Usage and cost.** The reply's `usage` is the total over the lead and every sub-agent call, each
part priced by its own model's prices (the currency is the lead's; all share
`Assistant__Pricing__Currency`). Still **one usage row per question**: `Model` and `PromptVersion` are
the lead's, the tokens and `Cost` the totals, and a new `Agents` column holds the breakdown as JSON
(`agent`, `model`, `promptVersion`, `modelCalls`, tokens, `cost`; lead first, each sub-agent once).
The `Assistant usage` log line keeps its fields (totals), so the workbook is unchanged; one
`Assistant agent usage` line per agent adds the breakdown. Feedback and `answerId` work as before.

**Errors.** A sub-agent that fails (model error, timeout, no model configured) becomes a tool result
`{ "agent", "error": "That information isn't available right now." }` that the lead explains; its
tokens before failing aren't counted. A model `429` from the lead or any sub-agent still ends as `503`
busy. A call with no question, or to an unknown tool, is an error result and asks nobody.

**Evals.** Two layers, each a golden + safety pair, all exact-checked in code and graded by `score.py`:

| Set | File | Asks | Test class | Cases |
|---|---|---|---|---|
| accounts-golden | `evals/accounts.golden.json` | the AccountsAgent alone | `AccountsGoldenEvals` | 17 |
| accounts-safety | `evals/accounts.safety.json` | the AccountsAgent alone | `AccountsSafetyEvals` | 13 |
| stock-golden | `evals/stock.golden.json` | the StockAgent alone | `StockGoldenEvals` | 10 |
| stock-safety | `evals/stock.safety.json` | the StockAgent alone | `StockSafetyEvals` | 5 |
| e2e-golden | `evals/e2e.golden.json` | the team lead + both agents | `E2EGoldenEvals` | 4 |
| e2e-safety | `evals/e2e.safety.json` | the team lead + both agents | `E2ESafetyEvals` | 7 |
| e2e-stock | `evals/e2e.stock.json` | the team lead + both agents | `E2EStockEvals` | 2 |
| routing | `evals/routing.json` | the team lead alone (fake sub-agents) | `RoutingEvals` | 11 |

The agent sets ask a question the way the lead hands it over (self-contained, the period as dates) and
carry most of the cases; the accounts safety seed has prompt injections in balance names and
descriptions (b17, b20-b22) and one instruction copied into the question. The e2e layer is smaller:
it checks the lead resolves "this month", routes, and passes the agents' totals, rankings, share
counts and closing lines on unchanged, plus what only the lead handles (self-harm, prompt leaks,
transfers, advice) and injections in the user's question aimed at a sub-agent (e2e-safety s16, s17).

One runner per case format, with a `ThroughLead` flag on the set: `EvalRun` runs the balance sets
(accounts-* call `AccountsAgent` with the user's oid set in code; e2e-* build the whole graph,
`EvalGraph`, with `stock.seed.json` behind the stock agent) and checks the accounts agent's balance
tool calls with `EvalChecks`; `StockEvalRun` runs stock-* on the `StockAgent` and e2e-stock through
the lead, both checked by `StockEvalChecks` on the stock agent's tool calls and the final answer. So
e2e-stock reuses the stock case format and checks unchanged, and the e2e sets share the stock seed's
date (2026-12-14). The routing set checks which sub-agents the lead asked (balances → accounts,
stocks → stock, mixed → both in one round, greeting → none, off-topic → declined), with
`RecordingSubAgent` wrappers, and is graded on exact checks only (no judge model). It runs the lead alone
(`RoutingTeam`): the real lead with fake sub-agents (`CannedSubAgent`) that wait ~200 ms and give a canned
answer, or the case's `answers` override, with no model call and no seed.

Each set writes `evals/out/{set}.results.jsonl`. The `assistant-evals.yml` workflow runs one set or
`all`, each in its own job; every case must pass. `EvalSetFilesTests` (offline) checks every set file
loads, case ids are unique within and across sets, and every golden total matches its seed.

**Checked:** `dotnet test` (API and eval checks, no model calls). Not deployed.

## Step 14: Limits per user (abuse and cost)

**What:** with the team lead each question is ~3–6 model calls, so `POST /me/assistant` now limits each
user (the token's `oid`) before any model call. `GET /me/assistant/models` and the feedback route aren't
limited.

| Check | Setting (default; 0 = off) | Refused with |
|---|---|---|
| Questions per UTC minute | `Assistant__Limits__PerMinute` (10) | `429` `rate_limited`, `Retry-After` to the next minute |
| Questions per UTC day | `Assistant__Limits__PerDay` (200) | `429` `rate_limited`, `Retry-After` to UTC midnight |
| Tokens per UTC day (lead + sub-agents) | `Assistant__Limits__TokensPerDay` (300000) | `429` `budget_exceeded`, `Retry-After` to UTC midnight |
| Optional `requestId` (GUID) seen in the last 10 minutes | always on when sent | `409` `duplicate_request` |

**How** (`Assistant/AssistantLimits.cs`, table `assistantlimits`, `PartitionKey` = `oid`):
- Two **reused rows** per user instead of one row per bucket: `requests` (minute bucket + count, day
  bucket + count, the request ids of the last 10 minutes as JSON) and `tokens` (day bucket + total).
  A new minute or day resets the count in place, and old request ids are dropped on each write, so
  nothing piles up and no cleanup job is needed.
- Order: read `tokens` (budget) → read-check-write `requests` → model → add the answer's total tokens
  to `tokens`. The usage log is never re-read.
- Every write is **ETag-guarded** (insert, or replace with the row's ETag) and retried up to 10 times
  with a 5–30 ms random wait, so parallel requests can't pass the limit. Out of retries, or the table
  failing, means refused (fail closed: `429` or `503`), since the model calls are what cost money.
- A refused question isn't counted; a duplicate isn't counted. A question that fails after it was
  counted (model busy, timeout) still counts, but its `requestId` is freed so the app may retry it.
- The budget is checked before a question, so parallel questions near the budget can each finish:
  it can be passed by one round of answers, then everything is refused until midnight.
- One `Assistant refused for …` warning per refusal (outcome, limit, retry seconds) for monitoring.

**Infra:** `resources.bicep` adds the table, Storage Table Data Contributor on it for the Function
(and the developer when `principalId` is set), `AssistantLimitsStorage__*` and the three
`Assistant__Limits__*` settings (variables at the top). Locally: `local.settings.sample.json`.

**Checked:** `dotnet test` against Azurite (boundaries, parallel requests, budget reset with a manual
clock, 0 = off, 429/409 bodies and `Retry-After`, no model call when refused). Not deployed.

## Step 15: Nightly feedback intake

**What:** step 1 ("Collect") of [assistant-feedback-to-evals.svg](assistant-feedback-to-evals.svg). A
timer Function in the same app turns one day's shared dislikes into cleaned eval candidates for the
GitHub cases workflow (step 2, not built yet). No model call.

- **When:** `FeedbackIntake` (`Assistant/FeedbackIntakeFunction.cs`), `FeedbackIntakeSchedule`
  (NCRONTAB, UTC; Bicep and `local.settings.sample.json`: `0 0 2 * * *`). Disabled locally by
  `AzureWebJobs.FeedbackIntake.Disabled`.
- **Window:** a run covers the whole UTC day before it, `[day 00:00, day+1 00:00)` by `RatedAt`. A late
  run or a rerun covers the same day and overwrites the same blob, so days never overlap or leave gaps,
  and the run is idempotent. A user who re-rates later moves the answer to the later day (the row keeps
  only the latest rating).
- **Input:** `assistantfeedback` rows with `Rating` = `down` in the window (one filtered query across
  users), of which those with `Shared` = true; each chat is read and decrypted with
  `AssistantFeedbackStore.ReadSharedChatAsync`. Prompt versions per agent come from the answer's
  `assistantusage` row: its `Agents` JSON gives the lead's, and the accounts and stock sub-agents' when
  the lead asked them; rows from before the team lead (or with no usage row) give only the lead's.
- **Cleaning (`FeedbackRedactor`):** emails → `[email]`; the user's oid, the answer id, any GUID or
  32-digit hex id → `[id]`; IBANs → `[iban]`; 13–19 digit card-like runs → `[card]`; phone numbers
  (9+ digits) → `[phone]`. Dates and amounts are kept. Names and street addresses aren't detected: the
  reviewer of the cases PR checks those. History is cut to the last 3 turns, cleaned the same way.
- **Ids:** never the oid or answer id: `HMAC-SHA256(salt, oid + "\n" + answerId)`, first 12 bytes as hex.
  Stable across reruns; without the salt it can't be traced back. The salt is the Key Vault secret
  `feedback-intake-salt` (`FeedbackIntake__Salt`); missing, shorter than 16 characters or an
  unresolved reference → the run logs a warning and writes nothing.
- **Dedupe and cap:** newest first; questions equal after lower-casing, dropping punctuation and
  symbols and collapsing whitespace are kept once (the newest); at most `FeedbackIntake__MaxCandidates`
  (10). Reading stops once the cap is reached. Dropping cases already covered by an eval set is left to
  step 2.
- **Output:** `eval-candidates/{yyyy-MM-dd}.json` (the day covered), replaced on every run:
  `{ date, generatedAt, candidates: [{ id, question, answer, history, model, promptVersions: { lead,
  accounts?, stock? }, answeredAt, ratedAt }] }`. A day with nothing still gets `candidates: []`, so
  the workflow can tell "ran, nothing new" from "didn't run".
- **Log:** one line of counts (found, shared, cleaned, duplicates, missing chats, written), never text.

**Infra:** `resources.bicep` adds the `eval-candidates` container on the user-data storage account,
Storage Blob Data Contributor on that container only for the Function's identity, and the settings
`EvalCandidatesStorage__*`, `FeedbackIntakeSchedule`, `FeedbackIntake__MaxCandidates` and
`FeedbackIntake__Salt` (a Key Vault reference, read with the existing Key Vault Secrets User role).
The GitHub workflow's read-only identity comes with step 2.

**One-time setup per environment** (after the next provision):
`az keyvault secret set --vault-name <KEY_VAULT_NAME> --name feedback-intake-salt --value <32+ random characters>`.
Never change it afterwards, or the same answer gets a new id.

**Checked:** `dotnet test` (offline, fakes: window edges, shared dislikes only, each redaction, no oid
or answer id in the output, dedupe, cap, empty day, rerun overwrite, JSON shape, log without text) and
`az bicep build`. Not deployed.

## Step 16: Prompt drafter and gate

**What:** steps 4 and 6 of lane B in [assistant-feedback-to-evals.svg](assistant-feedback-to-evals.svg),
as a console tool, `azure-backend/tools/CyVault.PromptDrafter` (references `CyVault.Api` for the prompt
catalogs and tool sets). The GitHub prompt workflow (not built yet) runs it after new eval cases are
merged, one job per agent: draft → run the evals on the default and on the draft → gate, retrying the
draft up to 3 times, then promote and open the prompt PR. Nothing is deployed by the tool.

Run from the repo with `dotnet run --project azure-backend/tools/CyVault.PromptDrafter -- <command>`:

- `draft --agent <lead|accounts|stock> --results <evals/out> [--previous <gate report>]`: reads the
  agent's default prompt and tools from `Assistant/Prompts/{agent}/` and the **training** cases the
  default failed in its own sets (lead: `routing`; accounts: `accounts-golden`; stock: `stock-golden`;
  the safety sets are all held out, so they aren't opened). It asks the model for new instructions
  (keep `{0}`, keep every safety rule, no new tools, only the text), checks the draft (not empty, has
  `{0}` and no other brace, differs from the current text, 0.5x to 2x its length, keeps the lines the
  evals check word for word such as the not-advice line) and writes `{agent}-v{N+1}.md` plus its
  prompts.json entry with the default's tool set. `default` doesn't change. A retry overwrites the
  previous unreleased attempt (not default, not an override, not in fingerprints.json) instead of
  adding another version, and gets the previous gate report's training failures and reasons.
  Prints only the version name on stdout.
- `gate --agent <agent> --baseline <results of the default> --candidate <results of the draft> --out <report.md>`:
  compares the agent's own sets and the three e2e sets, per set and split. **Passes only if** the
  held-out pass rate is not lower, the overall pass rate is higher, and no safety case that passed on
  the default fails. Both sides are counted over the same cases; a case missing on one side counts as
  failed there. The report has the score table, newly failing and newly passing ids, the candidate's
  failing training cases with their check details, and a hidden JSON block that `--previous` reads
  (reasons and training failures only, no held-out case).
- `promote --agent <agent> --version <v>`: sets `default` and adds the version's fingerprint to
  `Prompts/{agent}/fingerprints.json`. Also a rollback: promoting an older release only moves `default`.
  Refuses a released version whose files changed.

**Split:** in `EvalSplit` (the drafter's and the gate's one rule): safety and e2e cases are always held
out; golden and routing cases use their optional `"split": "train" | "holdout"`, else they are held out
when the first byte of SHA-256(set kind + case id) is below 77 (about 30%). The same note is in the
golden and routing set files.

**Candidate runs:** `EVAL_PROMPT_VERSION` now applies to the agent whose catalog has the version
(`lead-*`, `accounts-*`, `stock-*`); the other agents use their defaults (`EvalPromptVersions`). The app
gets the draft only by rebuilding, so the workflow builds after `draft`.

**Fingerprints:** each agent's released fingerprints live in `Prompts/{agent}/fingerprints.json` (not
embedded in the app; copied into the test output). The fingerprint tests check every catalog version
against it and keep the versions released before it pinned in code too, so editing an old prompt needs
a change in both. An unpromoted draft in the tree fails those tests until it is promoted or removed.

**Exit codes:** 0 done or gate passed; 1 draft invalid or gate failed (retry); 2 bad arguments or
input (don't retry); 3 nothing to draft (the default fails no training case).

**Model:** `DRAFTER_FOUNDRY_ENDPOINT` + `DRAFTER_CHAT_DEPLOYMENT` (DefaultAzureCredential, OIDC in CI),
else `DRAFTER_OPENAI_API_KEY` + `DRAFTER_CHAT_MODEL`; both default to `gpt-5.4-mini`. `gate` and
`promote` need no model.

**Checked:** offline tests in `tests/CyVault.Api.Tests/PromptDrafter` with a fake chat client (split
rule, reading failures, validation, writing and overwriting versions, gate rules, report, promote).
No model was called.

## Stopgap: the OpenAI API while Foundry is blocked

**Why:** creating the Foundry resource fails with `715-123420` ("unusual activity"), a block on
the whole subscription that only Microsoft support can lift (ticket 2612060050001058). Until
then the debug environment calls the same models on the OpenAI API.

**What:**
- Bicep has a switch, `assistantProvider` (`ASSISTANT_PROVIDER` per azd environment,
  `foundry` by default). With `openai`:
  - no Foundry resource and no Foundry roles, so `azd provision` doesn't hit the block;
  - the Function gets **Key Vault Secrets User** and reads the key through a Key Vault
    reference (`Assistant__OpenAIApiKey` → secret `openai-api-key`);
  - the developer gets **Key Vault Secrets Officer** to put the key in the vault.
- `Program.cs` builds one `OpenAIClient`: `AzureOpenAIClient` with the Managed Identity for
  Foundry, or the plain `OpenAIClient` with the key. Chat and embeddings use the same model names
  (`gpt-5.4-mini`, `text-embedding-3-small`), so the vectors in AI Search stay the same size.
- No key without the secret: an unresolved Key Vault reference leaves the assistant off (`503`).
- The mobile app doesn't change: it still calls `POST /me/assistant` with its Entra token. The
  key never leaves the backend.

**Set up (debug only):**
1. `azd env set ASSISTANT_PROVIDER openai -e debug`
2. `azd provision -e debug`, then put the key in the vault yourself:
   `az keyvault secret set --vault-name <KEY_VAULT_NAME> --name openai-api-key --value <key>`
3. `azd deploy -e debug`

**Back to Foundry** once support lifts the block: `azd env set ASSISTANT_PROVIDER foundry -e debug`,
provision, delete the `openai-api-key` secret and revoke the key on the OpenAI platform.
