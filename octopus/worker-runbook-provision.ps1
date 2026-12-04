# Octopus runbook "Provision PR environment" for the project "Notes Worker" (Azure Script step, octopus-deployer
# account, az CLI logged in). Runs automatically before the first deployment to an ephemeral environment such as pr-451.
# Creates, next to the Notes App's own pr-<N> resources, what DemoApp.Worker (Wolverine) needs:
#   - Service Bus namespace sb-braxtonvogel-<env> (Standard) with queue note-created. The app publishes NoteCreated to
#     this queue and the worker listens on it. Queues are never auto-provisioned by the app or the worker, so it must exist.
#   - one namespace-level SAS rule "wolverine" (Manage, Listen, Send), shared by the app, the worker and the KEDA scale
#     rule. Wolverine's Azure Service Bus transport and KEDA's connection-string scaler both want Manage, and the namespace
#     is throwaway (deleted with the PR environment). Narrow it once real Azure confirms what is actually needed.
#   - free-tier SQL DB notes-worker-<env> and contained user worker_pr (random password). The worker has no migrations:
#     Worker__EnsureCreated=true makes its first start create the schema; Wolverine creates its own "wolverine" schema.
#   - Container App notes-wkr-<env> (no ingress, scales 0 -> 1 on queue length) on a placeholder image. The project's
#     deploy step then rolls in the worker image, and worker-smoke-test.ps1 wires the Notes App to the queue.
# "notes-wkr-" (not "notes-worker-") so the app name stays within ACA's 32-character limit with a 22-character env name.
# Needs: Microsoft.ServiceBus registered on the subscription (one-time), plus the same SQL setup as
# runbook-provision.ps1 (octopus-deployer as the SQL server's Microsoft Entra admin, "Allow Azure services" firewall rule).
# Secrets passed on az command lines are visible in the worker's process list; acceptable on a throwaway dynamic
# worker. Passwords, keys and connection strings are never written to the log.
$ErrorActionPreference = 'Stop'   # Doesn't stop on native commands: every az call checks $LASTEXITCODE.

$resourceGroup = 'rg-octopus-demo'
$sqlServer     = 'sql-braxtonvogel'
$sqlFqdn       = "$sqlServer.database.windows.net"
$managedEnv    = 'env-octopus-demo'
$dbUser        = 'worker_pr'
$queueName     = 'note-created'   # the name DemoApp and DemoApp.Worker default to (ServiceBus:QueueName)
$sbSku         = 'Standard'       # about $10 a month while the namespace exists; 'Basic' is cheaper but untested with Wolverine
$maxPrWorkers  = 2
# Placeholder until the deploy step sets the worker image. With min replicas 0 it never actually starts.
$placeholder   = if ($OctopusParameters['PlaceholderImage']) { $OctopusParameters['PlaceholderImage'] } else { 'mcr.microsoft.com/dotnet/samples:aspnetapp' }

