# Octopus "Notes Worker" smoke test (Azure Script step, runs after worker-deploy-step.ps1; az CLI logged in).
# Sends one real message to the environment's Azure Service Bus queue, then waits for the worker to store it in its
# own database. Proves the whole path: queue -> KEDA scale-up from zero -> worker pulls the image -> migrates its DB
# -> receives -> writes the row.
# Sending uses the queue's send-only SAS rule 'smoke-send' (fetched through the control plane, so octopus-deployer
# needs no Service Bus data-plane role). The database is read with octopus-deployer's Entra token, the same way
# worker-runbook-provision.ps1 creates the user. No key or token is ever written to the log.
# Must run on both Windows PowerShell 5.1 and pwsh 7.
$ErrorActionPreference = 'Stop'   # Doesn't stop on native commands: every az call checks $LASTEXITCODE.

$resourceGroup = 'rg-octopus-demo'
$sqlServer     = 'sql-braxtonvogel'
$sqlFqdn       = "$sqlServer.database.windows.net"
$queueName     = 'notes-events'
$timeoutMin    = 8   # KEDA polls every 30 s; a paused serverless DB can take a minute to resume before Migrate() finishes

function Get-SafeEnvName([string]$name) {
    $s = ($name.ToLowerInvariant() -replace '[^a-z0-9-]', '-' -replace '-{2,}', '-').Trim('-')
    if ($s.Length -gt 22) { $s = $s.Substring(0, 22).TrimEnd('-') }
    return $s
}
function Assert-Az([string]$what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (az exit $LASTEXITCODE)." } }

# Shared Access Signature for one Service Bus entity: HMAC-SHA256 over "<url-encoded uri>\n<expiry>".
function New-SasToken([string]$resourceUri, [string]$keyName, [string]$key, [int]$ttlSeconds = 300) {
    $encoded = [Uri]::EscapeDataString($resourceUri.ToLowerInvariant())
    $expiry  = [DateTimeOffset]::UtcNow.AddSeconds($ttlSeconds).ToUnixTimeSeconds()
    $hmac    = [System.Security.Cryptography.HMACSHA256]::new([Text.Encoding]::UTF8.GetBytes($key))
    try { $sig = [Convert]::ToBase64String($hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes("$encoded`n$expiry"))) } finally { $hmac.Dispose() }
    return "SharedAccessSignature sr=$encoded&sig=$([Uri]::EscapeDataString($sig))&se=$expiry&skn=$keyName"
}

$envName = Get-SafeEnvName $OctopusParameters['Octopus.Environment.Name']
if ($envName -notmatch '^pr-[a-z0-9-]*[a-z0-9]$') {
    throw "Environment '$($OctopusParameters['Octopus.Environment.Name'])' isn't a PR environment (pr-N); the worker smoke test only supports PR environments so far."
}
$appName = "notes-wkr-$envName"
$dbName  = "notes-worker-$envName"
$sbName  = "sb-braxtonvogel-$envName"
Write-Host "Smoke test for ${envName}: queue $sbName/$queueName -> worker $appName -> database $dbName"

# 1) Send one message over the Service Bus REST API.
$keys = az servicebus queue authorization-rule keys list --name smoke-send --queue-name $queueName --namespace-name $sbName `
    --resource-group $resourceGroup --output json --only-show-errors | ConvertFrom-Json
Assert-Az 'az servicebus queue authorization-rule keys list (smoke-send)'
if (-not $keys.primaryKey) { throw 'No primary key returned for SAS rule smoke-send.' }

$messageId = "smoke-$([guid]::NewGuid().ToString('N'))"
$queueUri  = "https://$sbName.servicebus.windows.net/$queueName"
$headers   = @{
    Authorization    = (New-SasToken $queueUri 'smoke-send' $keys.primaryKey)
    BrokerProperties = (@{ MessageId = $messageId } | ConvertTo-Json -Compress)
}
$keys = $null
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12   # Windows PowerShell 5.1 defaults to older TLS
try {
    $response = Invoke-WebRequest -Method Post -Uri "$queueUri/messages" -Headers $headers -ContentType 'text/plain' `
        -Body "smoke test from $envName at $([DateTime]::UtcNow.ToString('o'))" -UseBasicParsing
} catch {
    throw "Sending the test message to $queueUri failed: $($_.Exception.Message)"
}
$headers = $null
if ([int]$response.StatusCode -ne 201) { throw "Service Bus returned HTTP $($response.StatusCode) for the test message (expected 201)." }
Write-Host "Sent test message $messageId to $queueName."

# 2) Wait for the worker to store it. The table doesn't exist until the worker's first start has run its migration,
#    so "not yet" covers a connection failure, a missing table and a missing row alike.
$token = az account get-access-token --resource https://database.windows.net/ --query accessToken --output tsv --only-show-errors
Assert-Az 'az account get-access-token'
if ([string]::IsNullOrWhiteSpace($token)) { throw 'Empty Entra token for Azure SQL.' }
$sqlType = 'System.Data.SqlClient.SqlConnection' -as [type]
if (-not $sqlType) { $sqlType = 'Microsoft.Data.SqlClient.SqlConnection' -as [type] }
if (-not $sqlType) { throw 'No SqlClient available on this worker (need System.Data.SqlClient or Microsoft.Data.SqlClient).' }

function Test-RowStored {
    $conn = $sqlType::new("Server=tcp:$sqlFqdn,1433;Database=$dbName;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;")
    $conn.AccessToken = $token
    try {
        $conn.Open()
        $cmd = $conn.CreateCommand()
        $cmd.CommandText = 'SELECT COUNT(*) FROM dbo.ProcessedMessages WHERE MessageId = @id'
        $p = $cmd.CreateParameter(); $p.ParameterName = '@id'; $p.Value = $messageId
        [void]$cmd.Parameters.Add($p)
        return ([int]$cmd.ExecuteScalar()) -ge 1
    } catch {
        return $false
    } finally {
        $conn.Dispose()
    }
}

$deadline = (Get-Date).AddMinutes($timeoutMin)
$stored = $false
while ((Get-Date) -lt $deadline) {
    if (Test-RowStored) { $stored = $true; break }
    Write-Host "Not stored yet; waiting 15 s (worker scales up from zero when the queue has a message)..."
    Start-Sleep -Seconds 15
}
$token = $null

if (-not $stored) {
    # Say where the message ended up, without any secret.
    $counts = az servicebus queue show --name $queueName --namespace-name $sbName --resource-group $resourceGroup `
        --query countDetails --output json --only-show-errors
    Write-Host "Queue counts: $counts"
    Write-Host "(activeMessageCount > 0: the worker never picked it up, so check the Container App's scale rule and system logs. deadLetterMessageCount > 0: the worker rejected it or failed 5 times, so check its console logs.)"
    throw "The worker did not store message $messageId within $timeoutMin minutes."
}
Write-Host "Smoke test passed: the worker received $messageId from Azure Service Bus and stored it in $dbName."
