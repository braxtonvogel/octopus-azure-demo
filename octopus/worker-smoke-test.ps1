# Octopus "Notes Worker" smoke test (Azure Script step, runs after worker-deploy-step.ps1; az CLI logged in).
# End to end over the real Azure Service Bus queue:
#   1. waits for the Notes App's own PR Container App (notes-app-<env>, deployed by the Notes App project);
#   2. wires it to the queue if that hasn't happened yet: secret sb-conn plus env vars ConnectionStrings__ServiceBus and
#      ServiceBus__QueueName (the Notes App scripts are untouched, so Dev, Staging and Production stay as they are;
#      later Notes App deploys use --set-env-vars, which merges, so the wiring survives them);
#   3. saves a note through the real Notes page (antiforgery token and cookie, like a browser);
#   4. waits until the worker's own database holds that note with its saga completed:
#      app outbox -> Service Bus -> KEDA scales the worker up from zero -> handler -> saga.
# The database is read with octopus-deployer's Entra token, the same way worker-runbook-provision.ps1 creates the user.
# No key, token or connection string is written to the log.
# Must run on both Windows PowerShell 5.1 and pwsh 7.
$ErrorActionPreference = 'Stop'   # Doesn't stop on native commands: every az call checks $LASTEXITCODE.

$resourceGroup = 'rg-octopus-demo'
$sqlServer     = 'sql-braxtonvogel'
$sqlFqdn       = "$sqlServer.database.windows.net"
$queueName     = 'note-created'
$appWaitMin    = 10   # the Notes App's own release may still be deploying
$flowWaitMin   = 12   # worker scale-up from zero, image pull, schema creation, a paused serverless DB resuming

function Get-SafeEnvName([string]$name) {
    $s = ($name.ToLowerInvariant() -replace '[^a-z0-9-]', '-' -replace '-{2,}', '-').Trim('-')
    if ($s.Length -gt 22) { $s = $s.Substring(0, 22).TrimEnd('-') }
    return $s
}
function Assert-Az([string]$what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (az exit $LASTEXITCODE)." } }

$envName = Get-SafeEnvName $OctopusParameters['Octopus.Environment.Name']
if ($envName -notmatch '^pr-[a-z0-9-]*[a-z0-9]$') {
    throw "Environment '$($OctopusParameters['Octopus.Environment.Name'])' isn't a PR environment (pr-N); the worker smoke test only supports PR environments so far."
}
$notesApp = "notes-app-$envName"
$worker   = "notes-wkr-$envName"
$dbName   = "notes-worker-$envName"
$sbName   = "sb-braxtonvogel-$envName"
Write-Host "Smoke test for ${envName}: Notes App $notesApp -> queue $sbName/$queueName -> worker $worker -> database $dbName"

# Returns the app's revision state, or $null if the app doesn't exist yet.
function Get-AppState([string]$name) {
    $found = az containerapp list --resource-group $resourceGroup --query "[?name=='$name'].name" --output tsv --only-show-errors
    Assert-Az 'az containerapp list'
    if (-not $found) { return $null }
    $json = az containerapp show --name $name --resource-group $resourceGroup `
        --query "{latest:properties.latestRevisionName, ready:properties.latestReadyRevisionName, fqdn:properties.configuration.ingress.fqdn, env:properties.template.containers[0].env[].name}" `
        --output json --only-show-errors
    Assert-Az 'az containerapp show'
    return ($json | ConvertFrom-Json)
}
function Wait-AppReady([string]$name, [int]$minutes) {
    $deadline = (Get-Date).AddMinutes($minutes)
    do {
        $st = Get-AppState $name
        if ($st -and $st.latest -and $st.latest -eq $st.ready -and $st.fqdn) { return $st }
        $have = if ($st) { "revision $($st.latest), ready: $($st.ready)" } else { 'not created yet' }
        Write-Host "Waiting for $name ($have)..."
        Start-Sleep -Seconds 15
    } while ((Get-Date) -lt $deadline)
    throw "$name did not become ready within $minutes minutes."
}

# 1) The Notes App's PR environment.
$app = Wait-AppReady $notesApp $appWaitMin

# 2) Wire it to the queue. The secret is refreshed every run (cheap); a new revision is rolled only if the env vars are missing.
$sbConn = az servicebus namespace authorization-rule keys list --name wolverine --namespace-name $sbName `
    --resource-group $resourceGroup --query primaryConnectionString --output tsv --only-show-errors
Assert-Az 'az servicebus namespace authorization-rule keys list (wolverine)'
if ([string]::IsNullOrWhiteSpace($sbConn)) { throw 'Empty connection string for SAS rule wolverine.' }
az containerapp secret set --name $notesApp --resource-group $resourceGroup --secrets "sb-conn=$sbConn" --output none --only-show-errors
Assert-Az 'az containerapp secret set'
$sbConn = $null
if (@($app.env) -notcontains 'ConnectionStrings__ServiceBus') {
    Write-Host "Wiring $notesApp to the queue (new revision)."
    az containerapp update --name $notesApp --resource-group $resourceGroup `
        --set-env-vars "ConnectionStrings__ServiceBus=secretref:sb-conn" "ServiceBus__QueueName=$queueName" --output none --only-show-errors
    Assert-Az 'az containerapp update (wire Service Bus)'
    Start-Sleep -Seconds 20
    $app = Wait-AppReady $notesApp $appWaitMin
} else {
    Write-Host "$notesApp is already wired to the queue."
}

