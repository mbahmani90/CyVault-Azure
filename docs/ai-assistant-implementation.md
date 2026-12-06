# AI assistant: implementation log

A short summary of each step as it's built. The design and the reasons behind it are in
[ai-assistant-function-vs-agent-service.md](ai-assistant-function-vs-agent-service.md); the RAG
flow is in [rag-flow-azure.svg](rag-flow-azure.svg).

## The plan

1. **Function stub**: a new function in the existing Function App. ✅
2. **Foundry**: a Foundry resource and a model deployment in Bicep, and a role for the
   Function's Managed Identity.
3. **Call the model**: the Function sends the question to the model and returns its answer.
4. **Tools and the agent loop**: read-only tools over the user's own data (balances, cards,
   transfers), always with the `oid` from the token.
5. **App screen**: ask a question from the app and show the answer.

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
