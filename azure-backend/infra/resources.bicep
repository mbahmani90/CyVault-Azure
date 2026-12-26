// CyVault backend: a Flex Consumption Function App that reaches its storage only through its
// system-assigned Managed Identity. No storage account has shared keys enabled.

param environmentName string
param location string
param tags object
param principalId string
param entraInstance string
param entraTenantId string
param entraApiClientId string
param googleProjectId string
param googleProjectNumber string
@description('Where the assistant\'s models run: "foundry" (Azure AI Foundry, Entra ID only) or "openai" (the OpenAI API, with a key in Key Vault).')
param assistantProvider string
@description('Creates the Python agents\' Function App (python-agent.bicep).')
param deployPythonAgent bool
@description('Which stock agent the assistant asks: "csharp" (in this app) or "python" (the Python app).')
param stockAgentRuntime string
@description('Which accounts agent the assistant asks: "csharp" (in this app) or "python" (the Python app, which can then read the balances).')
param accountsAgentRuntime string
param pythonAgentClientId string

var token = toLower(uniqueString(subscription().id, resourceGroup().id, environmentName))
var avatarContainerName = 'avatars'
var balanceTableName = 'balances'
var cardTableName = 'cards'
var phoneTableName = 'phones'
var transferTableName = 'transfers'
var deviceTableName = 'devices'
var challengeTableName = 'challenges'
var pushTokenTableName = 'pushtokens'
var assistantUsageTableName = 'assistantusage'
var assistantFeedbackTableName = 'assistantfeedback'
var assistantLimitsTableName = 'assistantlimits'
// Per-user assistant limits (POST /me/assistant); 0 turns a check off.
var assistantLimitsPerMinute = 10
var assistantLimitsPerDay = 200
var assistantLimitsTokensPerDay = 300000
var assistantFeedbackContainerName = 'assistantfeedback'
// The nightly feedback intake: yesterday's shared dislikes, cleaned, one blob per day
// ({yyyy-MM-dd}.json), for the GitHub cases workflow. Schedule in NCRONTAB, UTC: 02:00 every day.
var evalCandidatesContainerName = 'eval-candidates'
var feedbackIntakeSchedule = '0 0 2 * * *'
var feedbackIntakeMaxCandidates = 10
var stockDailyTableName = 'stockdaily'
var stockNewsTableName = 'stocknews'
// The nightly stock scoring's schedule (NCRONTAB, UTC): 22:30, after the US close (21:00 UTC in winter, 20:00 in summer).
var stockScoringSchedule = '0 30 22 * * *'
var cardKeyName = 'card-key'
var feedbackKeyName = 'feedback-key'
var deploymentContainerName = 'app-package'
// The chat models the app's user may pick (GET /me/assistant/models), the same list as the eval
// workflow's model input. This one array drives both the Foundry deployments and the app settings
// (Assistant__Models__{n}__*). Per model:
// - id: what the app sends, the Foundry deployment name and the model name (on Foundry and OpenAI).
// - version: the Foundry model version (Sweden Central's catalog, checked 2026-12-14).
// - foundrySku: the Foundry deployment type, or '' when Foundry has no DataZoneStandard
//   deployment for it there (or it's retired). Those models are deployed only on the OpenAI API
//   path and left off the list when Foundry is used, so requests stay in the EU data zone.
// - capacity: thousands of tokens per minute on Foundry.
// - pricing: per million tokens in USD, OpenAI's list price. Each answer's cost is worked out from
//   its model's prices and saved with its tokens. Update them if a price changes.
var assistantModels = [
  {
    id: 'gpt-5.4', label: 'GPT-5.4', version: '2026-03-05', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '2.50', cachedInput: '0.25', output: '15.00' }
  }
  {
    id: 'gpt-5.4-mini', label: 'GPT-5.4 mini', version: '2026-03-17', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '0.75', cachedInput: '0.075', output: '4.50' }
  }
  {
    // GlobalStandard only in Sweden Central.
    id: 'gpt-5.4-nano', label: 'GPT-5.4 nano', version: '2026-03-17', foundrySku: '', capacity: 10
    pricing: { input: '0.20', cachedInput: '0.02', output: '1.25' }
  }
  {
    // GlobalStandard only in Sweden Central.
    id: 'gpt-5.2', label: 'GPT-5.2', version: '2025-12-11', foundrySku: '', capacity: 10
    pricing: { input: '1.75', cachedInput: '0.175', output: '14.00' }
  }
  {
    id: 'gpt-5.1', label: 'GPT-5.1', version: '2025-11-13', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '1.25', cachedInput: '0.125', output: '10.00' }
  }
  {
    id: 'gpt-5', label: 'GPT-5', version: '2025-08-07', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '1.25', cachedInput: '0.125', output: '10.00' }
  }
  {
    id: 'gpt-5-mini', label: 'GPT-5 mini', version: '2025-08-07', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '0.25', cachedInput: '0.025', output: '2.00' }
  }
  {
    id: 'gpt-5-nano', label: 'GPT-5 nano', version: '2025-08-07', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '0.05', cachedInput: '0.005', output: '0.40' }
  }
  {
    id: 'gpt-4.1', label: 'GPT-4.1', version: '2025-04-14', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '2.00', cachedInput: '0.50', output: '8.00' }
  }
  {
    id: 'gpt-4.1-mini', label: 'GPT-4.1 mini', version: '2025-04-14', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '0.40', cachedInput: '0.10', output: '1.60' }
  }
  {
    id: 'gpt-4.1-nano', label: 'GPT-4.1 nano', version: '2025-04-14', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '0.10', cachedInput: '0.025', output: '0.40' }
  }
  {
    id: 'gpt-4o', label: 'GPT-4o', version: '2024-11-20', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '2.50', cachedInput: '1.25', output: '10.00' }
  }
  {
    id: 'gpt-4o-mini', label: 'GPT-4o mini', version: '2024-07-18', foundrySku: 'DataZoneStandard', capacity: 10
    pricing: { input: '0.15', cachedInput: '0.075', output: '0.60' }
  }
  {
    // Foundry retired it for inference on 2026-11-19.
    id: 'o3', label: 'o3', version: '2025-04-16', foundrySku: '', capacity: 10
    pricing: { input: '2.00', cachedInput: '0.50', output: '8.00' }
  }
  {
    // Foundry retired it for inference on 2026-11-19.
    id: 'o4-mini', label: 'o4-mini', version: '2025-04-16', foundrySku: '', capacity: 10
    pricing: { input: '1.10', cachedInput: '0.275', output: '4.40' }
  }
]
// Used when the request names no model.
var assistantDefaultModel = 'gpt-5.4-mini'
var assistantFoundryModels = filter(assistantModels, model => !empty(model.foundrySku))
// The allowlist the Function gets: only models this provider can run.
var assistantAvailableModels = useFoundry ? assistantFoundryModels : assistantModels
// Must be on the available list, else the deployment fails here.
var assistantDefault = first(filter(assistantAvailableModels, model => model.id == assistantDefaultModel))!
// Assistant__Models__{n}__Id, __Label, __Deployment and __Pricing__*, one set per available model.
var assistantModelSettings = reduce(range(0, length(assistantAvailableModels)), {}, (settings, i) => union(settings, {
  'Assistant__Models__${i}__Id': assistantAvailableModels[i].id
  'Assistant__Models__${i}__Label': assistantAvailableModels[i].label
  'Assistant__Models__${i}__Deployment': assistantAvailableModels[i].id
  'Assistant__Models__${i}__Pricing__InputPerMillion': assistantAvailableModels[i].pricing.input
  'Assistant__Models__${i}__Pricing__CachedInputPerMillion': assistantAvailableModels[i].pricing.cachedInput
  'Assistant__Models__${i}__Pricing__OutputPerMillion': assistantAvailableModels[i].pricing.output
}))
var embeddingModelName = 'text-embedding-3-small'
var embeddingModelVersion = '1'
var embeddingModelCapacity = 50
var balanceIndexName = 'balances'
// Foundry lives apart from the rest: North Europe has no gpt-5.4-mini quota, Sweden Central has
// Data Zone Standard quota for both models.
var foundryLocation = 'swedencentral'
var foundryName = 'ai-cyvault-swc-${token}'
// The OpenAI API is a stopgap while Foundry can't be created on this subscription: no Foundry
// resource then, and the Function reads the OpenAI key from Key Vault instead.
var useFoundry = assistantProvider == 'foundry'
var openAIKeySecretName = 'openai-api-key'
// Finnhub's API key for the nightly stock scoring. Bicep doesn't create the secret (that would put
// the key in a parameter); the developer sets it once with `az keyvault secret set`. Until then the
// app setting stays an unresolved reference and the scoring logs and does nothing.
var finnhubKeySecretName = 'finnhub-api-key'
// The salt that hashes oid + answerId into the eval candidates' ids, so they can't be traced back to
// users. Set once by the developer, like the Finnhub key; until then the intake logs and does nothing.
var feedbackIntakeSaltSecretName = 'feedback-intake-salt'
// The model settings both Function Apps get, so the C# and the Python agents use the same provider
// and default model. On Foundry an app calls the models with its Managed Identity; on the OpenAI API
// with the key in Key Vault, which the Functions host reads with that identity.
var assistantSettings = {
  Assistant__Provider: assistantProvider
  Assistant__Endpoint: useFoundry ? 'https://${foundryName}.openai.azure.com/' : ''
  Assistant__OpenAIApiKey: useFoundry ? '' : '@Microsoft.KeyVault(VaultName=${keyVault.name};SecretName=${openAIKeySecretName})'
  Assistant__DefaultModel: assistantDefault.id
}
// Where the team lead finds the Python stock agent. None by default: the C# agent answers.
var stockAgentSettings = stockAgentRuntime != 'python' ? {} : {
  StockAgent__Runtime: 'python'
  StockAgent__Url: deployPythonAgent ? pythonAgent!.outputs.url : fail('STOCK_AGENT_RUNTIME=python needs DEPLOY_PYTHON_AGENT=true.')
  StockAgent__Audience: pythonAgent!.outputs.audience
}
// The same for the accounts agent. The two switches don't depend on each other.
var accountsAgentSettings = accountsAgentRuntime != 'python' ? {} : {
  AccountsAgent__Runtime: 'python'
  AccountsAgent__Url: deployPythonAgent ? pythonAgent!.outputs.url : fail('ACCOUNTS_AGENT_RUNTIME=python needs DEPLOY_PYTHON_AGENT=true.')
  AccountsAgent__Audience: pythonAgent!.outputs.audience
}
// Where the balances are: the table, the search index and the model that turns a search text into a
// vector. The Python app gets them too, but only when it is the accounts agent.
var balanceSettings = {
  BalanceStorage__TableServiceUri: avatarStorage.properties.primaryEndpoints.table
  BalanceStorage__TableName: balanceTableName
  Search__Endpoint: 'https://${search.name}.search.windows.net'
  Search__IndexName: balanceIndexName
  Assistant__EmbeddingDeployment: embeddingModelName
}