# 3) Save a note through the real page, like a browser: GET for the antiforgery token and cookie, then POST both back.
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12   # Windows PowerShell 5.1 defaults to older TLS
$noteText = "smoke $envName $([guid]::NewGuid().ToString('N'))"
$url = "https://$($app.fqdn)/"
$web = $null
$token = $null
for ($try = 1; $try -le 5 -and -not $token; $try++) {
    try {
        # The app scales to zero: the first request can take a while.
        $page = Invoke-WebRequest -Uri $url -Method Get -SessionVariable web -UseBasicParsing -TimeoutSec 120
        $m = [regex]::Match($page.Content, '<input[^>]*name="__RequestVerificationToken"[^>]*value="([^"]+)"')
        if ($m.Success) { $token = $m.Groups[1].Value }
    } catch {
        Write-Host "GET $url failed (attempt $try): $($_.Exception.Message)"
    }
    if (-not $token) { Start-Sleep -Seconds 15 }
}
if (-not $token) { throw "Couldn't read the Notes page or its antiforgery token at $url." }
try {
    $post = Invoke-WebRequest -Uri $url -Method Post -WebSession $web -UseBasicParsing -TimeoutSec 120 `
        -Body @{ NewText = $noteText; __RequestVerificationToken = $token }
} catch {
    throw "Saving the test note failed: $($_.Exception.Message)"
}
$token = $null
if ($post.Content -notmatch [regex]::Escape($noteText)) {
    throw 'The note was posted but does not appear on the Notes page; the app did not save it.'
}
Write-Host "Saved test note '$noteText' through the Notes App."

# 4) Wait for the worker's own database to hold it with its saga completed.
$entra = az account get-access-token --resource https://database.windows.net/ --query accessToken --output tsv --only-show-errors
Assert-Az 'az account get-access-token'
if ([string]::IsNullOrWhiteSpace($entra)) { throw 'Empty Entra token for Azure SQL.' }
$sqlType = 'System.Data.SqlClient.SqlConnection' -as [type]
if (-not $sqlType) { $sqlType = 'Microsoft.Data.SqlClient.SqlConnection' -as [type] }
if (-not $sqlType) { throw 'No SqlClient available on this worker (need System.Data.SqlClient or Microsoft.Data.SqlClient).' }

# 0 = no row, 1 = row stored, saga still running, 2 = row stored and saga completed. Any error means "not yet":
# the tables don't exist until the worker's first start has created them.
function Get-NoteState {
    $conn = $sqlType::new("Server=tcp:$sqlFqdn,1433;Database=$dbName;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;")
    $conn.AccessToken = $entra
    try {
        $conn.Open()
        $cmd = $conn.CreateCommand()
        $cmd.CommandText = 'SELECT TOP 1 CASE WHEN SagaCompletedUtc IS NULL THEN 1 ELSE 2 END FROM dbo.ProcessedNotes WHERE Text = @t'
        $p = $cmd.CreateParameter(); $p.ParameterName = '@t'; $p.Value = $noteText
        [void]$cmd.Parameters.Add($p)
        $v = $cmd.ExecuteScalar()
        if ($null -eq $v) { return 0 } else { return [int]$v }
    } catch {
        return 0
    } finally {
        $conn.Dispose()
    }
}

$deadline = (Get-Date).AddMinutes($flowWaitMin)
$state = 0
while ((Get-Date) -lt $deadline) {
    $state = Get-NoteState
    if ($state -eq 2) { break }
    $what = if ($state -eq 1) { 'stored, saga still running' } else { 'not stored yet; the worker scales up from zero when the queue has a message' }
    Write-Host "Note $what; waiting 15 s..."
    Start-Sleep -Seconds 15
}
$entra = $null

if ($state -ne 2) {
    # Say where things stand, without any secret.
    $counts = az servicebus queue show --name $queueName --namespace-name $sbName --resource-group $resourceGroup `
        --query countDetails --output json --only-show-errors
    Write-Host "Queue counts: $counts"
    Write-Host "(activeMessageCount > 0: the worker never picked it up, so check the scale rule and the worker's system logs. deadLetterMessageCount > 0: the worker failed on it, so check its console logs: az containerapp logs show --name $worker --resource-group $resourceGroup. All zero: the app never published it, so check $notesApp's logs for Wolverine outbox or Service Bus errors.)"
    throw "The worker did not finish processing the test note within $flowWaitMin minutes (last state: $state)."
}
Write-Host "Smoke test passed: a note saved in $notesApp reached the worker through Azure Service Bus and its saga completed in $dbName."
