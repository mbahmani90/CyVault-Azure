# CyVault Azure backend

The Azure Functions API behind the app's profile photo and balances: `.NET 10` isolated Functions on
Flex Consumption, Blob and Table Storage reached through a Managed Identity, and Microsoft Entra
External ID for sign-in. Everything is code (Bicep and PowerShell) and deploys with the Azure
Developer CLI (`azd`). How the API, its tokens and its storage access work is described in the
[main README](../README.md#profile-photo-api-function-app-access-to-blob-storage).

## Requirements

- .NET 10 SDK
- Azure Functions Core Tools 4
- Azure CLI and Azure Developer CLI (`azd`)
- Azurite, the local storage emulator (`npm install -g azurite`)
- PowerShell 7 (`pwsh`) for the Entra hooks, and for Google sign-in the Microsoft Graph module
  (`Install-Module Microsoft.Graph.Authentication -Scope CurrentUser`)

## Environments

Each azd environment is a full copy of the backend: its own Entra External ID tenant (so its own
users), app registrations, user flow, Function App and storage.

| azd environment | Used by | Tenant (users) | Entra apps | Azure resources |
|---|---|---|---|---|
| `dev` | release builds (production) | `cyvault.onmicrosoft.com` | `CyVault API`, `CyVault Mobile`, user flow `SignUpSignIn` | `rg-cyvault-dev` |
| `debug` | debug builds | `cyvaultdebug.onmicrosoft.com` | `CyVault API (debug)`, `CyVault Mobile (debug)`, user flow `SignUpSignIn (debug)` | `rg-cyvault-debug` |

The Android app picks its environment by build type. Debug builds sign in to the debug tenant
(`androidApp/src/debug/res/raw/auth_config_native_auth.json`) and call the debug API (the
`CyVaultApiConfig` that `androidApp/src/debug` provides through Koin); release builds use
production (`src/main`'s MSAL config and `CyVaultApiConfig.Production`).

Each environment's backend is all code:

- **Tenant:** [`infra/tenant/tenant.bicep`](infra/tenant/tenant.bicep), one `.bicepparam` per tenant.
  Deployed once, outside azd; azd never deletes a tenant.
- **Google sign-in in the tenant:** [`Set-GoogleProvider.ps1`](infra/entra/Set-GoogleProvider.ps1),
  once per tenant. It asks for the Google client secret and sends it only to Entra.
- **App registrations, consent and user flow:** [`entra.json`](infra/entra/entra.json), applied by
  [`Set-EntraApps.ps1`](infra/entra/Set-EntraApps.ps1), which azd runs before every `azd provision`
  and `azd up`. It creates what's missing, updates what differs, and saves the app IDs for Bicep.
  `-WhatIf` shows what it would change without changing anything.
- **Function App and storage:** [`infra/main.bicep`](infra/main.bicep), wired to the environment's
  tenant through the Function App's `AzureAd__*` settings.

## Run locally

From `src/CyVault.Api`:

```bash
cp local.settings.sample.json local.settings.json
```

Put the API's client ID in `AzureAd__ClientId` in `local.settings.json`, which is git-ignored. To try
sign-out locally, create a client secret in the CyVault API registration (**Certificates & secrets**) and
put it in `Graph__ClientSecret`. Start Azurite (the local Blob Storage emulator) in one terminal and the Function in another:

```bash
azurite --silent --location ../../.azurite
```

```bash
func start
```

On Windows PowerShell, use `azurite.cmd` if script execution is disabled. The API listens on
`http://localhost:7158/api/me/avatar` and answers `401` without a valid access token.

## Tests

`tests/CyVault.Api.Tests` tests the balance feature layer by layer: the domain and API layers on
fakes, the data layer (`TableBalanceRepository`) on Azurite. With Azurite running, from
`azure-backend`:

```bash
dotnet test tests/CyVault.Api.Tests
```

Only the unit tests (no Azurite needed): `dotnet test tests/CyVault.Api.Tests --filter "Category!=Azurite"`.
Fix formatting: `dotnet format src/CyVault.Api/CyVault.Api.csproj` and the same for the test project.

CI runs on every change under `azure-backend/`, in `.github/workflows/ci.yml` and
`azure-pipelines-backend.yml`: a build with warnings as errors, then unit tests, integration tests
(Azurite as a container) and a `dotnet format` check in parallel. In GitHub Actions, **Python agent tests** also
runs for changes to `src/CyVault.Agents` or `evals/`.

## Deploy to Azure

From this folder (`azure-backend/`). To create the **debug** environment from nothing:

1. Create its tenant (prints `tenantId` and `instance`):

   ```bash
   az deployment group create -g cyvault-rg -f infra/tenant/tenant.bicep -p infra/tenant/debug.bicepparam
   ```

2. Sign the Azure CLI in to the new tenant, and tell azd about it:

   ```bash
   az login --tenant <tenantId> --allow-no-subscriptions
   ```

   ```bash
   azd env new debug
   ```

   ```bash
   azd env set ENTRA_TENANT_ID <tenantId>
   ```

   ```bash
   azd env set ENTRA_INSTANCE https://cyvaultdebug.ciamlogin.com/
   ```

3. Add Google sign-in with your Google OAuth client ID. It asks for the secret, then prints the
   redirect URIs to add to that client in the Google Cloud console:

   ```bash
   pwsh ./infra/entra/Set-GoogleProvider.ps1 -EnvironmentName debug -ClientId <Google client ID>
   ```

4. Set the region (some, like West Europe, refuse new resources), create the Entra apps once on their
   own (on a new environment `azd up` asks for `entraApiClientId` before it runs hooks), then deploy:

   ```bash
   azd env set AZURE_LOCATION northeurope
   ```

   ```bash
   azd hooks run preprovision
   ```

   ```bash
   azd up
   ```

An environment whose Entra apps already exist (like `dev`) has their IDs saved in the azd environment
(`ENTRA_API_CLIENT_ID`, `ENTRA_MOBILE_CLIENT_ID`), so the hook updates them instead of creating new
ones; without `ENTRA_TENANT_ID` it uses the production tenant.

### Check the tenant before every deploy

The azd environment files (`.azure/<env>/.env`) are git-ignored, so each machine has its own copy,
and nothing stops a `debug` environment from holding production's Entra values. When it does,
`azd up -e debug` changes the **production** tenant's app registrations and points the debug Function
App at the production API, so every request from a debug build fails with `401`. This happened once:
the debug env file had lost its debug values.

Before `azd up` or `azd provision`, check the environment's Entra values:

```bash
azd env get-values -e debug | grep ENTRA_
```

They must match the environment's row in the table above, and the Android build that uses it:

| Value | `debug` | `dev` (production) |
|---|---|---|
| `ENTRA_TENANT_ID` | `716c5a4a-3127-449c-8f78-fc715bd7ac06` | `e5cb5788-11bc-499b-82f2-095c6f201b40` |
| `ENTRA_INSTANCE` | `https://cyvaultdebug.ciamlogin.com/` | `https://cyvault.ciamlogin.com/` |
| `ENTRA_API_CLIENT_ID` | `7b114a03-…` (debug build's `appIdUri` in `androidApp/src/debug`) | `61a46c01-…` |
| `ENTRA_MOBILE_CLIENT_ID` | `990b363b-…` (`client_id` in `androidApp/src/debug/res/raw`) | `63b77443-…` (`client_id` in `androidApp/src/main/res/raw`) |

Then dry-run the Entra hook: its first line names the tenant it will change, and it lists every
change without making it:

```powershell
function v($name) { azd env get-value $name -e debug }
./infra/entra/Set-EntraApps.ps1 -EnvironmentName debug -WhatIf -TenantId (v ENTRA_TENANT_ID) -Instance (v ENTRA_INSTANCE) `
  -ApiClientId (v ENTRA_API_CLIENT_ID) -MobileClientId (v ENTRA_MOBILE_CLIENT_ID) -GoogleProviderId (v ENTRA_GOOGLE_PROVIDER_ID)
```

Pass the values as above: run by hand, the script doesn't read the azd environment, and without them it uses the
**production** tenant.

If a value is wrong, fix it with `azd env set -e <env> <NAME> <value>` before deploying. After a
deploy, the Function App's `AzureAd__TenantId` and `AzureAd__ClientId` settings show which tenant and
API it trusts.

`azd up` asks for a subscription and region, creates the resources in `infra/` (Flex Consumption
Function App, two storage accounts with shared keys disabled, Application Insights, the Function's
Managed Identity and its role assignments) and deploys the code. It prints `API_BASE_URL` at the end.
The signed-in developer also gets blob access to the `avatars` container, so the Function can run
locally against the real storage through `az login`.

## Server-side sign-out

`POST /me/signout` revokes the user's Entra refresh tokens on **all** devices through Microsoft Graph's
`revokeSignInSessions`. Access tokens already issued stay valid until they expire (about an hour). The
Function calls Graph as the CyVault API app; the mobile app gets no Graph permission. How the flow works,
with a diagram, is in the [main README](../README.md#server-side-sign-out-revoking-the-users-entra-sessions).
These steps are manual for now, once per environment, in its tenant:

1. In the **CyVault API** registration: **API permissions → Add a permission → Microsoft Graph →
   Application permissions → `User.RevokeSessions.All`**, then grant admin consent.
   `Set-EntraApps.ps1` doesn't know about this permission yet, so after it runs the portal may list it
   under "Other permissions granted"; the consent, which is what counts, stays.
2. After the first `azd up`, let the Function call Graph without a secret: in the same registration,
   **Certificates & secrets → Federated credentials → Add credential → Other issuer**:

   - Issuer: `https://login.microsoftonline.com/<AZURE_TENANT_ID>/v2.0`
   - Subject identifier: `<FUNCTION_PRINCIPAL_ID>`
   - Audience: `api://AzureADTokenExchange`

   Both values are in `azd env get-values`. The Function's Managed Identity then signs in as the
   CyVault API app. If the tenant doesn't accept the federated credential, set the
   `Graph__ClientSecret` app setting on the Function App instead.

## Assistant usage

Every assistant answer saves its tokens and cost to the `assistantusage` table (`PartitionKey` =
the user's `oid`, newest first) and returns them with the answer, so the app shows them under it.
The cost uses the prices per million tokens in `Assistant__Pricing__*`, set in `resources.bicep`
(`assistantPricing`): change them there when the model or its price changes. The question and the
answer are never stored. How it works: [assistant-usage-flow.svg](../docs/azure/assistant-usage-flow.svg).

To watch it as charts, open **Azure portal > Monitor > Workbooks > CyVault assistant (&lt;env&gt;)**
(also under the Application Insights resource). Bicep deploys it from
`infra/workbooks/assistant.workbook.json`: answers, tokens and cost per day, cost per answer and per
user, model calls per answer, response time (p50/p95) and requests by result (200, 502, 503, 504).

## Feedback intake

A nightly timer Function (`FeedbackIntake`, 02:00 UTC) turns the previous UTC day's shared dislikes
into cleaned eval candidates, one blob per day in the `eval-candidates` container. No model call;
personal data is stripped in code. It does nothing until the `feedback-intake-salt` secret is set in
the environment's Key Vault. Details: [ai-assistant-implementation.md](../docs/azure/ai-assistant-implementation.md#step-15-nightly-feedback-intake).

## Stock data

A nightly timer Function (`StockScoring`, 22:30 UTC) fetches S&P 500 data from Finnhub's free tier,
labels new headlines with the assistant's small model, scores each stock and saves the day's rows to
the `stockdaily` and `stocknews` tables. It does nothing until the `finnhub-api-key` secret is set in
the environment's Key Vault. What runs, the tables, the score formula and the one-time setup:
[stock-data.md](../docs/azure/stock-data.md). The scores rank by criteria; they are not investment advice.

## Python stock agent (debug only)

The stock agent and the accounts agent also exist in Python, in [`src/CyVault.Agents`](src/CyVault.Agents/README.md),
together in a second Function App. Every environment has them off by default. Three values in the azd environment decide:

| Value | Default | Meaning |
|---|---|---|
| `DEPLOY_PYTHON_AGENT` | `false` | `true` creates the Python app and lets `azd deploy` deploy its code |
| `STOCK_AGENT_RUNTIME` | `csharp` | Which stock agent answers: `csharp` or `python`. `python` needs the first line |
| `ACCOUNTS_AGENT_RUNTIME` | `csharp` | The same for the accounts agent. `python` also lets the Python app read the balances: see [The accounts agent in Python](#the-accounts-agent-in-python) |

The last two don't depend on each other. So you can deploy the Python app while the C# agents still answer, then switch, and switch back, without
deleting anything. Use it in `debug` only, like the rest of the assistant.

**What it may do.** The app has its own storage account for the Functions runtime, because the .NET app's
holds that app's code and keys. Its Managed Identity can read the `stockdaily` and `stocknews` tables and use
the model (on the OpenAI API: read that one secret). While `ACCOUNTS_AGENT_RUNTIME` has never been `python`, it
can't reach anything about users. With `python` it can also read all users' balances, and nothing else about them.

**Who may call it.** Only the .NET app. App Service Authentication checks the Entra token before our code
runs: no valid token is a `401`, somebody else's is a `403`. The token is for the app registration
`CyVault Python Agent (debug)`, which has no secret and no permissions. It's in the **subscription's** tenant
(`AZURE_TENANT_ID`), where Managed Identities live, not in the users' tenant (`ENTRA_TENANT_ID`).

All commands below are for PowerShell 7 (`pwsh`), from `azure-backend/`.

### Turn it on

1. [Check the tenant](#check-the-tenant-before-every-deploy) first:

   ```powershell
   azd env get-values -e debug | Select-String 'ENTRA_|AZURE_TENANT_ID|AZURE_SUBSCRIPTION_ID|ASSISTANT_PROVIDER'
   ```

   With `ASSISTANT_PROVIDER="openai"`, the `openai-api-key` secret must already be in the Key Vault.

2. Create the app registration, once per environment. Your account must be allowed to register applications
   in the subscription's tenant (the default for members, else the *Application Developer* role):

   ```powershell
   az login --tenant (azd env get-value AZURE_TENANT_ID -e debug)
   ./infra/entra/Set-PythonAgentApp.ps1 -EnvironmentName debug -WhatIf   # shows the tenant and the changes
   ./infra/entra/Set-PythonAgentApp.ps1 -EnvironmentName debug           # saves PYTHON_AGENT_CLIENT_ID
   ```

3. Preview, create the resources, deploy the code. The C# agents keep answering. The preview runs the
   `preprovision` hook too, so it already applies `entra.json`:

   ```powershell
   azd env set DEPLOY_PYTHON_AGENT true -e debug
   azd provision --preview -e debug
   azd provision -e debug
   azd deploy -e debug          # both apps: the .NET app needs its code that can call Python
   ```

4. Check that nobody else gets in. This must print `401` twice:

   ```powershell
   $url = azd env get-value PYTHON_AGENT_URL -e debug
   foreach ($path in 'stock', 'accounts') {
     (Invoke-WebRequest "$url/api/$path/ask" -Method Post -Body '{}' -ContentType application/json -SkipHttpErrorCheck).StatusCode
   }
   ```

### Switch the stock agent between C# and Python

```powershell
azd env set STOCK_AGENT_RUNTIME python -e debug   # or csharp, to go back
azd provision --preview -e debug
azd provision -e debug
```

Then ask the assistant in a debug build about a stock. In Application Insights > **Logs**, both apps' requests
have the same `operation_Id`:

```kusto
requests | where timestamp > ago(1h) | where cloud_RoleName startswith "func-cyvault"
| project timestamp, cloud_RoleName, name, resultCode, duration, operation_Id
```

When the assistant says an answer isn't available, look at the Python app's `resultCode`:

| Code | Meaning |
|---|---|
| no request | The .NET app got no token (its log says why), or App Service refused it: `401` wrong tenant or audience, `403` wrong identity |
| `401` | Our own check refused it: `StockAgent__AllowedCallerId` isn't the .NET app's identity |
| `502` | The model, the tables or the search failed. Right after a role is added, it can need some minutes to work |
| `503` | No model or key; for the accounts agent also no search or embedding settings. If the secret was added later, restart the app: `az functionapp restart` |

### The accounts agent in Python

It answers questions about the signed-in user's own balances, so the Python app then needs to read private data.
Use it in `debug` only. `ACCOUNTS_AGENT_RUNTIME=python` adds this, and nothing more:

| Where | What |
|---|---|
| .NET app settings | `AccountsAgent__Runtime`, `AccountsAgent__Url`, `AccountsAgent__Audience` |
| Python app settings | `BalanceStorage__TableServiceUri`, `BalanceStorage__TableName`, `Search__Endpoint`, `Search__IndexName`, `Assistant__EmbeddingDeployment`, with the .NET app's values |
| Python app role | *Storage Table Data Reader* on the `balances` table only |
| Python app role | *Search Index Data Reader* on the search service |

It can't write anything, and it can't read the photos, cards, phones, transfers or keys. Azure can't limit a role to one
user's rows, so the code does: the .NET app sends the `oid` from the user's token, and every read uses it
([the rules](src/CyVault.Agents/README.md#private-data-the-rules-of-the-accounts-agent)).

The search role is on the whole service because Bicep can't check a role on one index (an index isn't an ARM
resource). `balances` is the only index there. Before adding another one, limit the role to `balances`.

The agent uses the assistant's default model. `AccountsAgent__Model` could choose another, but Bicep doesn't set it.

**Turn the Python accounts agent on.** Deploy the code first, while C# still answers, then switch:

1. [Check the tenant](#check-the-tenant-before-every-deploy) first:

   ```powershell
   azd env get-values -e debug | Select-String 'ENTRA_|AZURE_TENANT_ID|AZURE_SUBSCRIPTION_ID|ASSISTANT_PROVIDER|_AGENT'
   ```

   `DEPLOY_PYTHON_AGENT` must be `true`; if it isn't, do all of [Turn it on](#turn-it-on).
   `ACCOUNTS_AGENT_RUNTIME` must be missing or `csharp`.

2. Deploy the code of both apps. An older .NET app ignores the switch and keeps using C#:

   ```powershell
   azd deploy -e debug
   ```

   Ask the assistant about a balance: C# must still answer. Then do step 4 of [Turn it on](#turn-it-on): `401` twice.

3. Switch. The preview must not delete anything:

   ```powershell
   azd env set ACCOUNTS_AGENT_RUNTIME python -e debug
   azd provision --preview -e debug
   azd provision -e debug
   ```

4. Ask about a balance again, with the query above to see that `func-cyvault-agents-...` answered. New roles can take
   about 10 minutes to work; until then the assistant says the answer isn't available (`502`).

**Turn the Python accounts agent off.** Two steps, because Bicep only adds: it takes the settings away, but **the two
roles stay in Azure until you delete them**.

1. Check the tenant as above, then let C# answer again:

   ```powershell
   azd env set ACCOUNTS_AGENT_RUNTIME csharp -e debug
   azd provision --preview -e debug
   azd provision -e debug
   ```

2. Find the two roles. This only reads. It looks for the Python app's identity, these two roles and these two exact
   places, and stops when a value is missing or isn't debug's:

   ```powershell
   $sub = azd env get-value AZURE_SUBSCRIPTION_ID -e debug
   $group = azd env get-value AZURE_RESOURCE_GROUP -e debug
   $app = azd env get-value PYTHON_AGENT_APP_NAME -e debug   # func-cyvault-agents-...
   $id = az functionapp identity show --subscription $sub -g $group -n $app --query principalId -o tsv
   $found = @()
   if ($group -ne 'rg-cyvault-debug' -or $app -notlike 'func-cyvault-agents-?*' -or $id -notmatch '^[0-9a-f-]{36}$') {
     throw 'Stop: these are not the values of the debug Python app.'
   }
   $providers = "/subscriptions/$sub/resourceGroups/$group/providers"
   $token = $app.Replace('func-cyvault-agents-', '')
   $places = @{
     'Storage Table Data Reader' = "$providers/Microsoft.Storage/storageAccounts/stcyvav$token/tableServices/default/tables/balances"
     'Search Index Data Reader'  = "$providers/Microsoft.Search/searchServices/srch-cyvault-$token"
   }
   $found = @(foreach ($role in $places.Keys) {
     az role assignment list --subscription $sub --assignee-object-id $id --role $role --scope $places[$role] -o json |
       ConvertFrom-Json | Where-Object { $_.principalId -eq $id -and $_.scope -eq $places[$role] }
   })
   $found | Format-List roleDefinitionName, principalId, scope
   ```

   It must show two roles: one ends in `/tables/balances`, the other in `/searchServices/srch-cyvault-...`.

3. Delete those two by their own ids, in the same window:

   ```powershell
   foreach ($assignment in $found) { az role assignment delete --subscription $sub --ids $assignment.id }
   ```

   Run step 2 again: now it must show nothing. It can take some minutes until Azure refuses the app everywhere.

Don't use `az role assignment delete` without `--ids` here: it deletes everything that matches, and with an empty
variable that can be far too much.

### Turn it off

Switching to `csharp` is enough for the stock agent: an idle app costs almost nothing. For the accounts agent, also
delete its two roles, as above. To delete the whole app, first switch **both** to `csharp` and provision, then:

```powershell
azd env set DEPLOY_PYTHON_AGENT false -e debug   # Bicep stops creating it, but doesn't delete it
$group = azd env get-value AZURE_RESOURCE_GROUP -e debug
$app = azd env get-value PYTHON_AGENT_APP_NAME -e debug   # func-cyvault-agents-...
$id = az functionapp identity show -g $group -n $app --query principalId -o tsv
# With an empty $id the next line would list, and delete, everybody's roles.
if ($app -notlike 'func-cyvault-agents-?*' -or $id -notmatch '^[0-9a-f-]{36}$') { throw 'Stop: Python app not found.' }
az role assignment list --assignee $id --all --query "[].id" -o tsv | ForEach-Object { az role assignment delete --ids $_ }
az functionapp delete -g $group -n $app
az appservice plan delete -g $group -n $app.Replace('func-', 'plan-')
az storage account delete -g $group -n $app.Replace('func-cyvault-agents-', 'stcyvpy')
az ad app delete --id (azd env get-value PYTHON_AGENT_CLIENT_ID -e debug)
azd env set PYTHON_AGENT_CLIENT_ID '' -e debug
```

### Cost

Idle, close to nothing: some cents a month at most for the small storage account. An answer of 10 seconds
uses 20 GB-seconds; the first 100,000 a month are free for the whole subscription (about 5,000 answers, shared
with the .NET app), then it's about $0.0005 each. The model's tokens cost the same as with the C# agents. There
are no always-ready instances, so the first question after a quiet time is slower, and there are at most 5 instances.

## Push notifications

When a transfer completes, the Function sends a push to each phone of the receiver that saved its
token, through Firebase Cloud Messaging (HTTP v1). The push carries data only (`type`, `transferId`,
`amount`, `currency`, `sender`); the app turns it into a notification. After each sign-in the app
saves its FCM token with `PUT /me/push-tokens` (`{ "token": "…" }`), and on sign-out removes it
with `DELETE` on the same route and body. Tokens live in the `pushtokens` table (`PartitionKey` =
the user's `oid`, `RowKey` = the token's SHA-256), apart from the devices table, so a phone without
a fingerprint or face unlock, which has no signing key, still gets pushes. A token belongs to one
user at a time: saving it removes it from any other account that used the same phone. A push never
fails the transfer, and a token FCM no longer knows is dropped.

No Google key exists: Google trusts the Function's Managed Identity through **workload identity
federation**. How the flow works, with a diagram, is in the
[main README](../README.md#push-notifications-workload-identity-federation-with-google). The Google
project is shared by all environments (`GOOGLE_PROJECT_ID` and `GOOGLE_PROJECT_NUMBER` in the azd
environment override it); without a project, no push is sent, as in local runs. Set up once:

1. In Google Cloud Shell, in the Firebase project:

   ```bash
   gcloud services enable fcm.googleapis.com iamcredentials.googleapis.com sts.googleapis.com
   gcloud iam service-accounts create fcm-sender --display-name "CyVault push"
   gcloud projects add-iam-policy-binding <PROJECT_ID> --member "serviceAccount:fcm-sender@<PROJECT_ID>.iam.gserviceaccount.com" --role roles/firebasecloudmessaging.admin --condition None
   gcloud iam workload-identity-pools create azure --location global --display-name "Azure"
   gcloud iam workload-identity-pools providers create-oidc cyvault --workload-identity-pool azure --location global --issuer-uri "https://sts.windows.net/<AZURE_TENANT_ID>/" --allowed-audiences "api://<AZURE_TENANT_ID>/cyvault-fcm" --attribute-mapping "google.subject=assertion.sub"
   ```

2. In the Azure subscription's tenant (`AZURE_TENANT_ID`, not the External ID tenant), an app
   registration whose only job is to be the audience of the token Google checks. Entra only
   accepts identifier URIs that contain the tenant ID:

   ```bash
   az ad app create --display-name "CyVault FCM audience" --identifier-uris api://<AZURE_TENANT_ID>/cyvault-fcm --sign-in-audience AzureADMyOrg
   az ad sp create --id <its appId>
   ```

3. For each environment, after its first `azd up`, let its Function act as `fcm-sender`
   (`FUNCTION_PRINCIPAL_ID` is in `azd env get-values`):

   ```bash
   gcloud iam service-accounts add-iam-policy-binding fcm-sender@<PROJECT_ID>.iam.gserviceaccount.com --role roles/iam.workloadIdentityUser --member "principal://iam.googleapis.com/projects/<PROJECT_NUMBER>/locations/global/workloadIdentityPools/azure/subject/<FUNCTION_PRINCIPAL_ID>"
   ```