// Built-in role definition IDs
var roles = {
  storageBlobDataOwner: 'b7e6dc6d-f1e8-4753-8033-0f276bb0955b'
  storageBlobDataContributor: 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
  storageQueueDataContributor: '974c5e8b-45b9-4653-ba55-5f855dd0fb88'
  storageTableDataContributor: '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3'
  keyVaultCryptoUser: '12338af0-0e69-4776-bea7-57ae8d297424'
  keyVaultSecretsUser: '4633458b-17de-408a-b874-0445c86b69e6'
  keyVaultSecretsOfficer: 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
  cognitiveServicesOpenAIUser: '5e0bd9bd-7b93-4f28-af87-19fc36ad61bd'
  searchIndexDataContributor: '8ebe5a00-799e-43f5-93ac-243d3dce84a7'
  searchServiceContributor: '7ca78c08-252a-4471-8644-bb5ff32d4ba0'
}

// ---------- Monitoring ----------

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-cyvault-${token}'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-cyvault-${token}'
  location: location
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
  }
}

// The assistant's tokens, cost, speed and errors as charts: Azure portal > Monitor > Workbooks,
// or Application Insights > Workbooks. It reads the "Assistant usage" log line the Function writes
// for every answer, and the requests to POST /me/assistant.
resource assistantWorkbook 'Microsoft.Insights/workbooks@2023-06-01' = {
  name: guid(resourceGroup().id, 'cyvault-assistant-workbook')
  location: location
  tags: tags
  kind: 'shared'
  properties: {
    displayName: 'CyVault assistant (${environmentName})'
    category: 'workbook'
    sourceId: appInsights.id
    serializedData: loadTextContent('workbooks/assistant.workbook.json')
  }
}

