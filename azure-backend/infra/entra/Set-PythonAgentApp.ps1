<#
.SYNOPSIS
Creates or updates the app registration that stands for the Python agents' app of one azd environment.

.DESCRIPTION
Run once per environment, before the `azd provision` that creates the Python app. Its only job is to
be the audience of the token the .NET Function App sends to the Python one: no secret, no permissions
and nothing to consent to. Its client ID is saved as PYTHON_AGENT_CLIENT_ID in the azd environment,
for Bicep. Running it again changes only what differs.

It works in the tenant of the environment's Azure subscription, where Managed Identities live and get
their tokens. That is NOT the environment's External ID tenant (ENTRA_TENANT_ID), which has the users.

Needs the Azure CLI signed in to that tenant, with an account that may register applications: any
member when the tenant allows it (the default), else the Application Developer role.
    az login --tenant <AZURE_TENANT_ID>

.EXAMPLE
./infra/entra/Set-PythonAgentApp.ps1 -EnvironmentName debug -WhatIf
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $EnvironmentName,
    # Report the changes without making them.
    [switch] $WhatIf
)

$ErrorActionPreference = 'Stop'
$graph = 'https://graph.microsoft.com/v1.0'

function Get-EnvironmentValue([string] $Name) {
    $value = azd env get-value $Name -e $EnvironmentName 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $value) { throw "$Name isn't set in azd environment '$EnvironmentName'." }
    return $value
}

$subscriptionId = Get-EnvironmentValue 'AZURE_SUBSCRIPTION_ID'
$tenantId = az account show --subscription $subscriptionId --query tenantId -o tsv
if ($LASTEXITCODE -ne 0 -or -not $tenantId) {
    throw "The Azure CLI doesn't know subscription $subscriptionId. Run: az login --tenant <its tenant ID>"
}
if ($tenantId -eq (Get-EnvironmentValue 'ENTRA_TENANT_ID')) {
    throw "Tenant $tenantId is the users' External ID tenant; Managed Identities can't get a token there."
}
$token = az account get-access-token --tenant $tenantId --resource https://graph.microsoft.com --query accessToken -o tsv
if ($LASTEXITCODE -ne 0 -or -not $token) {
    throw "Can't get a Microsoft Graph token for tenant $tenantId. Run: az login --tenant $tenantId"
}

function Invoke-Graph([string] $Method, [string] $Path, $Body) {
    $request = @{
        Method      = $Method
        Uri         = "$graph/$Path"
        Headers     = @{ Authorization = "Bearer $token" }
        ContentType = 'application/json'
    }
    if ($Body) { $request.Body = $Body | ConvertTo-Json -Depth 5 }
    # A new app takes a few seconds to reach every replica; until then it "does not exist".
    for ($attempt = 1; ; $attempt++) {
        try {
            return Invoke-RestMethod @request
        } catch {
            $message = "$($_.ErrorDetails.Message) $($_.Exception.Message)"
            if ($attempt -ge 6 -or $message -notmatch 'does not exist|not found|NotFound') { throw }
            Start-Sleep -Seconds (5 * $attempt)
        }
    }
}

# Writes go through here, so -WhatIf reports them instead.
function Invoke-Change([string] $Description, [string] $Method, [string] $Path, $Body) {
    if ($WhatIf) {
        Write-Host "  [what-if] $Description"
        return $null
    }
    Write-Host "  $Description"
    return Invoke-Graph $Method $Path $Body
}

$name = "CyVault Python Agent ($EnvironmentName)"
Write-Host "App registration '$name' in tenant $tenantId$(if ($WhatIf) { ' (what-if)' })"

$found = @((Invoke-Graph GET "applications?`$filter=displayName eq '$name'").value)
if ($found.Count -gt 1) { throw "Tenant $tenantId has $($found.Count) apps named '$name'; delete the ones you don't use." }
$app = if ($found.Count -eq 1) { $found[0] } else {
    Invoke-Change 'Create it' POST 'applications' @{ displayName = $name; signInAudience = 'AzureADMyOrg' }
}
if (-not $app) {
    Write-Host '  [what-if] Set its identifier URI and token version, and create its service principal'
    return
}

# Version 2 tokens go with the "/v2.0" issuer and the client ID as audience in python-agent.bicep.
$identifierUri = "api://$($app.appId)"
if (@($app.identifierUris) -notcontains $identifierUri -or $app.api.requestedAccessTokenVersion -ne 2) {
    Invoke-Change "Set the identifier URI $identifierUri and version 2 tokens" PATCH "applications/$($app.id)" @{
        identifierUris = @($identifierUri)
        api            = @{ requestedAccessTokenVersion = 2 }
    } | Out-Null
}

# Entra only gives out tokens for an app that has a service principal in the tenant.
if (@((Invoke-Graph GET "servicePrincipals?`$filter=appId eq '$($app.appId)'").value).Count -eq 0) {
    Invoke-Change 'Create its service principal' POST 'servicePrincipals' @{ appId = $app.appId } | Out-Null
}

if (-not $WhatIf) {
    azd env set PYTHON_AGENT_CLIENT_ID $app.appId -e $EnvironmentName | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Couldn't save PYTHON_AGENT_CLIENT_ID in azd environment '$EnvironmentName'." }
    Write-Host "Saved PYTHON_AGENT_CLIENT_ID=$($app.appId) to azd environment '$EnvironmentName'"
}
