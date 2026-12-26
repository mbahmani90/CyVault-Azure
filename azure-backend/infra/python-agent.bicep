// The Python agents (src/CyVault.Agents): their own Flex Consumption Function App, created only when
// DEPLOY_PYTHON_AGENT is true. Only the .NET app may call it. Its identity can read the two stock
// tables and use the model. Only with ACCOUNTS_AGENT_RUNTIME=python can it also read users' data: the
// balances table and the search service, never write. Going back to csharp doesn't remove those two
// roles from Azure: see "Turn the Python accounts agent off" in the backend's README.

param location string
param tags object
param token string

@description('Client ID of the "CyVault Python Agent" app registration in the subscription\'s tenant (infra/entra/Set-PythonAgentApp.ps1).')
param clientId string
@description('Object ID of the .NET Function App\'s Managed Identity: the only caller let in.')
param allowedCallerId string

param appInsightsName string
param stockStorageName string
param stockDailyTableName string
param stockNewsTableName string

@description('True when this app is the accounts agent: it then gets balanceSettings and may read the balances.')
param answersAccounts bool
@description('The .NET app\'s settings for the balances table, the search index and the embedding model; empty when answersAccounts is false.')
param balanceSettings object
@description('The balances table, in the same storage account as the stock tables.')
param balanceTableName string
param searchName string

@description('The .NET app\'s model settings, so both agents use the same provider and default model.')
param assistantSettings object
@description('The Foundry resource with the models; empty when the OpenAI API is used.')
param foundryName string
param keyVaultName string
@description('The OpenAI key\'s secret; empty when Foundry is used.')
param openAIKeySecretName string

var deploymentContainerName = 'app-package'

// Built-in role definition IDs
var roles = {
  storageBlobDataOwner: 'b7e6dc6d-f1e8-4753-8033-0f276bb0955b'
  storageTableDataContributor: '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3'
  storageTableDataReader: '76199698-9eea-4c19-bc75-cec21354c6b6'
  searchIndexDataReader: '1407120a-92aa-4202-b7e9-c0e197c71c8f'
  keyVaultSecretsUser: '4633458b-17de-408a-b874-0445c86b69e6'
  cognitiveServicesOpenAIUser: '5e0bd9bd-7b93-4f28-af87-19fc36ad61bd'
}

// ---------- What already exists ----------

resource appInsights 'Microsoft.Insights/components@2020-02-02' existing = {
  name: appInsightsName
}

resource stockStorage 'Microsoft.Storage/storageAccounts@2023-05-01' existing = {
  name: stockStorageName

  resource tableService 'tableServices' existing = {
    name: 'default'

    resource stockDaily 'tables' existing = {
      name: stockDailyTableName
    }

    resource stockNews 'tables' existing = {
      name: stockNewsTableName
    }

    resource balances 'tables' existing = {
      name: balanceTableName
    }
  }
}

resource search 'Microsoft.Search/searchServices@2025-05-01' existing = {
  name: searchName
}

resource foundry 'Microsoft.CognitiveServices/accounts@2025-06-01' existing = if (!empty(foundryName)) {
  name: foundryName
}

resource keyVault 'Microsoft.KeyVault/vaults@2023-07-01' existing = {
  name: keyVaultName

  resource openAIKey 'secrets' existing = if (!empty(openAIKeySecretName)) {
    name: openAIKeySecretName
  }
}

// ---------- Function App ----------

// Its own runtime storage, not the .NET app's: the host needs to write to the whole account, and the
// .NET app's holds that app's code and keys. Whoever can change those can reach the users' data.
resource runtimeStorage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'stcyvpy${token}'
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

// A Flex Consumption plan holds one app only, so this app needs its own.
resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: 'plan-cyvault-agents-${token}'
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