// ---------- Storage ----------

// The Functions runtime's own storage (host state, deployment package). Not user data.
resource runtimeStorage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'stcyvrt${token}'
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }

  resource blobs 'blobServices' = {
    name: 'default'

    resource deployment 'containers' = {
      name: deploymentContainerName
      properties: { publicAccess: 'None' }
    }
  }
}

// User data: profile photos, one blob per user at avatars/{oid}/avatar.jpg; the balances and
// cards tables, one partition per user (PartitionKey = oid); and the phones table, which maps a
// phone number to the card it's linked to (PartitionKey = phone).
resource avatarStorage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'stcyvav${token}'
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    allowBlobPublicAccess: false
    allowSharedKeyAccess: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }

  resource blobs 'blobServices' = {
    name: 'default'

    resource avatars 'containers' = {
      name: avatarContainerName
      properties: { publicAccess: 'None' }
    }

    // Chats users shared with a dislike of an answer, encrypted with feedback-key, one blob per
    // answer at assistantfeedback/{oid}/{answerId}.json. Deleted after 90 days (managementPolicies).
    resource assistantFeedback 'containers' = {
      name: assistantFeedbackContainerName
      properties: { publicAccess: 'None' }
    }

    // Eval candidates from the nightly feedback intake: cleaned questions only, no oid or answerId.
    resource evalCandidates 'containers' = {
      name: evalCandidatesContainerName
      properties: { publicAccess: 'None' }
    }
  }

  // Shared chats are kept only as long as needed to turn them into eval cases.
  resource lifecycle 'managementPolicies' = {
    name: 'default'
    properties: {
      policy: {
        rules: [
          {
            name: 'delete-shared-assistant-chats'
            enabled: true
            type: 'Lifecycle'
            definition: {
              filters: {
                blobTypes: ['blockBlob']
                prefixMatch: ['${assistantFeedbackContainerName}/']
              }
              actions: {
                baseBlob: { delete: { daysAfterModificationGreaterThan: 90 } }
              }
            }
          }
        ]
      }
    }
    dependsOn: [blobs::assistantFeedback]
  }

  resource tableService 'tableServices' = {
    name: 'default'

    resource balances 'tables' = {
      name: balanceTableName
    }

    resource cards 'tables' = {
      name: cardTableName
    }

    resource phones 'tables' = {
      name: phoneTableName
    }

    resource transfers 'tables' = {
      name: transferTableName
    }

    resource devices 'tables' = {
      name: deviceTableName
    }

    resource challenges 'tables' = {
      name: challengeTableName
    }

    resource pushTokens 'tables' = {
      name: pushTokenTableName
    }

    // One row per assistant answer: its tokens, cost and prompt version.
    resource assistantUsage 'tables' = {
      name: assistantUsageTableName
    }

    // One row per rated answer: like or dislike, and whether the chat was shared.
    resource assistantFeedback 'tables' = {
      name: assistantFeedbackTableName
    }

    // Per user (PartitionKey oid) two reused rows: the question counters with recent request ids
    // ("requests") and the day's tokens ("tokens"). A new minute or day resets the count in place.
    resource assistantLimits 'tables' = {
      name: assistantLimitsTableName
    }

    // One row per stock per day (PartitionKey ticker, RowKey date): measures and scores. Kept.
    resource stockDaily 'tables' = {
      name: stockDailyTableName
    }

    // Labelled headlines per stock (PartitionKey ticker, RowKey date_newsId); the nightly run
    // deletes those older than 30 days.
    resource stockNews 'tables' = {
      name: stockNewsTableName
    }
  }
}

