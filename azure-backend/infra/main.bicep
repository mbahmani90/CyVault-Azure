// Entry point for `azd up`: creates the resource group and everything in it.
targetScope = 'subscription'

@minLength(1)
@maxLength(32)
@description('azd environment name, e.g. "dev". Used in resource names.')
param environmentName string

@minLength(1)
@description('Azure region for all resources.')
param location string

@description('Object ID of the developer running azd. Gets blob access to the avatars container for local runs against Azure. Empty to skip.')
param principalId string = ''

@description('Entra External ID sign-in host, e.g. https://cyvault.ciamlogin.com/')
param entraInstance string

@description('Entra External ID tenant ID (GUID).')
param entraTenantId string

@description('Client ID of the "CyVault API" app registration in the External ID tenant.')
param entraApiClientId string

@description('Google Cloud project that sends pushes (Firebase Cloud Messaging). Empty to send none.')
param googleProjectId string = ''

@description('Number of that Google project, for its workload identity pool.')
param googleProjectNumber string = ''

@allowed(['foundry', 'openai'])
@description('Where the assistant\'s models run. "openai" is a stopgap while Foundry can\'t be created; set ASSISTANT_PROVIDER per azd environment.')
param assistantProvider string = 'foundry'

@description('Creates the Python agents\' Function App (src/CyVault.Agents). Debug environment only; set DEPLOY_PYTHON_AGENT per azd environment.')
param deployPythonAgent bool = false

@allowed(['csharp', 'python'])
@description('Which stock agent the assistant asks. "python" needs deployPythonAgent; set STOCK_AGENT_RUNTIME per azd environment.')
param stockAgentRuntime string = 'csharp'

@allowed(['csharp', 'python'])
@description('Which accounts agent the assistant asks. "python" needs deployPythonAgent and lets the Python app read every user\'s balances. Debug environment only; set ACCOUNTS_AGENT_RUNTIME per azd environment.')
param accountsAgentRuntime string = 'csharp'

@description('Client ID of the Python app\'s registration, saved by infra/entra/Set-PythonAgentApp.ps1. Needed with deployPythonAgent.')
param pythonAgentClientId string = ''

var tags = { 'azd-env-name': environmentName }

resource rg 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-cyvault-${environmentName}'
  location: location
  tags: tags
}

module resources 'resources.bicep' = {
  name: 'resources'
  scope: rg
  params: {
    environmentName: environmentName
    location: location
    tags: tags
    principalId: principalId
    entraInstance: entraInstance
    entraTenantId: entraTenantId
    entraApiClientId: entraApiClientId
    googleProjectId: googleProjectId
    googleProjectNumber: googleProjectNumber
    assistantProvider: assistantProvider
    deployPythonAgent: deployPythonAgent
    stockAgentRuntime: stockAgentRuntime
    accountsAgentRuntime: accountsAgentRuntime
    pythonAgentClientId: pythonAgentClientId
  }
}

output AZURE_RESOURCE_GROUP string = rg.name
output AZURE_FUNCTION_APP_NAME string = resources.outputs.functionAppName
output API_BASE_URL string = resources.outputs.apiBaseUrl
output AVATAR_STORAGE_BLOB_URI string = resources.outputs.avatarBlobServiceUri
output FUNCTION_PRINCIPAL_ID string = resources.outputs.functionPrincipalId
output ASSISTANT_PROVIDER string = resources.outputs.assistantProvider
output ASSISTANT_ENDPOINT string = resources.outputs.assistantEndpoint
output ASSISTANT_DEPLOYMENT string = resources.outputs.assistantDeployment
output EMBEDDING_DEPLOYMENT string = resources.outputs.embeddingDeployment
output SEARCH_ENDPOINT string = resources.outputs.searchEndpoint
output KEY_VAULT_NAME string = resources.outputs.keyVaultName
output OPENAI_KEY_SECRET_NAME string = resources.outputs.openAIKeySecretName
output FINNHUB_KEY_SECRET_NAME string = resources.outputs.finnhubKeySecretName
output FEEDBACK_INTAKE_SALT_SECRET_NAME string = resources.outputs.feedbackIntakeSaltSecretName
output PYTHON_AGENT_APP_NAME string = resources.outputs.pythonAgentAppName
output PYTHON_AGENT_URL string = resources.outputs.pythonAgentUrl
output AZURE_TENANT_ID string = tenant().tenantId
