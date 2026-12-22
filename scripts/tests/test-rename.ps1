#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Verifies scripts/rename-template.ps1 against a throwaway copy of this repository.

.DESCRIPTION
    Exercises the properties the rename has to hold:

      1. Copies renamed to two different prefixes build, and the first one passes the full test
         suite. That suite includes the SQL Server migration tests, so it also demonstrates the
         preserved migration history still applies to blank databases under the new namespace.
      2. Invalid prefixes fail before anything is written.
      3. -Preview writes nothing.
      4. Re-running against an already-renamed copy fails with a clear message.
      5. The sample's own names (types, client IDs, resource names, titles) follow the prefix.
      6. remove-samples.ps1 leaves a building solution with no trace of the samples.

    Every case runs against a copy built from 'git archive HEAD', never against the working tree.

.PARAMETER SkipTests
    Build the renamed copies but skip 'dotnet test'. Much faster; gives up the migration and
    integration coverage, which needs a container runtime.

.PARAMETER KeepArtifacts
    Leave the temporary copies on disk for inspection.
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$KeepArtifacts
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$RenameScript = Join-Path $RepoRoot 'scripts/rename-template.ps1'
$RemoveScript = Join-Path $RepoRoot 'scripts/remove-samples.ps1'
$OldPrefix = 'IdentityServerProject'
$PrefixA = 'Contoso.Identity'
$PrefixB = 'AcmeAuth'

# Not Process.MainModule.FileName: when PowerShell is installed as a dotnet global tool that
# reports the dotnet host rather than pwsh, and invoking it re-enters dotnet with pwsh arguments.
$PwshPath = Get-Command -Name 'pwsh' -CommandType Application -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty Source
if (-not $PwshPath) { $PwshPath = Join-Path $PSHOME 'pwsh' }
if (-not (Test-Path -LiteralPath $PwshPath)) {
    throw 'Could not locate the pwsh executable needed to run the rename script as a child process.'
}

$script:Failures = @()
$script:Checks = 0

function Assert-That {
    param([Parameter(Mandatory)][bool]$Condition, [Parameter(Mandatory)][string]$Because)
    $script:Checks++
    if ($Condition) {
        Write-Host "  PASS  $Because" -ForegroundColor Green
    } else {
        Write-Host "  FAIL  $Because" -ForegroundColor Red
        $script:Failures += $Because
    }
}

function Write-Case { param([string]$Name) Write-Host "`n$Name" -ForegroundColor Cyan }

function New-TemplateCopy {
    param([string]$Name)
    $destination = Join-Path ([System.IO.Path]::GetTempPath()) "rename-test-$Name-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
    New-Item -ItemType Directory -Path $destination -Force | Out-Null

    # git archive gives exactly the tracked tree at HEAD: no bin/obj, no untracked local files.
    $archive = Join-Path ([System.IO.Path]::GetTempPath()) "rename-test-$([Guid]::NewGuid().ToString('N')).tar"
    Push-Location $RepoRoot
    try {
        & git archive --format=tar --output=$archive HEAD
        if ($LASTEXITCODE -ne 0) { throw "git archive failed in $RepoRoot" }
    } finally { Pop-Location }

    & tar -xf $archive -C $destination
    if ($LASTEXITCODE -ne 0) { throw 'tar extraction failed' }
    Remove-Item -LiteralPath $archive -Force

    return $destination
}

function Invoke-Rename {
    param([string]$Root, [string[]]$ScriptArguments)
    $all = @('-NoProfile', '-File', $RenameScript, '-RepositoryRoot', $Root) + $ScriptArguments
    & $PwshPath @all 2>&1 | ForEach-Object { Write-Verbose $_ }
    return $LASTEXITCODE
}

function Invoke-RemoveSamples {
    param([string]$Root, [string[]]$ScriptArguments = @())
    $all = @('-NoProfile', '-File', $RemoveScript, '-RepositoryRoot', $Root) + $ScriptArguments
    & $PwshPath @all 2>&1 | ForEach-Object { Write-Verbose $_ }
    return $LASTEXITCODE
}

