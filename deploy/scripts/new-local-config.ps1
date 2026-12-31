[CmdletBinding()]
param(
    [switch] $EnableSyntheticDispatch,
    [switch] $EnableFaultControls
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$deploy = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$envPath = Join-Path $deploy '.env'
$dexPath = Join-Path $deploy '.env.dex.json'
$s3Path = Join-Path $deploy '.env.s3.json'
if ((Test-Path -LiteralPath $envPath) -or (Test-Path -LiteralPath $dexPath) -or (Test-Path -LiteralPath $s3Path)) {
    throw 'Local credentials already exist. This script never overwrites an environment or rotates credentials bound to existing volumes.'
}
if ($null -eq (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw 'Docker with a Linux engine is required to generate the isolated Dex demo credentials.'
}

function New-DevHex([int] $bytes = 24) {
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $buffer = New-Object byte[] $bytes
        $random.GetBytes($buffer)
        return [BitConverter]::ToString($buffer).Replace('-', '').ToLowerInvariant()
    } finally {
        $random.Dispose()
    }
}

function Write-NewText([string] $path, [string] $body) {
    $stream = [IO.File]::Open($path, [IO.FileMode]::CreateNew)
    try {
        $writer = New-Object IO.StreamWriter($stream, (New-Object Text.UTF8Encoding($false)))
        try { $writer.Write($body) } finally { $writer.Dispose() }
    } finally {
        $stream.Dispose()
    }
}

$settings = [ordered]@{}
$randomized = @(
    'POSTGRES_PASSWORD', 'APP_PASSWORD', 'IDENTITY_PASSWORD', 'PLATFORM_PASSWORD',
    'DISCOVERY_PASSWORD', 'CAP_PASSWORD', 'BROKER_PASSWORD', 'TARGET_DB_PASSWORD',
    'DEX_CLIENT_SECRET', 'S3_SECRET_KEY', 'TARGET_FAULT_TOKEN',
    'TARGET_A_PRIMARY', 'TARGET_A_SECONDARY', 'TARGET_A_NONIDEMPOTENT',
    'TARGET_B_PRIMARY', 'TARGET_B_SECONDARY', 'TARGET_B_NONIDEMPOTENT'
)
foreach ($key in $randomized) { $settings["COAEQUO_$key"] = New-DevHex }
$settings['COAEQUO_S3_ACCESS_KEY'] = New-DevHex 10
$settings['COAEQUO_ENABLE_SYNTHETIC_DISPATCH'] = $EnableSyntheticDispatch.IsPresent.ToString().ToLowerInvariant()
$settings['COAEQUO_ENABLE_FAULT_CONTROLS'] = $EnableFaultControls.IsPresent.ToString().ToLowerInvariant()

$roles = @('engineer', 'approver', 'operator', 'auditor', 'tenant-admin', 'platform', 'tenant-b')
$auth = @{}
$inputs = foreach ($role in $roles) {
    $username = "coaequo-$role"
    $password = New-DevHex 16
    $auth[$username] = $password
    $settings['COAEQUO_DEMO_PASSWORD_' + $role.Replace('-', '_').ToUpperInvariant()] = $password
    "$username $password"
}
$hashScript = 'tr -d "\r" | while IFS=" " read -r user password; do printf "%s\n" "$password" | htpasswd -niB -C 10 "$user" || exit 1; done'
# Passwords are supplied over stdin, not passed as arguments, mounted files, env or logged output.
$hashLines = @($inputs | docker run --rm -i --network none --entrypoint /bin/sh httpd:2.4.72-alpine -c $hashScript)
if ($LASTEXITCODE -ne 0) { throw 'Dex password hashing failed. Check Docker locally; no credentials were written.' }

$hashes = @{}
foreach ($line in $hashLines) {
    if ($line -match '^(coaequo-[a-z-]+):(\$2[aby]\$10\$[./A-Za-z0-9]{53})$') {
        if (-not $auth.ContainsKey($Matches[1]) -or $hashes.ContainsKey($Matches[1])) {
            throw 'Unexpected user in Dex hashing output; no credentials were written.'
        }
        $hashes[$Matches[1]] = $Matches[2]
    }
}
if ($hashes.Count -ne $roles.Count) { throw 'Dex hashing did not return all demo accounts; no credentials were written.' }

$template = Get-Content -LiteralPath (Join-Path $deploy 'config/dex.template.json') -Raw | ConvertFrom-Json
$template.staticPasswords = @(
    foreach ($role in $roles) {
        $name = "coaequo-$role"
        [ordered]@{
            email = "$name@example.invalid"
            username = $name
            userID = $name
            hash = $hashes[$name]
            emailVerified = $true
        }
    }
)
$configuration = $template | ConvertTo-Json -Depth 12
$envEntries = foreach ($key in $settings.Keys) { "$key=$($settings[$key])" }
$separator = [Environment]::NewLine
$s3Config = @{
    identities = @(@{
        name = 'coaequo-local-app'
        credentials = @(@{ accessKey = $settings['COAEQUO_S3_ACCESS_KEY']; secretKey = $settings['COAEQUO_S3_SECRET_KEY'] })
        actions = @('Read:coaequo-raw', 'Write:coaequo-raw')
    })
} | ConvertTo-Json -Depth 10
Write-NewText $dexPath ($configuration + $separator)
Write-NewText $s3Path ($s3Config + $separator)
Write-NewText $envPath ("# Synthetic only. Do not commit, print or share this file." + $separator + ($envEntries -join $separator) + $separator)
Write-Output 'Generated ignored deploy/.env, deploy/.env.dex.json and deploy/.env.s3.json for the local synthetic stack.'
Write-Output 'Demo accounts use coaequo-<role>@example.invalid; credentials stay in deploy/.env.'