// ---------- Card encryption ----------

// Holds card-key, the RSA key that wraps each card's AES data key (envelope encryption, see
// CardEncryption). Access is by Azure RBAC role only, no access policies.
resource keyVault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-cyvault-${token}'
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
  }

  // Its private key never leaves the vault: the Function wraps with the public key and asks the
  // vault to unwrap.
  resource cardKey 'keys' = {
    name: cardKeyName
    properties: {
      kty: 'RSA'
      keySize: 2048
      keyOps: ['wrapKey', 'unwrapKey']
    }
  }

  // Wraps the data key of each chat shared with assistant feedback, as card-key does for cards.
  resource feedbackKey 'keys' = {
    name: feedbackKeyName
    properties: {
      kty: 'RSA'
      keySize: 2048
      keyOps: ['wrapKey', 'unwrapKey']
    }
  }
}

// ---------- AI assistant (Foundry) ----------

// The Foundry resource that hosts the assistant's model. Key login is off: callers must use
// Entra ID (the Function's Managed Identity), like every other resource here.
resource foundry 'Microsoft.CognitiveServices/accounts@2025-06-01' = if (useFoundry) {
  name: foundryName
  location: foundryLocation
  tags: tags
  kind: 'AIServices'
  sku: { name: 'S0' }
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    customSubDomainName: foundryName
    disableLocalAuth: true
    allowProjectManagement: true
    publicNetworkAccess: 'Enabled'
  }

  // Turns text into vectors for semantic search over balances (1536 numbers per text).
  // Deployments on one resource can't be created at the same time, hence the dependsOn.
  resource embeddingModel 'deployments' = {
    name: embeddingModelName
    sku: {
      name: 'DataZoneStandard'
      capacity: embeddingModelCapacity
    }
    properties: {
      model: {
        format: 'OpenAI'
        name: embeddingModelName
        version: embeddingModelVersion
      }
      versionUpgradeOption: 'OnceNewDefaultVersionAvailable'
    }
    dependsOn: [
      assistantModelDeployments
    ]
  }
}

