#Requires -Version 7.3
<#
.SYNOPSIS
    Exercise a fresh clone of HEAD against a new local SQL volume and the development AppHost.
.DESCRIPTION
    Requires Docker, Aspire CLI, a trusted development certificate, Node and the default
    localhost ports. Run from a clean test environment with pwsh -File.
#>
[CmdletBinding()]
param(
    # samples:begin
    [switch]$IdentityOnly
    # samples:end
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$prefix = 'Trial' + [guid]::NewGuid().ToString('N').Substring(0, 12)
$clone = Join-Path ([IO.Path]::GetTempPath()) $prefix
$volume = $prefix.ToLowerInvariant() + '-sqlserver-data'
$appHost = Join-Path $clone 'src/AppHost/AppHost.csproj'

$ports = @(7201, 8025, 17256, 15272, 21266, 22265)
$parameters = @('sql-password', 'seed-sysadmin-password')
$urls = @('https://localhost:7201/.well-known/openid-configuration')
# samples:begin
if (-not $IdentityOnly) {
    $ports += 7202, 7203, 7204
    $parameters += 'razor-client-secret', 'spa-bff-client-secret', 'seed-test-user-password'
    $urls += 'https://localhost:7202/api/v1/catalog/items', 'https://localhost:7203/', 'https://localhost:7204/'
}
# samples:end
foreach ($port in $ports) {
    $probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $port)
    try { $probe.Start() } finally { $probe.Stop() }
}
docker info --format '{{.ServerVersion}}'
dotnet dev-certs https --check --trust
git clone --quiet --no-hardlinks $repo $clone
Write-Host "Testing $clone"
$started = $false
$previous = @{}
function Set-TestEnvironment([string]$Name, [string]$Value) {
    $previous[$Name] = [Environment]::GetEnvironmentVariable($Name)
    [Environment]::SetEnvironmentVariable($Name, $Value)
}

Push-Location $clone
try {
    pwsh -NoProfile -File scripts/rename-template.ps1 -NewPrefix $prefix
    Set-TestEnvironment 'UseSharedCompilation' 'false'
    $solution = "$prefix.slnx"
    # samples:begin
    if ($IdentityOnly) { $solution = 'IdentityOnly.slnf' }
    # samples:end
    dotnet build $solution --disable-build-servers -v:q
    Push-Location tests/e2e
    try {
        npm ci
        npx playwright install chromium --only-shell
    } finally { Pop-Location }

    # samples:begin
    Set-TestEnvironment 'Samples__Enabled' (-not $IdentityOnly).ToString()
    # samples:end
    foreach ($name in $parameters) {
        Set-TestEnvironment "Parameters__$name" ('T7!a' + [guid]::NewGuid().ToString('N'))
    }
    # samples:begin
    if (-not $IdentityOnly) {
        Set-TestEnvironment 'E2E_USER_PASSWORD' ${env:Parameters__seed-test-user-password}
    }
    # samples:end
    Set-TestEnvironment 'E2E_ADMIN_PASSWORD' ${env:Parameters__seed-sysadmin-password}
    aspire run --apphost $appHost --detach --non-interactive --nologo | Out-Null
    $started = $true
    $deadline = [DateTime]::UtcNow.AddMinutes(4)
    foreach ($url in $urls) {
        while ($true) {
            try {
                $response = Invoke-WebRequest $url -TimeoutSec 10
                if ($response.StatusCode -eq 200) { break }
            } catch {
                if ([DateTime]::UtcNow -gt $deadline) { throw }
            }
            if ([DateTime]::UtcNow -gt $deadline) { throw "Timed out waiting for $url" }
            Start-Sleep -Seconds 2
        }
        Write-Host "Ready: $url"
    }
    npm --prefix tests/e2e test
} finally {
    Pop-Location
    foreach ($name in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previous[$name])
    }
    if ($started) {
        aspire stop --apphost $appHost --non-interactive --nologo
        for ($i = 0; $i -lt 30; $i++) {
            if (-not (docker ps -aq --filter "volume=$volume")) { break }
            Start-Sleep 1
        }
        if ((docker volume ls -q --filter "name=^$volume$") -ceq $volume) {
            docker volume rm $volume
        }
    }
    if ((Resolve-Path -LiteralPath $clone).Path -ceq $clone -and
        (Split-Path $clone -Leaf) -cmatch '^Trial[a-f0-9]{12}$') {
        # On Windows the detached CLI can hold its working directory briefly after stop.
        for ($attempt = 1; $attempt -le 15; $attempt++) {
            try {
                Remove-Item -LiteralPath $clone -Recurse -Force
                break
            } catch [IO.IOException] {
                if ($attempt -eq 15) { throw }
                Start-Sleep 2
            }
        }
    }
}
