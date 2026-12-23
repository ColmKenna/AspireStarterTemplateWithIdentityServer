param (
    [string]$OutputDir = "artifacts/migrations",
    [string]$RuntimeIdentifier = ""
)

$ErrorActionPreference = "Stop"

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$identityProject = Join-Path $repositoryRoot "src/IdentityServerProject/IdentityServerProject.csproj"
$resolvedOutputDir = [System.IO.Path]::GetFullPath($OutputDir, $repositoryRoot)

$targetsWindows = if ([string]::IsNullOrWhiteSpace($RuntimeIdentifier)) { $IsWindows } else { $RuntimeIdentifier -like "win*" }

New-Item -ItemType Directory -Path $resolvedOutputDir -Force | Out-Null

function Invoke-DotNet {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

Invoke-DotNet -Arguments @("tool", "restore")

$bundles = @(
    @{ Context = "ApplicationDbContext"; Name = "identity"; Project = $identityProject }
    @{ Context = "ConfigurationDbContext"; Name = "configuration"; Project = $identityProject }
    @{ Context = "PersistedGrantDbContext"; Name = "operational"; Project = $identityProject }
    # samples:begin
    @{ Context = "OrderingDbContext"; Name = "ordering"; Project = Join-Path $repositoryRoot "src/Sales.Api/Sales.Api.csproj" }
    # samples:end
)

foreach ($project in $bundles.Project | Select-Object -Unique) {
    Invoke-DotNet -Arguments @("restore", $project)
}

foreach ($bundle in $bundles) {
    $artifactName = if ($targetsWindows) { "$($bundle.Name).exe" } else { $bundle.Name }
    $artifactPath = Join-Path $resolvedOutputDir $artifactName
    $arguments = @(
        "ef", "migrations", "bundle",
        "--project", $bundle.Project,
        "--startup-project", $bundle.Project,
        "--context", $bundle.Context,
        "--configuration", "Release",
        "--output", $artifactPath,
        "--force"
    )

    if (-not [string]::IsNullOrWhiteSpace($RuntimeIdentifier)) {
        # Not --runtime: that only changes the build the tool inspects, and the bundle is still
        # made for this machine.
        $arguments += @("--target-runtime", $RuntimeIdentifier)
    }

    Write-Host "Building $($bundle.Context) migration bundle: $artifactPath"
    Invoke-DotNet -Arguments $arguments

    if (-not (Test-Path -LiteralPath $artifactPath -PathType Leaf)) {
        throw "Expected migration bundle was not created: $artifactPath"
    }
}

Write-Host "All $($bundles.Count) migration bundles were created in $resolvedOutputDir."
