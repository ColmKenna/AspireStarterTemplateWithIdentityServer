#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Deletes the sample applications, leaving the identity server and its admin console.

.DESCRIPTION
    Removes the sample API, Razor web app, SPA and BFF with their tests, and every part of a shared
    file that exists only for them. Run it before or after rename-template.ps1: it reads the project
    names from the solution, so it works under any prefix.

    Shared files mark their sample parts, and this script deletes what is marked:
      * from a line containing 'samples:begin' to the next line containing 'samples:end';
      * a single line containing 'samples:line', for table rows.

    To switch the samples off without deleting them, set Samples:Enabled to false in the AppHost.

.PARAMETER RepositoryRoot
    Repository to change. Defaults to the repository containing this script.

.PARAMETER Preview
    Report every change that would be made and write nothing.

.PARAMETER Force
    Proceed even when the git working tree has uncommitted or untracked changes.

.EXAMPLE
    ./scripts/remove-samples.ps1 -Preview
#>
[CmdletBinding()]
param(
    [string]$RepositoryRoot,
    [switch]$Preview,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Fail {
    param([string]$Message)
    Write-Host "remove-samples: $Message" -ForegroundColor Red
    exit 1
}

if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) { $RepositoryRoot = Split-Path -Parent $PSScriptRoot }
$Root = (Resolve-Path -LiteralPath $RepositoryRoot).Path

$BlockPattern = '(?ms)^[^\n]*\bsamples:begin\b[^\n]*\n(?<body>.*?)^[^\n]*\bsamples:end\b[^\n]*(?:\n|\z)'
$LinePattern = '(?m)^[^\n]*\bsamples:line\b[^\n]*(?:\n|\z)'

$solution = @(Get-ChildItem -LiteralPath $Root -File -Filter '*.slnx')
if ($solution.Count -ne 1) { Fail "expected one .slnx file in '$Root', found $($solution.Count)." }
$solutionText = [IO.File]::ReadAllText($solution[0].FullName)
$projects = @([regex]::Matches($solutionText, $BlockPattern) |
    ForEach-Object { [regex]::Matches($_.Groups['body'].Value, 'Path="(?<path>[^"]+)\.csproj"') } |
    ForEach-Object { $_.Groups['path'].Value })
if ($projects.Count -eq 0) { Fail "$($solution[0].Name) has no sample projects. They may already have been removed." }

if ((Test-Path -LiteralPath (Join-Path $Root '.git')) -and -not $Force -and -not $Preview) {
    $gitStatus = & git -C $Root status --porcelain 2>$null
    if ($LASTEXITCODE -eq 0 -and $gitStatus) {
        Fail 'the git working tree has uncommitted or untracked changes. Commit them first, or pass -Force.'
    }
}

$directories = @($projects | ForEach-Object { (Split-Path -Parent $_).Replace('\', '/') })
# The React client has no .csproj, so the solution does not list it.
$directories += @($directories | Where-Object { $_ -like '*.Spa.Bff' } | ForEach-Object { $_ -replace '\.Bff$', '.Client' })
$targets = $directories + @(
    'src/Shared',                       # compiled into the sample web hosts only
    'IdentityOnly.slnf',                # the whole solution is identity-only afterwards
    'tests/e2e/starter.spec.js',
    'scripts/tests/test-rename.ps1',    # tests the template with its samples
    'scripts/remove-samples.ps1'
)

# Validate every shared file before deleting anything.
$excludedSegments = @('.git', '.vs', '.vscode', '.idea', 'bin', 'obj', 'node_modules', 'artifacts', 'TestResults')
$edits = foreach ($file in Get-ChildItem -LiteralPath $Root -Recurse -File -Force) {
    $relative = [IO.Path]::GetRelativePath($Root, $file.FullName).Replace('\', '/')
    if (($relative -split '/') | Where-Object { $_ -in $excludedSegments }) { continue }
    if ($targets | Where-Object { $relative -eq $_ -or $relative.StartsWith("$_/", [StringComparison]::Ordinal) }) { continue }
    if ($file.Length -gt 1MB -or $file.Name -eq 'rename-template.ps1') { continue }

    $original = [IO.File]::ReadAllText($file.FullName)
    if ($original -notmatch '\bsamples:(begin|end|line)\b') { continue }
    $content = [regex]::Replace([regex]::Replace($original, $BlockPattern, ''), $LinePattern, '')
    if ($content -match '\bsamples:(begin|end)\b') { Fail "unmatched samples marker in $relative. Nothing was changed." }
    # Deleting a block can leave the blank lines from both sides of it together.
    $content = [regex]::Replace($content, '(\r?\n)(?:[ \t]*\r?\n){2,}', '$1$1')
    [pscustomobject]@{ Path = $file.FullName; Relative = $relative; Content = $content }
}

$utf8NoBom = [Text.UTF8Encoding]::new($false)
foreach ($edit in $edits) {
    Write-Host "  edit    $($edit.Relative)"
    if (-not $Preview) { [IO.File]::WriteAllText($edit.Path, $edit.Content, $utf8NoBom) }
}
foreach ($target in $targets) {
    $path = Join-Path $Root $target
    if (-not (Test-Path -LiteralPath $path)) { continue }
    Write-Host "  delete  $target"
    if (-not $Preview) { Remove-Item -LiteralPath $path -Recurse -Force }
}

if ($Preview) {
    Write-Host 'Preview complete. Nothing was changed.' -ForegroundColor Green
} else {
    Write-Host 'Samples removed. Review the diff, then build and test the solution.' -ForegroundColor Green
}
