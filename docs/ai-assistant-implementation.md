# AI assistant: implementation log

A short summary of each step as it's built. The design and the reasons behind it are in
[ai-assistant-function-vs-agent-service.md](ai-assistant-function-vs-agent-service.md); the RAG
flow is in [rag-flow-azure.svg](rag-flow-azure.svg).

## The plan

1. **Function stub**: a new function in the existing Function App. ✅
2. **Foundry**: a Foundry resource and a model deployment in Bicep. ✅
3. **Role**: the Function's Managed Identity may call the Foundry model. ✅
4. **Call the model**: the Function sends the question to the model and returns its answer.
5. **Tools and the agent loop**: read-only tools over the user's own data (balances, cards,
   transfers), always with the `oid` from the token.
6. **App screen**: ask a question from the app and show the answer.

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
