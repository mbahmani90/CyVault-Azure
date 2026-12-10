# AI assistant over user data: own loop in a Function vs Foundry Agent Service

> CyVault-Azure (per-user transfers, cards and balances in Azure
> Table Storage, .NET Azure Functions, Entra tokens). Status: design decision, not built yet.
> Summary of the design discussion of 2026-12-06.

The goal: a user asks a question ("how much did I spend last month?") and an LLM answers it by
reading **that user's** data through tools.

## Terms

| Term | What it is |
|---|---|
| **Azure AI Foundry** | The platform: one resource in your subscription. You deploy models in it. |
| **Azure OpenAI** | OpenAI models (GPT, embeddings) run by Microsoft inside Azure, now part of Foundry. Your own endpoint (`<resource>.openai.azure.com`), Managed Identity auth, data stays in your tenant and region, can be private only. |
| **Foundry Agent Service** | An **optional** part of Foundry. It runs the agent loop and stores conversations (threads) for you, and has built-in tools (file search, code interpreter, Bing). |
| **Tool calling** | A feature of the **model**, not of Agent Service. A deployed model plus the Chat Completions / Responses API is enough. |

The model always runs on Microsoft's side and you call it over an API, even in Azure. What Azure
changes is that the endpoint is a resource **you own**. A new subscription has none: create a
Foundry resource, deploy a model, and give the Function's Managed Identity the
*Cognitive Services OpenAI User* role. No access form is needed, but check the model's quota and
region.

## A tool has two parts

1. **Definition** sent to the model: name, description, JSON schema of the parameters, for example
   `get_transfers(from, to)`. It's data. Listing a tool gives the model no access to anything; it
   only lets the model *ask* for it.
2. **Code** that runs it: an ordinary C# method in the existing Function app, reusing the Table
   Storage code. No Function per tool.

## The two options

**A. Own loop in the Function (chosen)**
```
App ──token──▶ POST /assistant (Function)
Function → model: question + tool definitions
model → Function: "call get_transfers(from, to)"
Function runs it for the user ID from the token → model: result
... repeat ... → model: final answer → App
```
About 20 lines of `while` loop. Tools are sent with each request.

**B. Foundry Agent Service**
You create an agent once, with its instructions and tool list. Per question you post a message to a
thread and start a run. For your own function tools the run pauses (`requires_action`), your code
runs the tool and submits the output, and Foundry continues. "The loop runs on Foundry's side" means
Foundry keeps the conversation and decides the next step. Your code still runs the tools.

## Keeping each user to their own data

Foundry permissions apply to the whole resource, not to app users. Foundry doesn't know who the
user is, and **instructions to the model ("only use this user's ID") are not security**: a prompt
can trick the model. So the restriction is in your code:

1. Users never call Foundry. The app calls your Function with its Entra token, and only the
   Function (Managed Identity) talks to Foundry.
2. Tools take **no user ID parameter**. The Function runs every tool with the user ID (`oid`) from
   the **token on the current request**.
3. With Agent Service only: save thread ID → user ID and reject threads the user doesn't own.
4. Don't use Foundry-side tool types that call your API directly (Azure Functions tool, OpenAPI
   tool) for user data. Those calls carry no user token, so the user ID would have to come from
   the model.

**Conclusion: for security, tools that read user data run in your own Function code.** That's
the main reason for option A.

## Comparison

| | Own loop in Function | Foundry Agent Service |
|---|---|---|
| Restrict each user to their own data | Always: your code runs every tool with the token's user ID | Only with your own function tools; built-in / Foundry-called tools can't |
| Loop code | You write it (small) | Still needed to run your tools and submit results |
| Conversations | Not stored (or stored in your tables) | Stored in Foundry: user financial data, needs retention, deletion and ownership checks |
| Parts to manage | One endpoint | Agents, threads, runs, status checks |
| Built-in tools (file search, code interpreter, Bing) | No | Yes |
| Saved chat history | Build it yourself | Included |
| Portal tracing of runs | Use App Insights | Included |

## Rules

- Tools are **read-only**. Moving money goes through the existing transfer + SCA flow, never
  through the agent.
- Deploy the model in your own Foundry resource so data never goes to an outside provider.
- Fixed tools, not model-written queries: Table Storage has no SQL, and open-ended queries invite
  leaks and prompt injection.
- Move to Agent Service later only if saved chat history or built-in tools are needed. The tool
  definitions and C# methods stay the same.