# Every remaining use of the sample's name, except the scripts that have to spell it and the
# fixtures that rename-template.ps1 leaves alone.
function Get-SampleNameReferences {
    param([string]$Root)
    @(Get-ChildItem -LiteralPath $Root -Recurse -File -Force |
        Where-Object {
            $relative = [IO.Path]::GetRelativePath($Root, $_.FullName).Replace('\', '/')
            $_.Name -notin @('rename-template.ps1', 'remove-samples.ps1', 'test-rename.ps1') -and
            $relative -notmatch '(^|/)(bin|obj|node_modules)/|^tests/(unit|integration)/[^/]+\.Admin\.|^src/[^/]+/tests/'
        } |
        Select-String -Pattern 'Sales' |
        ForEach-Object { "$($_.Filename):$($_.LineNumber)" })
}

function Test-HostProjectPresent {
    param([string]$Root, [string]$Prefix)
    Test-Path -LiteralPath (Join-Path $Root "src/$Prefix/$Prefix.csproj")
}

function Get-UserSecretsId {
    param([string]$Root, [string]$Prefix)
    $projectFile = Join-Path $Root "src/$Prefix/$Prefix.csproj"
    $content = [System.IO.File]::ReadAllText($projectFile)
    if ($content -match '<UserSecretsId>(.*?)</UserSecretsId>') { return $Matches[1] }
    return $null
}

function Assert-ApplicationProjects {
    param([string]$Root, [string]$Prefix, [string]$PackagePrefix)
    $solution = [xml](Get-Content -LiteralPath (Join-Path $Root "$Prefix.slnx") -Raw)
    $paths = $solution.SelectNodes('//Project/@Path').Value
    foreach ($project in @('src/Api', 'src/Web', 'src/Spa.Bff', 'tests/unit/Api.UnitTests', 'tests/integration/Platform.IntegrationTests')) {
        $parent = (Split-Path $project -Parent).Replace('\', '/')
        $suffix = Split-Path $project -Leaf
        $path = "$parent/$Prefix.$suffix/$Prefix.$suffix.csproj"
        Assert-That ($paths -ccontains $path -and (Test-Path -LiteralPath (Join-Path $Root $path))) "$path is in the solution and on disk"
        Assert-That (-not (Test-Path -LiteralPath (Join-Path $Root "$parent/Sales.$suffix"))) "old Sales.$suffix folder is gone"
    }

    $client = "src/$Prefix.Spa.Client"
    Assert-That (-not (Test-Path -LiteralPath (Join-Path $Root 'src/Sales.Spa.Client'))) 'old SPA client folder is gone'
    foreach ($manifest in @('package.json', 'package-lock.json')) {
        $package = Get-Content -LiteralPath (Join-Path $Root "$client/$manifest") -Raw | ConvertFrom-Json -AsHashtable
        Assert-That ($package.name -ceq "$PackagePrefix-spa-client") "$manifest uses the new SPA package name"
        if ($manifest -eq 'package-lock.json') {
            Assert-That ($package.packages[''].name -ceq $package.name) 'lockfile root package matches its manifest'
        }
    }
    $references = @{
        'src/AppHost/AppHost.cs' = @("../$Prefix.Spa.Client", "../$Prefix.Api/$Prefix.Api.csproj", "../$Prefix.Web/$Prefix.Web.csproj", "../$Prefix.Spa.Bff/$Prefix.Spa.Bff.csproj")
        "$client/vite.config.ts" = @("../$Prefix.Spa.Bff/wwwroot")
        '.gitignore' = @("$client/node_modules/", "src/$Prefix.Spa.Bff/wwwroot/")
        'scripts/tests/check-contrast.py' = @("$Prefix.Web", "$Prefix.Spa.Client")
        "src/$Prefix.Web/Pages/_ViewImports.cshtml" = @("@namespace $Prefix.Web.Pages")
    }
    foreach ($file in $references.Keys) {
        $content = Get-Content -LiteralPath (Join-Path $Root $file) -Raw
        foreach ($reference in $references[$file]) {
            Assert-That ($content.Contains($reference)) "$file references $reference"
        }
    }
}

$copies = @()

try {
    # ----------------------------------------------------------------------------------------
    Write-Case 'Case 1: invalid prefixes are rejected before anything is written'
    $copy = New-TemplateCopy -Name 'invalid'
    $copies += $copy

    $originalSolution = (Get-FileHash -LiteralPath (Join-Path $copy 'Sales.slnx')).Hash
    foreach ($bad in @('9Bad.Start', 'Has-Hyphen', 'Trailing.', 'Contoso..Identity', 'Contoso.static', "Some.$OldPrefix.Thing", 'Sales.Api')) {
        $exit = Invoke-Rename -Root $copy -ScriptArguments @('-NewPrefix', $bad, '-Force')
        Assert-That -Condition ($exit -ne 0) -Because "'$bad' is rejected"
    }
    Assert-That -Condition (Test-HostProjectPresent -Root $copy -Prefix $OldPrefix) `
        -Because 'the copy is untouched after every rejection'

    # ----------------------------------------------------------------------------------------
    Write-Case 'Case 2: -Preview writes nothing'
    $exit = Invoke-Rename -Root $copy -ScriptArguments @('-NewPrefix', $PrefixA, '-Preview', '-Force')
    Assert-That -Condition ($exit -eq 0) -Because 'preview succeeds'
    Assert-That ((Get-FileHash -LiteralPath (Join-Path $copy 'Sales.slnx')).Hash -eq $originalSolution) 'rejection and preview preserve solution contents'
    Assert-That (Test-Path -LiteralPath (Join-Path $copy 'src/Sales.Api/Sales.Api.csproj')) 'preview leaves Sales projects in place'
    Assert-That -Condition (Test-HostProjectPresent -Root $copy -Prefix $OldPrefix) `
        -Because 'preview left the original project in place'
    Assert-That -Condition (-not (Test-HostProjectPresent -Root $copy -Prefix $PrefixA)) `
        -Because 'preview created no renamed project'

    # ----------------------------------------------------------------------------------------
    Write-Case "Case 3: rename to '$PrefixA'"
    $copyA = New-TemplateCopy -Name 'prefix-a'
    $copies += $copyA

    $exit = Invoke-Rename -Root $copyA -ScriptArguments @('-NewPrefix', $PrefixA, '-Force')
    Assert-That -Condition ($exit -eq 0) -Because 'rename succeeds'
    Assert-That -Condition (Test-HostProjectPresent -Root $copyA -Prefix $PrefixA) -Because 'host project moved to the new prefix'
    Assert-ApplicationProjects $copyA $PrefixA 'contoso-identity'
    Assert-That -Condition (-not (Test-Path -LiteralPath (Join-Path $copyA "src/$OldPrefix"))) -Because 'no directory keeps the old prefix'
    Assert-That -Condition (Test-Path -LiteralPath (Join-Path $copyA "$PrefixA.slnx")) -Because 'the solution file is renamed'
    Assert-That -Condition (Test-Path -LiteralPath (Join-Path $copyA "tests/integration/$PrefixA.Admin.IntegrationTests/$PrefixA.Admin.IntegrationTests.csproj")) `
        -Because 'the integration test project is renamed'
    Assert-That -Condition (Test-Path -LiteralPath (Join-Path $copyA "tests/unit/$PrefixA.Admin.UnitTests/$PrefixA.Admin.UnitTests.csproj")) `
        -Because 'the unit test project is renamed'

    $residual = Get-ChildItem -LiteralPath $copyA -Recurse -File |
        Where-Object { $_.Extension -in @('.cs', '.csproj', '.slnx', '.cshtml', '.json', '.razor', '.xaml', '.plist', '.html', '.xml') } |
        Where-Object { $_.Name -ne 'rename-template.ps1' } |
        Where-Object { (Select-String -LiteralPath $_.FullName -Pattern $OldPrefix -SimpleMatch -Quiet) }
    Assert-That -Condition ($null -eq $residual -or $residual.Count -eq 0) `
        -Because "no source file still mentions '$OldPrefix'"

    $sampleNames = @(Get-SampleNameReferences $copyA)
    Assert-That ($sampleNames.Count -eq 0) "no file still uses the sample's original name $($sampleNames | Select-Object -First 5)"
    $appHost = Get-Content -LiteralPath (Join-Path $copyA 'src/AppHost/AppHost.cs') -Raw
    foreach ($name in @('"contoso-identity-web"', 'Seed__Clients__contoso-identity-web__Uri', '"Contoso Identity Razor Web App"', 'AddContosoIdentitySample')) {
        Assert-That ($appHost.Contains($name)) "AppHost uses $name"
    }

    $settings = Get-Content -LiteralPath (Join-Path $copyA "src/$PrefixA/appsettings.json") -Raw | ConvertFrom-Json
    Assert-That ($settings.Accounts.ApplicationName -ceq 'Contoso Identity') 'pages and emails show the new name'

    $migrationsDirectory = Join-Path $copyA "src/$PrefixA/Migrations"
    Assert-That -Condition (Test-Path -LiteralPath (Join-Path $migrationsDirectory 'Application')) `
        -Because 'migration history is preserved, not regenerated'

    # The solution file is named for the original sample domain, not for the old prefix, so the
    # general replace does not cover it. Renaming the file while leaving 'Sales.slnx' in the CI
    # workflow and README gave every renamed instance a CI run that restored a solution that no
    # longer existed.
    $staleSolutionReferences = Get-ChildItem -LiteralPath $copyA -Recurse -File |
        Where-Object { $_.Extension -in @('.yml', '.yaml', '.md', '.ps1', '.json', '.csproj') } |
        Where-Object { $_.Name -ne 'rename-template.ps1' -and $_.Name -ne 'test-rename.ps1' } |
        Where-Object { (Select-String -LiteralPath $_.FullName -Pattern 'Sales.slnx' -SimpleMatch -Quiet) }
    Assert-That -Condition ($null -eq $staleSolutionReferences -or $staleSolutionReferences.Count -eq 0) `
        -Because 'nothing still references the pre-rename solution filename'

    Assert-That -Condition (Select-String -LiteralPath (Join-Path $copyA '.github/workflows/ci.yml') `
            -Pattern "$PrefixA.slnx" -SimpleMatch -Quiet) `
        -Because 'the CI workflow targets the renamed solution'

    $workflow = Get-Content -LiteralPath (Join-Path $copyA '.github/workflows/ci.yml') -Raw
    Assert-That ($workflow -notmatch 'rename|template:|Without Samples') 'the CI workflow drops the jobs that test the template'
    Assert-That ($workflow.Contains('npm run typecheck') -and $workflow.Contains('check-contrast.py')) 'the CI workflow keeps the jobs around them'

    $readme = Get-Content -LiteralPath (Join-Path $copyA 'README.md') -Raw
    Assert-That ($readme -notmatch 'rename-template|template:|This repository is a template') 'the README drops the instructions for starting from the template'
    Assert-That ($readme.Contains('scripts/remove-samples.ps1')) 'the README still explains how to remove the samples'

    $projectPath = "../$PrefixA/$PrefixA.csproj"
    Assert-That -Condition (Select-String -LiteralPath (Join-Path $copyA 'src/AppHost/AppHost.cs') `
            -Pattern $projectPath -SimpleMatch -Quiet) `
        -Because 'Aspire points to the renamed server project'
    Assert-That -Condition (Test-Path -LiteralPath (Join-Path "$copyA/src/AppHost" $projectPath)) `
        -Because 'the project path resolves relative to the AppHost'

    Write-Host "  building $PrefixA.slnx ..."
    Push-Location $copyA
    try {
        & dotnet build "$PrefixA.slnx" --nologo -v quiet --disable-build-servers 2>&1 | ForEach-Object { Write-Verbose $_ }
        $buildExit = $LASTEXITCODE
    } finally { Pop-Location }
    Assert-That -Condition ($buildExit -eq 0) -Because "$PrefixA builds"

    if (-not $SkipTests) {
        Write-Host "  testing $PrefixA.slnx (includes SQL Server migration coverage) ..."
        Push-Location $copyA
        try {
            & dotnet test "$PrefixA.slnx" --nologo -v quiet --disable-build-servers 2>&1 | ForEach-Object { Write-Verbose $_ }
            $testExit = $LASTEXITCODE
        } finally { Pop-Location }
        Assert-That -Condition ($testExit -eq 0) -Because "$PrefixA passes its full test suite"
    }

    # ----------------------------------------------------------------------------------------
    Write-Case 'Case 4: re-running against an already-renamed copy fails clearly'
    $exit = Invoke-Rename -Root $copyA -ScriptArguments @('-NewPrefix', 'Another.Prefix', '-Force')
    Assert-That -Condition ($exit -ne 0) -Because 'a second rename is refused'
    Assert-That -Condition (Test-HostProjectPresent -Root $copyA -Prefix $PrefixA) -Because 'the refused rerun changed nothing'

    # ----------------------------------------------------------------------------------------
    Write-Case "Case 5: a second prefix '$PrefixB' is independent"
    $copyB = New-TemplateCopy -Name 'prefix-b'
    $copies += $copyB

    $exit = Invoke-Rename -Root $copyB -ScriptArguments @('-NewPrefix', $PrefixB, '-HttpsPort', '5101', '-Force')
    Assert-That -Condition ($exit -eq 0) -Because 'rename succeeds'
    Assert-ApplicationProjects $copyB $PrefixB 'acmeauth'

    Assert-That -Condition (Select-String -LiteralPath (Join-Path $copyB 'src/AppHost/AppHost.cs') `
            -Pattern 'WithHttpsEndpoint(5101,' -SimpleMatch -Quiet) `
        -Because '-HttpsPort updates the AppHost HTTPS endpoint'
    Assert-That -Condition (Select-String -LiteralPath (Join-Path $copyB 'README.md') `
            -Pattern 'https://localhost:5101' -SimpleMatch -Quiet) `
        -Because '-HttpsPort updates the README default URL'
    $authorities = @(Select-String -LiteralPath (Join-Path $copyB 'src/AppHost/AppHost.cs') `
            -Pattern '"Auth__Authority", "https://localhost:5101"' -SimpleMatch)
    Assert-That -Condition ($authorities.Count -eq 3) `
        -Because '-HttpsPort points all three sample applications at the moved identity server'
    $stalePorts = @(Get-ChildItem -LiteralPath $copyB -Recurse -File -Force |
        Where-Object { $_.Name -notin @('rename-template.ps1', 'test-rename.ps1') } |
        Select-String -Pattern 'localhost:7201\b', 'WithHttpsEndpoint\(7201\b', '@\(7201\b')
    Assert-That -Condition ($stalePorts.Count -eq 0) `
        -Because "-HttpsPort leaves no reference to the default port $(($stalePorts | ForEach-Object { "$($_.Filename):$($_.LineNumber)" }) -join ', ')"

    Write-Host "  building $PrefixB.slnx ..."
    Push-Location $copyB
    try {
        & dotnet build "$PrefixB.slnx" --nologo -v quiet --disable-build-servers 2>&1 | ForEach-Object { Write-Verbose $_ }
        $buildExit = $LASTEXITCODE
    } finally { Pop-Location }
    Assert-That -Condition ($buildExit -eq 0) -Because "$PrefixB builds"

    $secretsA = Get-UserSecretsId -Root $copyA -Prefix $PrefixA
    $secretsB = Get-UserSecretsId -Root $copyB -Prefix $PrefixB
    Assert-That -Condition ($null -ne $secretsA -and $null -ne $secretsB -and $secretsA -ne $secretsB) `
        -Because 'the two instances got different UserSecretsId values'

    $volumeA = Select-String -LiteralPath (Join-Path $copyA 'src/AppHost/AppHost.cs') -Pattern 'WithDataVolume\("(.+?)"\)'
    $volumeB = Select-String -LiteralPath (Join-Path $copyB 'src/AppHost/AppHost.cs') -Pattern 'WithDataVolume\("(.+?)"\)'
    Assert-That -Condition ($null -ne $volumeA -and $null -ne $volumeB -and $volumeA.Line -ne $volumeB.Line) `
        -Because 'the two instances got different SQL Server data volumes'

    # ----------------------------------------------------------------------------------------
    Write-Case 'Case 6: the samples can be removed'
    $copyC = New-TemplateCopy -Name 'no-samples'
    $copies += $copyC
    $before = (Get-FileHash -LiteralPath (Join-Path $copyC 'Sales.slnx')).Hash
    Assert-That ((Invoke-RemoveSamples $copyC @('-Preview')) -eq 0) 'removal preview succeeds'
    Assert-That ((Get-FileHash -LiteralPath (Join-Path $copyC 'Sales.slnx')).Hash -eq $before -and
        (Test-Path -LiteralPath (Join-Path $copyC 'src/Sales.Api'))) 'removal preview changes nothing'
    Assert-That ((Invoke-RemoveSamples $copyC) -eq 0) 'removal succeeds'
    Assert-That ((Invoke-RemoveSamples $copyC) -ne 0) 'a second removal is refused'
    # A prefix containing the sample's name must survive the rename intact.
    Assert-That ((Invoke-Rename $copyC @('-NewPrefix', 'Fabrikam.Sales', '-Force')) -eq 0) 'rename after removal succeeds'
    Assert-That (Test-HostProjectPresent $copyC 'Fabrikam.Sales') 'a prefix containing the sample name is applied once'

    # Removing after a rename has to work too: project names no longer say Sales.
    Assert-That ((Invoke-RemoveSamples $copyB) -eq 0) 'removal succeeds on a renamed copy'
    foreach ($root in @($copyB, $copyC)) {
        $prefix = if ($root -eq $copyB) { $PrefixB } else { 'Fabrikam.Sales' }
        $projects = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') -Directory | ForEach-Object Name | Sort-Object)
        Assert-That (($projects -join ',') -eq ((@('AppHost', 'ServiceDefaults', $prefix, "$prefix.Admin.Services") | Sort-Object) -join ',')) "only identity projects remain in $prefix"
        $markers = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force |
            Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and $_.Name -ne 'rename-template.ps1' } |
            Select-String -Pattern 'samples:(begin|end|line)', 'Samples:Enabled', 'Samples__Enabled')
        Assert-That ($markers.Count -eq 0) "no sample configuration remains in $prefix $(($markers | ForEach-Object { "$($_.Filename):$($_.LineNumber)" }) -join ', ')"
        Push-Location $root
        try {
            & dotnet build "$prefix.slnx" --nologo -v quiet --disable-build-servers 2>&1 | ForEach-Object { Write-Verbose $_ }
            Assert-That ($LASTEXITCODE -eq 0) "$prefix builds without the samples"
        } finally { Pop-Location }
    }
} finally {
    if (-not $KeepArtifacts) {
        foreach ($copy in $copies) {
            if (-not (Test-Path -LiteralPath $copy)) { continue }
            Remove-Item -LiteralPath $copy -Recurse -Force -ErrorAction SilentlyContinue

            # A built copy is over a gigabyte. The builds above run with --disable-build-servers because a
            # compiler or MSBuild server left running keeps files in the copy locked, the delete then fails,
            # and it used to fail silently until the disk filled up.
            if (Test-Path -LiteralPath $copy) { Write-Warning "Could not remove $copy - delete it by hand." }
        }
    } else {
        Write-Host "`nKept: $($copies -join ', ')" -ForegroundColor Yellow
    }
}

Write-Host ''
if ($script:Failures.Count -gt 0) {
    Write-Host "$($script:Failures.Count) of $($script:Checks) checks failed:" -ForegroundColor Red
    foreach ($failure in $script:Failures) { Write-Host "  - $failure" -ForegroundColor Red }
    exit 1
}

Write-Host "All $($script:Checks) checks passed." -ForegroundColor Green