function Get-SafeEnvName([string]$name) {
    # Lowercase [a-z0-9-], no doubled/edge dashes, <= 22 chars (same rule as runbook-provision.ps1).
    $s = ($name.ToLowerInvariant() -replace '[^a-z0-9-]', '-' -replace '-{2,}', '-').Trim('-')
    if ($s.Length -gt 22) { $s = $s.Substring(0, 22).TrimEnd('-') }
    return $s
}
function Assert-Az([string]$what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (az exit $LASTEXITCODE)." } }

$envName = Get-SafeEnvName $OctopusParameters['Octopus.Environment.Name']
if ($envName -notmatch '^pr-[a-z0-9-]*[a-z0-9]$') {
    throw "Environment '$($OctopusParameters['Octopus.Environment.Name'])' isn't a PR environment (pr-N); refusing to provision."
}
$appName = "notes-wkr-$envName"
$dbName  = "notes-worker-$envName"
$sbName  = "sb-braxtonvogel-$envName"
foreach ($pair in @(@('WorkerAppName', $appName), @('WorkerDbName', $dbName), @('ServiceBusNamespace', $sbName), @('ResourceGroup', $resourceGroup))) {
    $v = $OctopusParameters[$pair[0]]
    if ($v -and $v -ne $pair[1]) { throw "Octopus variable $($pair[0]) is '$v' but this runbook targets '$($pair[1])'; fix the variable scoping." }
}
Write-Host "Provisioning $envName -> worker $appName, DB $dbName, Service Bus $sbName/$queueName ($resourceGroup)"

# 0) Microsoft.ServiceBus must be registered on the subscription (once). Registering needs rights this account may not have.
$sbProvider = az provider show --namespace Microsoft.ServiceBus --query registrationState --output tsv --only-show-errors
Assert-Az 'az provider show'
if ($sbProvider -ne 'Registered') {
    throw "Resource provider Microsoft.ServiceBus is '$sbProvider'. Register it once: az provider register --namespace Microsoft.ServiceBus"
}

# 1) Cap: at most 2 PR workers, not counting this env's own (so reruns are safe). It counts worker apps, not namespaces,
#    and two PRs provisioning at the same moment can both pass the check, so it is a guard rail, not a guarantee.
$prApps = @(az containerapp list --resource-group $resourceGroup --query "[?starts_with(name, 'notes-wkr-pr-')].name" --output tsv --only-show-errors)
Assert-Az 'az containerapp list'
$others = @($prApps | Where-Object { $_ -and $_.Trim() -ne $appName })
if ($others.Count -ge $maxPrWorkers) {
    throw "PR worker cap reached: $($others.Count) other PR workers exist ($($others -join ', ')). Close a PR or deprovision one first."
}
$appExists = @($prApps | Where-Object { $_ -and $_.Trim() -eq $appName }).Count -gt 0

# 2) Service Bus namespace, queue, and one SAS rule. Billed per hour while the namespace exists, so a PR environment
#    that lives a day costs well under a dollar; the 2-environment cap and the deprovision runbook help keep it bounded.
#    Namespace names are global across Azure: if create fails with a name conflict, someone else owns $sbName.
$nsFound = az servicebus namespace list --resource-group $resourceGroup --query "[?name=='$sbName'].name" --output tsv --only-show-errors
Assert-Az 'az servicebus namespace list'
if ($nsFound) {
    Write-Host "Service Bus namespace $sbName already exists; keeping it."
} else {
    $location = az group show --name $resourceGroup --query location --output tsv --only-show-errors
    Assert-Az 'az group show'
    az servicebus namespace create --name $sbName --resource-group $resourceGroup --location $location --sku $sbSku --output none --only-show-errors
    Assert-Az 'az servicebus namespace create'
    Write-Host "Created Service Bus namespace $sbName ($sbSku) in $location."
}
# Create is an upsert, so reruns are safe. 5 deliveries, then the message goes to the dead-letter queue.
az servicebus queue create --name $queueName --namespace-name $sbName --resource-group $resourceGroup `
    --max-delivery-count 5 --default-message-time-to-live P1D --output none --only-show-errors
Assert-Az 'az servicebus queue create'
az servicebus namespace authorization-rule create --name wolverine --namespace-name $sbName --resource-group $resourceGroup `
    --rights Manage Listen Send --output none --only-show-errors
Assert-Az 'az servicebus namespace authorization-rule create (wolverine)'
$sbConn = az servicebus namespace authorization-rule keys list --name wolverine --namespace-name $sbName `
    --resource-group $resourceGroup --query primaryConnectionString --output tsv --only-show-errors
Assert-Az 'az servicebus namespace authorization-rule keys list (wolverine)'
if ([string]::IsNullOrWhiteSpace($sbConn)) { throw 'Empty connection string for SAS rule wolverine.' }
Write-Host "Queue $queueName and SAS rule wolverine are ready."

# 3) Free-tier serverless DB (skip if it exists). Max vCores 1: the subscription's vCore quota is 10 in total
#    (see runbook-provision.ps1). Note: the free offer allows 10 databases per subscription; every PR env now uses 2.
$dbFound = az sql db list --resource-group $resourceGroup --server $sqlServer --query "[?name=='$dbName'].name" --output tsv --only-show-errors
Assert-Az 'az sql db list'
if ($dbFound) {
    Write-Host "Database $dbName already exists; keeping it."
} else {
    az sql db create --resource-group $resourceGroup --server $sqlServer --name $dbName `
        --edition GeneralPurpose --family Gen5 --capacity 1 --compute-model Serverless `
        --use-free-limit --free-limit-exhaustion-behavior AutoPause --output none --only-show-errors
    Assert-Az 'az sql db create'
    Write-Host "Created database $dbName (free offer, AutoPause)."
}

# 4) Contained user with a fresh random password, created over an Entra token (same approach as runbook-provision.ps1).
$alphabet = [char[]]'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
do {
    $chars = foreach ($i in 1..32) {
        $b = [byte[]]::new(1)
        do { $rng.GetBytes($b) } while ($b[0] -ge (256 - (256 % $alphabet.Length)))   # no modulo bias
        $alphabet[$b[0] % $alphabet.Length]
    }
    $password = -join $chars
} until ($password -cmatch '[A-Z]' -and $password -cmatch '[a-z]' -and $password -match '[0-9]')
$rng.Dispose()
# CREATE/ALTER USER can't take parameters, so the values are validated to a safe alphabet before use.
if ($password -notmatch '^[A-Za-z0-9]{32}$' -or $dbUser -notmatch '^[a-z_]+$' -or $dbName -notmatch '^[a-z0-9-]+$') {
    throw 'Generated SQL identifiers or password failed validation.'
}

$token = az account get-access-token --resource https://database.windows.net/ --query accessToken --output tsv --only-show-errors
Assert-Az 'az account get-access-token'
if ([string]::IsNullOrWhiteSpace($token)) { throw 'Empty Entra token for Azure SQL.' }

$sqlType = 'System.Data.SqlClient.SqlConnection' -as [type]
if (-not $sqlType) { $sqlType = 'Microsoft.Data.SqlClient.SqlConnection' -as [type] }
if (-not $sqlType) { throw 'No SqlClient available on this worker (need System.Data.SqlClient or Microsoft.Data.SqlClient).' }

$conn = $sqlType::new("Server=tcp:$sqlFqdn,1433;Database=$dbName;Encrypt=True;TrustServerCertificate=False;Connection Timeout=60;")
$conn.AccessToken = $token
try {
    # A new serverless DB can be resuming; retry the open a few times.
    for ($try = 1; ; $try++) {
        try { $conn.Open(); break } catch { if ($try -ge 5) { throw "Couldn't connect to $dbName as Entra admin: $($_.Exception.Message)" }; Start-Sleep -Seconds 15 }
    }
    # db_ddladmin: the worker creates its schema itself (Worker__EnsureCreated on first start) and Wolverine creates its own.
    $sql = @"
IF EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'$dbUser')
    ALTER USER [$dbUser] WITH PASSWORD = N'$password';
ELSE
    CREATE USER [$dbUser] WITH PASSWORD = N'$password';
IF IS_ROLEMEMBER(N'db_datareader', N'$dbUser') = 0 ALTER ROLE db_datareader ADD MEMBER [$dbUser];
IF IS_ROLEMEMBER(N'db_datawriter', N'$dbUser') = 0 ALTER ROLE db_datawriter ADD MEMBER [$dbUser];
IF IS_ROLEMEMBER(N'db_ddladmin',  N'$dbUser') = 0 ALTER ROLE db_ddladmin  ADD MEMBER [$dbUser];
"@
    $cmd = $conn.CreateCommand()
    $cmd.CommandText = $sql
    [void]$cmd.ExecuteNonQuery()
    Write-Host "Contained user $dbUser is set on $dbName (db_datareader, db_datawriter, db_ddladmin)."
} finally {
    $conn.Dispose()
    $token = $null; $sql = $null
}

$connString = "Server=tcp:$sqlFqdn,1433;Initial Catalog=$dbName;User ID=$dbUser;Password=$password;Encrypt=True;TrustServerCertificate=False;Connection Timeout=60;"
$secrets = @("db-conn=$connString", "sb-conn=$sbConn")

# 5) Container App. No ingress: the worker only reads from the queue. KEDA scales it 0 -> 1 when the queue has a message,
#    so the idle app costs nothing (the Service Bus namespace still bills by the hour until it is deleted). GHCR pulls need a public package, or registry creds (GhcrUsername + Sensitive GhcrToken).
if ($appExists) {
    Write-Host "Container App $appName already exists; refreshing its secrets."
    az containerapp secret set --name $appName --resource-group $resourceGroup --secrets @secrets --output none --only-show-errors
    Assert-Az 'az containerapp secret set'
    # Running replicas keep the old secrets until restarted. A worker scaled to zero has nothing to restart; its next
    # replica starts with the new secrets, so a failed restart is only a warning.
    $rev = az containerapp show --name $appName --resource-group $resourceGroup --query properties.latestRevisionName --output tsv --only-show-errors
    Assert-Az 'az containerapp show'
    if ($rev) {
        az containerapp revision restart --name $appName --resource-group $resourceGroup --revision $rev --output none --only-show-errors
        if ($LASTEXITCODE -ne 0) { Write-Warning "Revision restart failed (az exit $LASTEXITCODE); the worker is probably scaled to zero and will pick up the secrets when it starts." }
    }
} else {
    az containerapp create --name $appName --resource-group $resourceGroup --environment $managedEnv `
        --image $placeholder --cpu 0.25 --memory 0.5Gi --min-replicas 0 --max-replicas 1 `
        --secrets @secrets `
        --env-vars "ConnectionStrings__Worker=secretref:db-conn" "ConnectionStrings__ServiceBus=secretref:sb-conn" "ServiceBus__QueueName=$queueName" "Worker__EnsureCreated=true" `
        --scale-rule-name sb-queue --scale-rule-type azure-servicebus `
        --scale-rule-metadata "queueName=$queueName" "messageCount=1" `
        --scale-rule-auth "connection=sb-conn" `
        --output none --only-show-errors
    Assert-Az 'az containerapp create'
    Write-Host "Created Container App $appName on placeholder $placeholder (min 0, max 1, KEDA rule on $queueName)."
}
$connString = $null; $password = $null; $sbConn = $null; $secrets = $null

if ($OctopusParameters['GhcrUsername'] -and $OctopusParameters['GhcrToken']) {
    az containerapp registry set --name $appName --resource-group $resourceGroup --server ghcr.io `
        --username $OctopusParameters['GhcrUsername'] --password $OctopusParameters['GhcrToken'] --output none --only-show-errors
    Assert-Az 'az containerapp registry set'
}

Write-Host "Provisioned worker for $envName. Worker: $appName, queue: $sbName/$queueName, database: $dbName."