resource pythonApp 'Microsoft.Web/sites@2024-04-01' = {
  name: 'func-cyvault-agents-${token}'
  location: location
  tags: union(tags, { 'azd-service-name': 'agents' })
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
        // Low, to cap the cost: at most 5 x 10 questions at the same time.
        maximumInstanceCount: 5
        instanceMemoryMB: 2048
        // A question is mostly waiting for the model, so one instance can answer several. For Python
        // the default is 1.
        triggers: {
          http: { perInstanceConcurrency: 10 }
        }
      }
      runtime: {
        name: 'python'
        version: '3.11'
      }
    }
  }

  resource settings 'config' = {
    name: 'appsettings'
    properties: union(assistantSettings, balanceSettings, {
      // Identity-based connection to the runtime storage: no connection string or key.
      AzureWebJobsStorage__accountName: runtimeStorage.name
      APPLICATIONINSIGHTS_CONNECTION_STRING: appInsights.properties.ConnectionString
      StockStorage__TableServiceUri: stockStorage.properties.primaryEndpoints.table
      StockStorage__DailyTableName: stockDailyTableName
      StockStorage__NewsTableName: stockNewsTableName
      // The code checks the caller too, after the sign-in below (function_app.py). Always set: despite
      // its name it guards both endpoints, stock and accounts.
      StockAgent__AllowedCallerId: allowedCallerId
    })
    dependsOn: [
      runtimeBlobOwner
      runtimeTableContributor
      openAIKeyReader
      balancesReader
      searchReader
    ]
  }

  // App Service Authentication: Azure checks the Entra token before the request reaches our code.
  // 401 without a valid token, 403 when it belongs to anyone but the .NET app's Managed Identity.
  resource auth 'config' = {
    name: 'authsettingsV2'
    properties: {
      platform: {
        enabled: true
        runtimeVersion: '~1'
      }
      globalValidation: {
        requireAuthentication: true
        unauthenticatedClientAction: 'Return401'
      }
      httpSettings: {
        requireHttps: true
      }
      identityProviders: {
        azureActiveDirectory: {
          enabled: true
          registration: {
            // The subscription's tenant, where Managed Identities live, not the users' External ID
            // tenant. "/v2.0" goes with requestedAccessTokenVersion 2 of the registration.
            openIdIssuer: '${environment().authentication.loginEndpoint}${subscription().tenantId}/v2.0'
            clientId: clientId
          }
          validation: {
            // In a v2 token the audience is always the client ID, also when api://<client ID> was asked for.
            allowedAudiences: [clientId]
            defaultAuthorizationPolicy: {
              // Compared with the token's oid.
              allowedPrincipals: {
                identities: [allowedCallerId]
              }
            }
          }
        }
      }
      login: {
        tokenStore: { enabled: false }
      }
    }
  }
}

// ---------- Role assignments (IAM) ----------

// The Functions host needs Blob Data Owner on its own runtime storage account; with the table role
// it can also save why a start-up failed.
resource runtimeBlobOwner 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(runtimeStorage.id, pythonApp.id, roles.storageBlobDataOwner)
  scope: runtimeStorage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageBlobDataOwner)
    principalId: pythonApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource runtimeTableContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(runtimeStorage.id, pythonApp.id, roles.storageTableDataContributor)
  scope: runtimeStorage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataContributor)
    principalId: pythonApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// The app may read the two stock tables. Without the roles below, nothing else in the account.
resource stockDailyReader 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(stockStorage::tableService::stockDaily.id, pythonApp.id, roles.storageTableDataReader)
  scope: stockStorage::tableService::stockDaily
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataReader)
    principalId: pythonApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource stockNewsReader 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(stockStorage::tableService::stockNews.id, pythonApp.id, roles.storageTableDataReader)
  scope: stockStorage::tableService::stockNews
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataReader)
    principalId: pythonApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// Only when this app is the accounts agent: it may read the balances table. That's one table, not the
// account, which also has the cards, phones and transfers. A role can't be limited to one user's rows,
// so the code does that.
resource balancesReader 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (answersAccounts) {
  name: guid(stockStorage::tableService::balances.id, pythonApp.id, roles.storageTableDataReader)
  scope: stockStorage::tableService::balances
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.storageTableDataReader)
    principalId: pythonApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// The same for searching the balances. The role is on the whole service, not on the balances index:
// Azure accepts an index as scope, but an index isn't an ARM resource type, so Bicep can't check it.
// Today it gives no more access, because balances is the only index. Before adding another one here,
// limit this role to the balances index.
resource searchReader 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (answersAccounts) {
  name: guid(search.id, pythonApp.id, roles.searchIndexDataReader)
  scope: search
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.searchIndexDataReader)
    principalId: pythonApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// On Foundry: the app may call the models.
resource foundryOpenAIUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(foundryName)) {
  name: guid(foundry.id, pythonApp.id, roles.cognitiveServicesOpenAIUser)
  scope: foundry
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.cognitiveServicesOpenAIUser)
    principalId: pythonApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// On the OpenAI API: the app may read the OpenAI key only, not the vault's other secrets.
resource openAIKeyReader 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(openAIKeySecretName)) {
  name: guid(keyVault::openAIKey.id, pythonApp.id, roles.keyVaultSecretsUser)
  scope: keyVault::openAIKey
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.keyVaultSecretsUser)
    principalId: pythonApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

output appName string = pythonApp.name
output url string = 'https://${pythonApp.properties.defaultHostName}'
output audience string = 'api://${clientId}'