// The chat models the user may pick, one deployment each. DataZoneStandard is pay per token,
// processed only inside the EU data zone. One at a time: deployments on one resource can't be
// created in parallel.
@batchSize(1)
resource assistantModelDeployments 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = [
  for model in assistantFoundryModels: if (useFoundry) {
    parent: foundry
    name: model.id
    sku: {
      name: model.foundrySku
      capacity: model.capacity
    }
    properties: {
      model: {
        format: 'OpenAI'
        name: model.id
        version: model.version
      }
      versionUpgradeOption: 'OnceNewDefaultVersionAvailable'
    }
  }
]

// ---------- Semantic search (Azure AI Search) ----------

// Holds the balances index: one document per balance with its vector, searched by the assistant.
// The Function creates the index and uploads the documents itself (Bicep can't create indexes).
// Always the Free tier (one per subscription), used by the debug environment only.
// Key login is off: callers use Entra ID roles only.
resource search 'Microsoft.Search/searchServices@2025-05-01' = {
  name: 'srch-cyvault-${token}'
  location: location
  tags: tags
  sku: { name: 'free' }
  properties: {
    replicaCount: 1
    partitionCount: 1
    disableLocalAuth: true
    publicNetworkAccess: 'enabled'
  }
}

// ---------- Function App ----------

resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: 'plan-cyvault-${token}'
  location: location
  tags: tags
  kind: 'functionapp'
  sku: {
    tier: 'FlexConsumption'
    name: 'FC1'
  }
  properties: {
    reserved: true // Linux
  }
}

