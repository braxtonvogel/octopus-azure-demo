# Octopus "Notes Worker" Azure Script step (Azure account set on the step; runs with az CLI logged in).
# Rolls the pinned worker image onto the worker Container App. For now only PR environments are wired up:
# the app name comes from the environment name, exactly as worker-runbook-provision.ps1 derives it.
# The worker's secrets (db-conn, sb-conn, sb-scale-conn) were set by the provision runbook and live only in the
# Container App; this script never sees them. Nothing here needs a Sensitive variable.
# Caveat: with min replicas 0 a new revision starts no replica until a message arrives, so "revision ready" below
# only proves the revision was accepted. worker-smoke-test.ps1 (the next step) is what proves the image runs.
$ErrorActionPreference = 'Stop'

$resourceGroup = 'rg-octopus-demo'
# Version of the referenced package "worker-image" (GHCR Docker feed) chosen when the release was created.
$version       = $OctopusParameters['Octopus.Action.Package[worker-image].PackageVersion']

function Get-SafeEnvName([string]$name) {
    $s = ($name.ToLowerInvariant() -replace '[^a-z0-9-]', '-' -replace '-{2,}', '-').Trim('-')
    if ($s.Length -gt 22) { $s = $s.Substring(0, 22).TrimEnd('-') }
    return $s
}

if ([string]::IsNullOrWhiteSpace($version)) { throw "Missing value: worker-image version (check the package reference on this step)." }
$envName = Get-SafeEnvName $OctopusParameters['Octopus.Environment.Name']
if ($envName -notmatch '^pr-[a-z0-9-]*[a-z0-9]$') {
    throw "Environment '$($OctopusParameters['Octopus.Environment.Name'])' isn't a PR environment (pr-N); the worker is only wired up for PR environments so far."
}
$appName = "notes-wkr-$envName"
if (-not $appName.StartsWith('notes-wkr-pr-')) { throw "Refusing to deploy to '$appName'." }

# Main channel: only pinned 1.0.N builds from main. PR Environments channel: also 1.0.0-pr.<PR>.<run>.<attempt> images.
# Never 'latest'.
$channel     = $OctopusParameters['Octopus.Release.Channel.Name']
$isPrChannel = $channel -eq 'PR Environments'
if ($version -match '^1\.0\.\d+$') {
    # pinned main build: allowed in every channel
} elseif ($isPrChannel -and $version -match '^1\.0\.0-pr\.\d+\.\d+\.\d+$') {
    # PR image: allowed here, and only notes-wkr-pr-* apps get this far (checked above)
} else {
    throw "worker-image version '$version' isn't allowed in channel '$channel' (main: 1.0.N; PR Environments: 1.0.N or 1.0.0-pr.N.R.A; never 'latest')."
}

$image = "ghcr.io/braxtonvogel/octopus-azure-demo-worker:$version"
Write-Host "Deploying $image to $appName in $resourceGroup ($($OctopusParameters['Octopus.Environment.Name']))"

az containerapp update --name $appName --resource-group $resourceGroup --image $image --output none --only-show-errors
if ($LASTEXITCODE -ne 0) { throw "az containerapp update failed (exit $LASTEXITCODE)." }

$deadline = (Get-Date).AddMinutes(5)
do {
    Start-Sleep -Seconds 10
    $state = az containerapp show --name $appName --resource-group $resourceGroup `
        --query "{latest:properties.latestRevisionName, ready:properties.latestReadyRevisionName, image:properties.template.containers[0].image}" `
        --output json --only-show-errors | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0) { throw "az containerapp show failed (exit $LASTEXITCODE)." }
    if ($state.latest -and $state.latest -eq $state.ready) { break }
    Write-Host "Waiting for revision $($state.latest) to become ready (ready: $($state.ready))..."
} while ((Get-Date) -lt $deadline)

if (-not $state.latest -or $state.latest -ne $state.ready) {
    throw "Revision $($state.latest) did not become ready within 5 minutes; check the Container App's system logs."
}
if ($state.image -ne $image) { throw "Revision $($state.latest) runs '$($state.image)', not '$image'." }
Write-Host "Done. Revision $($state.latest) is ready on $image."
