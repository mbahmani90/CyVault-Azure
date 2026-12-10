# Voice assistant plan (Realtime API)

Speech-to-speech assistant on the existing assistant screen. Debug env only.
Start with an openai.com API key; switch to Foundry (Azure OpenAI Realtime) after approval.

## How it works

1. App asks the backend for a voice session.
2. Backend creates a short-lived token with the model, the instructions and the tools
   (`search_balances`, `sum_balances`) and returns `{ token, connectUrl, expiresAt }`.
3. App connects to `connectUrl` over WebRTC with the token, streams mic audio, plays the reply.
4. When the model calls a tool, the app forwards it to the backend; the backend runs it for the
   signed-in user only (same code as text) and the app sends the result back to the model.

The API key never leaves the backend. The app never knows whether it talks to OpenAI or Foundry.

## Backend (azure-backend)

- `Assistant/VoiceSessions.cs`: creates the session token. Two providers behind one interface:
  - OpenAI: POST `https://api.openai.com/v1/realtime/client_secrets` with the API key.
  - Foundry: the Azure Realtime client-secret endpoint with Managed Identity.
  Picked by config: `Assistant:OpenAiApiKey` set → OpenAI, else Foundry.
- Share the instructions and tool definitions with `AssistantChat` / `AssistantTools` (no copies).
- `AssistantFunctions.cs`: two new routes, both signed-in user only:
  - `POST me/assistant/voice-session` → token, connect URL, expiry.
  - `POST me/assistant/tools` → `{ name, arguments }` → tool result JSON (runs `AssistantTools` for the caller's oid).
- Infra: `Assistant__OpenAiApiKey` as a Key Vault reference (debug only); realtime model deployment
  in Foundry behind the same "skip Foundry" flag as the text fallback.
- Tests: token request shape per provider, tool route rejects other users' ids, unknown tool → 400.

## App (feature/vault/assistant)

- data: `VoiceSessionDto` + `ToolCallDto`, `AssistantApiService` calls, mappers to domain.
- domain: `VoiceSession` model, `StartVoiceSessionUseCase`, `RunAssistantToolUseCase`.
- platform: a `RealtimeVoiceClient` (expect/actual; Android uses WebRTC) that connects, streams the mic,
  plays audio and emits events (transcript, tool call, state, error).
- presentation: `AssistantViewModel` gets voice intents (start, stop) and state (idle, connecting,
  listening, speaking, error); transcripts are added to the chat list. Screen only renders: a mic button.
- Mic permission request, strings in `strings.xml`, colors from the theme, test tags.
- Tests: ViewModel voice states, use cases, mappers, API service with a fake engine.

## Switch to Foundry later

Remove the API key, turn off the skip flag, `azd up -e debug`. No app change.

## Notes

- Voice is billed per audio minute and costs much more than text: keep it in debug, watch usage.
- Follow the kit's spoken Gemini Live assistant guide for the app-side pattern.
- Build after the text assistant works in debug.
