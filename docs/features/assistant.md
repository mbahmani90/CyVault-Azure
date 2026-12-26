# AI assistant

A chat that answers questions about the user's own balances ("how much did I spend on food in March?").
It is read-only: it never adds, changes or sends anything. Answers show their token count and cost and can be liked
or disliked; with a dislike the user may share the chat.

## Where it lives

The `assistant/` package in `:feature:vault`
(`feature/vault/src/commonMain/kotlin/com/cypressit/cyvault/feature/vault/assistant/`).

- Public entry: `AssistantScreen(onBack, viewModelStoreOwner)` in `VaultScreens.kt`, mapped to `AssistantRoute`.
  The app passes the **home's back stack entry** as owner, so leaving and reopening keeps the conversation.
- DI: `assistant/di/AssistantModule.kt`, in the `UserSession` scope.
- Strings: `feature/vault/src/commonMain/composeResources/values/strings.xml`. Test tags: `AssistantTags.kt`.
- Backend: `azure-backend/src/CyVault.Api/Assistant/` (tool loop, tools over the user's balances, usage log,
  feedback store, prompt versions in `AssistantPrompts.cs`: a default for every model plus per-model
  overrides), with evals in `evals/`.
- Docs: `docs/azure/ai-assistant-implementation.md` and the `assistant-*.svg` / `ai-assistant-eval-*.svg` diagrams.

## API

Scope `<appIdUri>/Balance.ReadWrite`; the user comes from the token only.

| Call | Route | Body |
|---|---|---|
| Ask | `POST /me/assistant` | `question` (1–1000 chars), `history` (earlier turns, oldest first), optional `model` (an id from the models call; missing means the default), optional `requestId` (a GUID; the app sends a new one with every request, so a retry after a failure gets a fresh id) |
| Models | `GET /me/assistant/models` | none; returns `{ "default": "gpt-5.4-mini", "models": [{ "id": "gpt-5.4-mini", "label": "GPT-5.4 mini" }, …] }` |
| Rate | `POST /me/assistant/feedback` | `answerId`, `rating` `up`/`down`, `sharedChat` only with `down` and the user's yes |

The response has `answer`, `answerId` (null when the API couldn't keep it, so it can't be rated) and `usage`
(input, cached input, output and total tokens, cost, currency). Both optional fields can be missing on older APIs.

Errors: `503` → `AssistantBusyException` (busy or not set up, or that model isn't run in this environment),
`504` → `AssistantTimeoutException`. A `model` not on the list is `400` with
`{ "error": "unknown_model", "message": "model must be one of: …" }`; the app should only send ids from the
models call (and fall back to no `model` when that call fails). The app never sends a prompt version: the
backend picks it for the model.

Limits per user, checked before any model call (defaults; the backend can change them):
- `429` `{ "error": "rate_limited", "message": … }` with a `Retry-After` header (seconds): more than 10
  questions in a minute or 200 in a UTC day.
- `429` `{ "error": "budget_exceeded", "message": … }` with `Retry-After` until the next UTC midnight: the
  day's 300,000 tokens are used up.
- `409` `{ "error": "duplicate_request", … }`: the same `requestId` again within 10 minutes (a retry of a
  question that already got its answer). A `requestId` that isn't a GUID is `400` `invalid_request_id`.

In the app (`AssistantApiService` + `toTooManyRequestsException` in the data mapper): `429` with
`budget_exceeded` → `AssistantBudgetExceededException`, any other or missing body → `AssistantRateLimitedException`,
both with `retryAfter` from the header in whole seconds (missing or not a number → null); `409` →
`AssistantDuplicateRequestException`. The ViewModel turns them into `AskFailed` reasons with messages from
strings, never the API's `message`: `RateLimited` ("Try again in a minute"), `DailyQuestionLimit` (a rate limit
with `Retry-After` over a minute: "Try again tomorrow"), `BudgetExceeded` ("It resets at midnight UTC"); a
duplicate is a plain `Failed`. Nothing is retried automatically. The usage row, feedback and cost are those of the chosen model.
The request timeout is 120 s because one answer may take several model calls.
The API is unchanged by the multi-agent backend: the backend now routes each question to sub-agents (accounts, stock) and returns one combined answer.
Both sub-agents are C# by default. Each also exists in Python in `azure-backend/src/CyVault.Agents`, with its own backend
setting to switch to it: `StockAgent__Runtime` and `AccountsAgent__Runtime`, off by default and for the debug environment
only. The Python accounts agent can only read balances, and gets the user's id from the .NET API, which takes it from the
token. The app can't tell the difference.