resource functionApp 'Microsoft.Web/sites@2024-04-01' = {
  name: 'func-cyvault-${token}'
  location: location
  tags: union(tags, { 'azd-service-name': 'api' })
  kind: 'functionapp,linux'
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    siteConfig: {
      minTlsVersion: '1.2'
      ftpsState: 'Disabled'
    }
    functionAppConfig: {
      deployment: {
        storage: {
          type: 'blobContainer'
          value: '${runtimeStorage.properties.primaryEndpoints.blob}${deploymentContainerName}'
          authentication: {
            type: 'SystemAssignedIdentity'
          }
        }
      }
      scaleAndConcurrency: {
        maximumInstanceCount: 40
        instanceMemoryMB: 2048
      }
      runtime: {
        name: 'dotnet-isolated'
        version: '10.0'
      }
    }
  }

  resource settings 'config' = {
    name: 'appsettings'
    properties: union({
      // Identity-based connection to the runtime storage: no connection string or key.
      AzureWebJobsStorage__accountName: runtimeStorage.name
      APPLICATIONINSIGHTS_CONNECTION_STRING: appInsights.properties.ConnectionString
      AzureAd__Instance: entraInstance
      AzureAd__TenantId: entraTenantId
      AzureAd__ClientId: entraApiClientId
      AvatarStorage__BlobServiceUri: avatarStorage.properties.primaryEndpoints.blob
      AvatarStorage__ContainerName: avatarContainerName
      CardStorage__TableServiceUri: avatarStorage.properties.primaryEndpoints.table
      CardStorage__CardsTableName: cardTableName
      CardStorage__PhonesTableName: phoneTableName
      TransferStorage__TableServiceUri: avatarStorage.properties.primaryEndpoints.table
      TransferStorage__TableName: transferTableName
      DeviceStorage__TableServiceUri: avatarStorage.properties.primaryEndpoints.table
      DeviceStorage__TableName: deviceTableName
      ChallengeStorage__TableServiceUri: avatarStorage.properties.primaryEndpoints.table
      ChallengeStorage__TableName: challengeTableName
      PushTokenStorage__TableServiceUri: avatarStorage.properties.primaryEndpoints.table
      PushTokenStorage__TableName: pushTokenTableName
      AssistantUsageStorage__TableServiceUri: avatarStorage.properties.primaryEndpoints.table
      AssistantUsageStorage__TableName: assistantUsageTableName
      AssistantFeedbackStorage__TableServiceUri: avatarStorage.properties.primaryEndpoints.table
      AssistantFeedbackStorage__TableName: assistantFeedbackTableName
      AssistantFeedbackStorage__BlobServiceUri: avatarStorage.properties.primaryEndpoints.blob
      AssistantFeedbackStorage__ContainerName: assistantFeedbackContainerName
      EvalCandidatesStorage__BlobServiceUri: avatarStorage.properties.primaryEndpoints.blob
      EvalCandidatesStorage__ContainerName: evalCandidatesContainerName
      FeedbackIntakeSchedule: feedbackIntakeSchedule
      FeedbackIntake__MaxCandidates: string(feedbackIntakeMaxCandidates)
      // Read by the Functions host from Key Vault with the Function's identity (keyVaultSecretsUser below).
      FeedbackIntake__Salt: '@Microsoft.KeyVault(VaultName=${keyVault.name};SecretName=${feedbackIntakeSaltSecretName})'
      AssistantLimitsStorage__TableServiceUri: avatarStorage.properties.primaryEndpoints.table
      AssistantLimitsStorage__TableName: assistantLimitsTableName
      StockStorage__TableServiceUri: avatarStorage.properties.primaryEndpoints.table
      StockStorage__DailyTableName: stockDailyTableName
      StockStorage__NewsTableName: stockNewsTableName
      // Read by the Functions host from Key Vault with the Function's identity (keyVaultSecretsUser below).
      Stock__FinnhubApiKey: '@Microsoft.KeyVault(VaultName=${keyVault.name};SecretName=${finnhubKeySecretName})'
      StockScoringSchedule: stockScoringSchedule
      // Without a version, so new cards are always wrapped with card-key's current version.
      CardEncryption__KeyId: keyVault::cardKey.properties.keyUri
      FeedbackEncryption__KeyId: keyVault::feedbackKey.properties.keyUri
      // Pushes through FCM: Google trusts this Function's identity through workload identity
      // federation (pool "azure", provider "cyvault"), so no Google key is stored.
      Push__ProjectId: googleProjectId
      Push__ProjectNumber: googleProjectNumber
      Push__ServiceAccount: empty(googleProjectId) ? '' : 'fcm-sender@${googleProjectId}.iam.gserviceaccount.com'
      // Entra only allows identifier URIs that contain the tenant ID (or a verified domain).
      Push__Audience: 'api://${tenant().tenantId}/cyvault-fcm'
      // The assistant's provider, endpoint, key and default model are in assistantSettings, and the
      // chat models the user may pick in assistantModelSettings; both are merged below.
      // Assistant__Deployment and Assistant__Pricing__* are the default model's, for older code and
      // as the fallback price.
      Assistant__Deployment: assistantDefault.id
      Assistant__Pricing__Currency: 'USD'
      Assistant__Pricing__InputPerMillion: assistantDefault.pricing.input
      Assistant__Pricing__CachedInputPerMillion: assistantDefault.pricing.cachedInput
      Assistant__Pricing__OutputPerMillion: assistantDefault.pricing.output
      // Per user: questions per minute and per UTC day, and total tokens per UTC day (0 = no limit).
      Assistant__Limits__PerMinute: string(assistantLimitsPerMinute)
      Assistant__Limits__PerDay: string(assistantLimitsPerDay)
      Assistant__Limits__TokensPerDay: string(assistantLimitsTokensPerDay)
    }, balanceSettings, assistantSettings, assistantModelSettings, stockAgentSettings, accountsAgentSettings)
    dependsOn: [
      runtimeBlobOwner
      runtimeQueueContributor
      runtimeTableContributor
    ]
  }
}

// ---------- Python agents (optional) ----------

