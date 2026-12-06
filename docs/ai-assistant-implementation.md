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
6. **Balance vectors and index**: when a balance is saved, the Function embeds its name +
   description, stores the vector in a new column of the balances table, and uploads the balance
   with its vector to the AI Search index (deleted when the balance is deleted).
7. **Call the model**: the Function sends the question to the model and returns its answer.
8. **Tools and the agent loop**: read-only tools over the user's own data, including
   `search_balances` (semantic search with the `oid` filter; code sums the matches).
9. **App screen**: ask a question from the app and show the answer.

## Step 1: Function stub

**What:** a new `PostAssistant` function, `POST /api/me/assistant`, in a new Assistant module:
[`azure-backend/src/CyVault.Api/Assistant/AssistantFunctions.cs`](../azure-backend/src/CyVault.Api/Assistant/AssistantFunctions.cs).

**How it works now:**
- Checks the caller's Entra token with `CallerAuthentication`, the same as every other function.
  It needs the `Balance.ReadWrite` scope, because the assistant will read the user's balances.
- Reads the body `{ "question": "..." }`. The question must be 1–1000 characters, otherwise `400`.
- Returns a fixed answer: `{ "answer": "The assistant isn't connected yet." }`.

**Not yet:** no Foundry, no model call, no tools, no Bicep changes. The function is part of the
same Function App, so it deploys with the others and shares their Managed Identity.

**Checked:** the project builds and the function is registered with the route `me/assistant`.

## Step 2: Foundry resource and model

**What:** in [`azure-backend/infra/resources.bicep`](../azure-backend/infra/resources.bicep), under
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

## Step 3: Role on the Foundry resource

**What:** two role assignments in
[`azure-backend/infra/resources.bicep`](../azure-backend/infra/resources.bicep), scoped to the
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
[`azure-backend/infra/resources.bicep`](../azure-backend/infra/resources.bicep):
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

**What:** in [`azure-backend/infra/resources.bicep`](../azure-backend/infra/resources.bicep),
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

## Step 6a: Vector column on the balances table

**What:** every saved balance now carries the vector of its name and description.
- **`BalanceEntity.Vector`** ([BalanceEntity.cs](../azure-backend/src/CyVault.Api/Balance/BalanceEntity.cs)):
  1536 little-endian floats stored as bytes (about 6 KB, under Table Storage's 64 KB limit per
  column). Table Storage has no schema, so there's no migration: older rows simply have no
  `Vector` until they're saved again or backfilled.
- **`TextEmbeddings`** ([Assistant/TextEmbeddings.cs](../azure-backend/src/CyVault.Api/Assistant/TextEmbeddings.cs)):
  calls `text-embedding-3-small` on Foundry with the `Azure.AI.OpenAI` SDK and the Function's
  Managed Identity (`az login` locally). Configured from `Assistant__Endpoint` and
  `Assistant__EmbeddingDeployment`.
- **`BalanceWriter.SaveAsync`** ([BalanceWriter.cs](../azure-backend/src/CyVault.Api/Balance/BalanceWriter.cs)):
  before writing, it reuses the stored vector when the name and description haven't changed (an
  edit of the amount or date, a retried save), and otherwise embeds the new text. Every way of
  saving a balance goes through it, including the rows a transfer writes.
- **Lists skip the column:** `GET /me/balances` reads every column except `Vector`
  (`BalanceEntity.ColumnsWithoutVector`), so pages stay as small as before.

**If embedding fails** (or there's no endpoint, as in local runs against Azurite), the balance is
still saved, without a vector, and a warning is logged. A save never fails because of the model.

**Not yet (step 6b):** uploading balances and their vectors to the AI Search index, and removing
them on delete.

**Checked:** the project builds. Not run against Azure yet: the resources aren't provisioned.
