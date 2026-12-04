# Octopus runbook "Deprovision PR environment" for the project "Notes Worker" (Azure Script step, octopus-deployer
# account, az CLI logged in). Runs when an ephemeral environment such as pr-451 is deprovisioned.
# Deletes Service Bus namespace sb-braxtonvogel-<env> (which takes its queue and SAS rules with it), Container App
# notes-wkr-<env> and SQL DB notes-worker-<env>, in that order. Missing resources count as success.
$ErrorActionPreference = 'Stop'   # Doesn't stop on native commands: every az call checks $LASTEXITCODE.

$resourceGroup = 'rg-octopus-demo'
$sqlServer     = 'sql-braxtonvogel'

function Get-SafeEnvName([string]$name) {
    # Same rule as worker-runbook-provision.ps1: lowercase [a-z0-9-], no doubled/edge dashes, <= 22 chars.
    $s = ($name.ToLowerInvariant() -replace '[^a-z0-9-]', '-' -replace '-{2,}', '-').Trim('-')
    if ($s.Length -gt 22) { $s = $s.Substring(0, 22).TrimEnd('-') }
    return $s
}
function Assert-Az([string]$what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (az exit $LASTEXITCODE)." } }

$envName = Get-SafeEnvName $OctopusParameters['Octopus.Environment.Name']
$appName = "notes-wkr-$envName"
$dbName  = "notes-worker-$envName"
$sbName  = "sb-braxtonvogel-$envName"
# Safety guard: this runbook can only ever delete PR resources, never Dev/Staging/Prod.
if ($envName -notmatch '^pr-[a-z0-9-]*[a-z0-9]$' -or -not $appName.StartsWith('notes-wkr-pr-') -or
    -not $dbName.StartsWith('notes-worker-pr-') -or -not $sbName.StartsWith('sb-braxtonvogel-pr-')) {
    throw "Refusing to deprovision '$($OctopusParameters['Octopus.Environment.Name'])': only pr-N environments (notes-wkr-pr-*, notes-worker-pr-*, sb-braxtonvogel-pr-*) can be deleted."
}
Write-Host "Deprovisioning $envName -> worker $appName, DB $dbName, Service Bus $sbName ($resourceGroup)"

# Order matters: the Service Bus namespace is the only resource that bills by the hour, so it goes first.
# Every step is best effort: a failure is recorded and the next resource is still deleted. The script fails once
# at the end if anything failed, so Octopus (and the workflow's retries) run it again. Re-running is safe.
$failures = New-Object System.Collections.ArrayList
function Invoke-Step([string]$what, [scriptblock]$body) {
    try { & $body }
    catch {
        [void]$failures.Add("$what : $($_.Exception.Message)")
        Write-Host "FAILED: $what ($($_.Exception.Message)). Carrying on with the other resources."
    }
}

Invoke-Step "Service Bus namespace $sbName" {
    $ns = az servicebus namespace list --resource-group $resourceGroup --query "[?name=='$sbName'].name" --output tsv --only-show-errors
    Assert-Az 'az servicebus namespace list'
    if ($ns) {
        az servicebus namespace delete --name $sbName --resource-group $resourceGroup --output none --only-show-errors
        Assert-Az 'az servicebus namespace delete'
        Write-Host "Deleted Service Bus namespace $sbName."
    } else {
        Write-Host "Service Bus namespace $sbName not found; nothing to delete."
    }
}

Invoke-Step "Container App $appName" {
    $app = az containerapp list --resource-group $resourceGroup --query "[?name=='$appName'].name" --output tsv --only-show-errors
    Assert-Az 'az containerapp list'
    if ($app) {
        az containerapp delete --name $appName --resource-group $resourceGroup --yes --output none --only-show-errors
        Assert-Az 'az containerapp delete'
        Write-Host "Deleted Container App $appName."
    } else {
        Write-Host "Container App $appName not found; nothing to delete."
    }
}

Invoke-Step "database $dbName" {
    $db = az sql db list --resource-group $resourceGroup --server $sqlServer --query "[?name=='$dbName'].name" --output tsv --only-show-errors
    Assert-Az 'az sql db list'
    if ($db) {
        az sql db delete --name $dbName --resource-group $resourceGroup --server $sqlServer --yes --output none --only-show-errors
        Assert-Az 'az sql db delete'
        Write-Host "Deleted database $dbName."
    } else {
        Write-Host "Database $dbName not found; nothing to delete."
    }
}

if ($failures.Count -gt 0) {
    throw "Deprovision of $envName is incomplete: $($failures -join '; ')"
}
Write-Host "Deprovisioned worker for $envName."