module pythonAgent 'python-agent.bicep' = if (deployPythonAgent) {
  name: 'python-agent'
  params: {
    location: location
    tags: tags
    token: token
    clientId: !empty(pythonAgentClientId) ? pythonAgentClientId : fail('PYTHON_AGENT_CLIENT_ID is empty: run infra/entra/Set-PythonAgentApp.ps1 first.')
    allowedCallerId: functionApp.identity.principalId
    appInsightsName: appInsights.name
    stockStorageName: avatarStorage.name
    stockDailyTableName: avatarStorage::tableService::stockDaily.name
    stockNewsTableName: avatarStorage::tableService::stockNews.name
    answersAccounts: accountsAgentRuntime == 'python'
    balanceSettings: accountsAgentRuntime == 'python' ? balanceSettings : {}
    balanceTableName: avatarStorage::tableService::balances.name
    searchName: search.name
    assistantSettings: assistantSettings
    foundryName: useFoundry ? foundry.name : ''
    keyVaultName: keyVault.name
    openAIKeySecretName: useFoundry ? '' : openAIKeySecretName
  }
}

// ---------- Role assignments (IAM) ----------

// The Functions host needs these on its own runtime storage account.
resource runtimeBlobOwner 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(runtimeStorage.id, functionApp.id, roles.storageBlobDataOwner)
  scope: runtimeStorage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageBlobDataOwner)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource runtimeQueueContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(runtimeStorage.id, functionApp.id, roles.storageQueueDataContributor)
  scope: runtimeStorage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageQueueDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource runtimeTableContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(runtimeStorage.id, functionApp.id, roles.storageTableDataContributor)
  scope: runtimeStorage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// The Function may read and write blobs in the avatars container only, not the whole account.
resource avatarsContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::blobs::avatars.id, functionApp.id, roles.storageBlobDataContributor)
  scope: avatarStorage::blobs::avatars
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageBlobDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Lets the developer run the Function locally against the real container through `az login`.
resource developerAvatarsContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::blobs::avatars.id, principalId, roles.storageBlobDataContributor)
  scope: avatarStorage::blobs::avatars
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageBlobDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write the balances table only, not the other tables in the account.
resource balancesContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::balances.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::balances
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Lets the developer run the Function locally against the real table through `az login`.
resource developerBalancesContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::balances.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::balances
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write the cards and phones tables, each granted on its own.
resource cardsContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::cards.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::cards
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource phonesContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::phones.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::phones
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Lets the developer run the Function locally against the real tables through `az login`.
resource developerCardsContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::cards.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::cards
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

resource developerPhonesContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::phones.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::phones
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write the transfers table: one row per transfer, under the sender.
resource transfersContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::transfers.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::transfers
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource developerTransfersContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::transfers.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::transfers
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write the devices table: one row per enrolled phone, under its owner.
resource devicesContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::devices.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::devices
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource developerDevicesContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::devices.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::devices
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write the challenges table: one row per transfer challenge, and each
// user's failed-signature count, under the sender.
resource challengesContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::challenges.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::challenges
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource developerChallengesContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::challenges.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::challenges
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write the pushtokens table: the phones that get each user's pushes.
resource pushTokensContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::pushTokens.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::pushTokens
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource developerPushTokensContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::pushTokens.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::pushTokens
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write the assistantusage table: the tokens and cost of each answer.
resource assistantUsageContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::assistantUsage.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::assistantUsage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource developerAssistantUsageContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::assistantUsage.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::assistantUsage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write the assistantfeedback table: likes and dislikes of answers.
resource assistantFeedbackTableContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::assistantFeedback.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::assistantFeedback
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource developerAssistantFeedbackTableContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::assistantFeedback.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::assistantFeedback
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write the assistantlimits table: per-user question counters and token budget.
resource assistantLimitsContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::assistantLimits.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::assistantLimits
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource developerAssistantLimitsContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::assistantLimits.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::assistantLimits
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write the stockdaily and stocknews tables: the nightly stock scoring.
resource stockDailyContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::stockDaily.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::stockDaily
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource developerStockDailyContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::stockDaily.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::stockDaily
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