## Rules worth knowing

- **The conversation lives only on the device**, in the ViewModel. Each question is sent with the last
  `MAX_HISTORY_TURNS` (6) turns, each earlier answer cut to 4000 chars (`List<AssistantTurn>.forApi()`).
- Answers come as Markdown. `AnswerMarkdown` removes the marks and keeps the bold ranges (`StyledAnswer`), and
  `ChatMessageMapper` builds `ChatMessageUi` with formatted tokens and cost. No Markdown renderer in the UI.
- The suggested questions on the empty screen are strings, sent as they are.
- Changing what the assistant can answer is a **backend** change (tools, prompt, evals), not app work.
- Its Azure resources are only in the debug azd environment for now.

## Screen

`AssistantState`: `messages`, `question`, `isAsking`, `sharePromptFor` (the "Share this chat?" dialog),
`modelPicker` (`ModelPickerState`: the model dialog).
Intents: `QuestionChanged`, `SendQuestion`, `SuggestionClicked`, `LikeAnswer`, `DislikeAnswer`,
`ShareChatAnswered`, `SettingsClicked`, `ModelMenuExpandedChanged`, `ModelSelected`, `ConfirmModel`, `DismissDialog`,
`RetryModels`. Effects: `AskFailed(Busy | TimedOut | Failed | RateLimited | DailyQuestionLimit | BudgetExceeded | UnknownModel)`
puts the question back in the field, `RateFailed` resets the buttons, `ModelSaveFailed` keeps the model in use.

## Model choice in the app

- **Icon:** a Material Settings icon at the top right of the Assistant top bar (`AssistantTags.SETTINGS_BUTTON`).
  The top bar shows nothing else about the model.
- **Dialog:** a title, an exposed dropdown listing the models by label with the picked one shown, the model in
  use named small under it ("In use: …"), and Save / Cancel. Save applies the pick from the next question on;
  Cancel or a tap outside changes nothing. While the models load it shows a loading state; if the call fails, a
  short message and Retry, and questions keep going to the default (or the saved choice).
  Under the model part, a **Terms and risk notice** link (`AssistantTags.TERMS_BUTTON`) closes the dialog and
  opens the terms read-only (`AssistantEffect.OpenTerms` → `TermsNoticeRoute`); see `auth.md`.
- **Loading:** `GET /me/assistant/models` the first time the dialog opens (`LoadAssistantModelsUseCase`), kept for
  the screen's lifetime.
- **Saving:** Jetpack DataStore, the app's existing Preferences DataStore (the device-ID one, file
  `device_ids.preferences_pb`), key **`assistant-model`** (`DataStoreAssistantModelStore`). It's **one choice per
  device**, not per user, for now. Picking the default clears the key (`SaveAssistantModelUseCase`), so nothing is sent.
- **Sending:** `AskAssistantUseCase` sends the saved id as `model`; no saved id means no `model` in the body (the
  DTO field is `@EncodeDefault(NEVER)`, because the app's client encodes defaults).
- **Fallbacks:** a saved id that isn't in the models list is cleared when the list loads, and the default is shown.
  A `400 unknown_model` reply (`AssistantUnknownModelException`) clears the saved id, shows "That model isn't
  available. Using the default.", puts the question back in the field and drops the cached list, so the dialog
  loads it again. A `503` for a listed model is the usual Busy message.

## Tests

`AssistantApiServiceTest`, `AssistantMapperTest`, `AssistantRepositoryImplTest`, `DataStoreAssistantModelStoreTest`,
`AskAssistantUseCaseTest`, `RateAnswerUseCaseTest`, `LoadAssistantModelsUseCaseTest`, `SaveAssistantModelUseCaseTest`,
`AnswerMarkdownTest`, `ChatMessageMapperTest`, `ModelOptionMapperTest`, `AssistantViewModelTest`,
`AssistantModelPickerViewModelTest`, `AssistantScreenTest`, `AssistantModelDialogTest`, `AssistantRouteTest`;
fakes: `FakeAssistantRepository`, `InMemoryPreferencesDataStore`.
