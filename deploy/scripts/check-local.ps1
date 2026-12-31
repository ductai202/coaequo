[CmdletBinding()]
param([ValidateRange(1, 300)][int] $TimeoutSeconds = 90)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$deploy = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$envFile = Join-Path $deploy '.env'
$composeFile = Join-Path $deploy 'compose.yaml'
if (-not (Test-Path -LiteralPath $envFile -PathType Leaf)) {
    throw 'Generate the ignored synthetic environment before checking readiness.'
}

$stack = @('--env-file', $envFile, '-f', $composeFile)
docker compose @stack config --quiet
if ($LASTEXITCODE -ne 0) { throw 'Local Compose configuration is invalid.' }

$deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
$healthy = $false
while (-not $healthy -and [DateTimeOffset]::UtcNow -lt $deadline) {
    try {
        $ready = Invoke-RestMethod -Uri 'http://localhost:5080/health/ready' -TimeoutSec 3
        $live = Invoke-RestMethod -Uri 'http://localhost:5080/health/live' -TimeoutSec 3
        $oidc = Invoke-RestMethod -Uri 'http://localhost:5556/dex/.well-known/openid-configuration' -TimeoutSec 3
        $healthy = $ready.status -eq 'ready' -and $live.status -eq 'live' -and $oidc.issuer -eq 'http://localhost:5556/dex'
    } catch {
        $healthy = $false
    }
    if (-not $healthy) { Start-Sleep -Milliseconds 600 }
}
if (-not $healthy) {
    docker compose @stack ps -a
    throw 'Local API readiness/liveness or Dex discovery was not confirmed. Check the migration and service logs.'
}

docker compose @stack ps -a
if ($LASTEXITCODE -ne 0) { throw 'Could not query the local Compose services.' }
Write-Output 'Confirmed API readiness/liveness and Dex discovery on loopback. This is not a migration acceptance test.'