resource stockNewsContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::tableService::stockNews.id, functionApp.id, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::stockNews
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource developerStockNewsContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::tableService::stockNews.id, principalId, roles.storageTableDataContributor)
  scope: avatarStorage::tableService::stockNews
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read and write blobs in the assistantfeedback container only: shared chats.
resource assistantFeedbackBlobContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::blobs::assistantFeedback.id, functionApp.id, roles.storageBlobDataContributor)
  scope: avatarStorage::blobs::assistantFeedback
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageBlobDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// The Function may read and write blobs in the eval-candidates container only: the nightly intake's output.
resource evalCandidatesBlobContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(avatarStorage::blobs::evalCandidates.id, functionApp.id, roles.storageBlobDataContributor)
  scope: avatarStorage::blobs::evalCandidates
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageBlobDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Lets the developer read shared chats to turn them into eval cases.
resource developerAssistantFeedbackBlobContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(avatarStorage::blobs::assistantFeedback.id, principalId, roles.storageBlobDataContributor)
  scope: avatarStorage::blobs::assistantFeedback
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageBlobDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may wrap and unwrap with the vault's keys, nothing more (no reading secrets or
// managing keys).
resource keyVaultCryptoUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(keyVault.id, functionApp.id, roles.keyVaultCryptoUser)
  scope: keyVault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.keyVaultCryptoUser)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Lets the developer run the Function locally against the real vault through `az login`.
resource developerKeyVaultCryptoUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(keyVault.id, principalId, roles.keyVaultCryptoUser)
  scope: keyVault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.keyVaultCryptoUser)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may call the Foundry resource's models (chat completions, embeddings), nothing
// more: it can't manage deployments, read keys or change the resource.
resource foundryOpenAIUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (useFoundry) {
  name: guid(foundry.id, functionApp.id, roles.cognitiveServicesOpenAIUser)
  scope: foundry
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.cognitiveServicesOpenAIUser)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Lets the developer run the Function locally against the real model through `az login`.
resource developerFoundryOpenAIUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (useFoundry && !empty(principalId)) {
  name: guid(foundry.id, principalId, roles.cognitiveServicesOpenAIUser)
  scope: foundry
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.cognitiveServicesOpenAIUser)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may read the vault's secrets: the Finnhub key, the feedback intake's salt, and with
// the OpenAI API its key.
resource keyVaultSecretsUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(keyVault.id, functionApp.id, roles.keyVaultSecretsUser)
  scope: keyVault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.keyVaultSecretsUser)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Lets the developer put the Finnhub key (and the OpenAI key) into the vault (`az keyvault secret set`).
resource developerKeyVaultSecretsOfficer 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(keyVault.id, principalId, roles.keyVaultSecretsOfficer)
  scope: keyVault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.keyVaultSecretsOfficer)
    principalId: principalId
    principalType: 'User'
  }
}

// The Function may create the balances index (Search Service Contributor) and upload, delete and
// search its documents (Search Index Data Contributor). Neither role reads admin keys.
resource searchServiceContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(search.id, functionApp.id, roles.searchServiceContributor)
  scope: search
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchServiceContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource searchIndexDataContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(search.id, functionApp.id, roles.searchIndexDataContributor)
  scope: search
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchIndexDataContributor)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Lets the developer run the Function locally against the real search service through `az login`.
resource developerSearchServiceContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(search.id, principalId, roles.searchServiceContributor)
  scope: search
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchServiceContributor)
    principalId: principalId
    principalType: 'User'
  }
}

resource developerSearchIndexDataContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(principalId)) {
  name: guid(search.id, principalId, roles.searchIndexDataContributor)
  scope: search
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchIndexDataContributor)
    principalId: principalId
    principalType: 'User'
  }
}

// For the federated credential that lets the Function call Graph as the CyVault API app.
output functionPrincipalId string = functionApp.identity.principalId

output pythonAgentAppName string = deployPythonAgent ? pythonAgent!.outputs.appName : ''
output pythonAgentUrl string = deployPythonAgent ? pythonAgent!.outputs.url : ''

output functionAppName string = functionApp.name
output apiBaseUrl string = 'https://${functionApp.properties.defaultHostName}/api'
output avatarBlobServiceUri string = avatarStorage.properties.primaryEndpoints.blob
output assistantProvider string = assistantProvider
output assistantEndpoint string = useFoundry ? 'https://${foundryName}.openai.azure.com/' : ''
output assistantDeployment string = assistantDefault.id
output embeddingDeployment string = embeddingModelName
output keyVaultName string = keyVault.name
output openAIKeySecretName string = useFoundry ? '' : openAIKeySecretName
output finnhubKeySecretName string = finnhubKeySecretName
output feedbackIntakeSaltSecretName string = feedbackIntakeSaltSecretName
output searchEndpoint string = 'https://${search.name}.search.windows.net'
