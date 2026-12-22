#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Re-brands this template to a new namespace/project prefix.

.DESCRIPTION
    Renames the IdentityServerProject and Sales application and test projects — namespaces, folders, project files,
    the solution file, and every textual reference — to a prefix you choose. The sample's type
    names, OAuth client IDs, Aspire resource names and page titles change with it. Also gives the
    generated instance its own identity so two instances generated from this template can run
    side by side: fresh UserSecretsId values, its own Data Protection application name, and its
    own SQL Server data volume. The name shown on its pages and in its emails
    (Accounts:ApplicationName) is set from the prefix too.

    EF Core migration history is preserved. Migrations, their .Designer.cs files, and the model
    snapshots are rewritten in place rather than regenerated, so existing schema upgrades stay
    reproducible and the reviewed migration bundles keep working.

    CI jobs that test the template itself are removed, because they need the original names. They sit
    between lines containing 'template:begin' and 'template:end'.

    To delete the sample applications instead, run scripts/remove-samples.ps1 before or after this.

    What this deliberately does NOT rename:
      * The AppHost and ServiceDefaults projects. They carry no domain identity to begin with,
        and leaving them alone keeps every path that points at them valid.
      * The IdentityDb / IdentityConfigDb / IdentityOperationalDb names. They are already
        generic. Instance isolation comes from the per-instance data volume instead, which is
        set explicitly in AppHost.cs so it is visible rather than emergent.

.PARAMETER NewPrefix
    The new prefix, in C# namespace form. For example 'Contoso.Identity' or 'AcmeAuth'.

.PARAMETER RepositoryRoot
    Repository to rewrite. Defaults to the repository containing this script. Point it at a copy
    to rehearse the rename somewhere disposable.

.PARAMETER HttpsPort
    Optional. Moves the identity server to this HTTPS port (default 7201), and updates everything
    that refers to it: the AppHost endpoint, the authority used by the sample applications, launch
    settings, tests and documentation.

    The other development ports stay fixed: the sample applications (7202-7204), the launch
    profiles' HTTP ports (7211-7214) and the Aspire dashboard. Change those by hand before running
    two instances at once.

.PARAMETER Preview
    Report every change that would be made and write nothing.

.PARAMETER Force
    Proceed even when the git working tree has uncommitted or untracked changes.

.EXAMPLE
    ./scripts/rename-template.ps1 -NewPrefix Contoso.Identity -Preview
    Shows what would change, touching nothing.

.EXAMPLE
    ./scripts/rename-template.ps1 -NewPrefix Contoso.Identity
    Performs the rename. Review with 'git diff', then build and test.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$NewPrefix,

    [string]$RepositoryRoot,

    [int]$HttpsPort = 0,

    [switch]$Preview,

    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$OldPrefix = 'IdentityServerProject'
$ProjectPattern = 'IdentityServerProject|(?<!\w)Sales(?=\.(?:Api|Web|Spa\.(?:Bff|Client)|Platform\.IntegrationTests)\b)'
# Every form the sample's name takes, each in a group that $Replacement answers in kind.
$TemplatePattern = @(
    "(?<project>$ProjectPattern|\bSales(?=\.slnx\b))"
    '(?<package>identityserverproject(?=-admin))'
    '(?<type>Sales(?=[A-Z_]))'      # SalesAuthPolicies, AddSalesSample
    '(?<text>\bSales\b)'            # page titles and display names
    '(?<variable>\bsales(?=[A-Z]))' # salesApi
    '(?<snake>\bsales(?=_))'
    # Client IDs, resource names, CSS classes, test hosts. Not \b: Seed__Clients__sales-web__Uri.
    '(?<package>(?<![A-Za-z0-9])sales(?=[-.]))'
) -join '|'
# Test fixtures here use 'sales' as arbitrary scope and client data, not as this product's name.
$FixturePattern = '^(tests[\\/](unit|integration)[\\/]IdentityServerProject\.Admin\.|src[\\/]IdentityServerProject[\\/]tests[\\/])'
# Parts of shared files that only make sense in the template, such as the CI jobs that rename it.
$TemplateOnlyPattern = '(?ms)^[^\n]*\btemplate:begin\b[^\n]*\n.*?^[^\n]*\btemplate:end\b[^\n]*(?:\n|\z)'
$DefaultHttpsPort = 7201
# The identity server's URL, its AppHost endpoint, and the port list in test-first-run.ps1.
# Never the bare number, which also turns up inside hashes and lockfiles.
$HttpsPortPattern = "(?<=localhost:|WithHttpsEndpoint\(\s*|\`$ports = @\()$DefaultHttpsPort\b"

# Directory names that never hold source worth rewriting. Matched per path segment at any depth,
# so a nested bin/ or obj/ is skipped as readily as one at the root.
#
# Every Get-ChildItem below passes -Force. On Unix a leading dot marks a file hidden, and without
# -Force PowerShell silently skips it — which meant .github/workflows/ci.yml was never rewritten
# and every renamed instance inherited a CI run pointing at the pre-rename solution. -Force makes
# .git itself enumerable too, so its entry in this list is load-bearing rather than decorative.
$ExcludedSegments = @(
    '.git', '.vs', '.vscode', '.idea', 'bin', 'obj', 'node_modules',
    'artifacts', '.artifacts', 'TestResults', 'BenchmarkDotNet.Artifacts',
    'Sales.PerformanceScan', 'Library', '.local'
)

$TextExtensions = @(
    '.cs', '.cshtml', '.razor', '.csproj', '.slnx', '.sln', '.slnf', '.props', '.targets',
    '.json', '.md', '.yml', '.yaml', '.ps1', '.sh', '.js', '.mjs', '.css', '.scss',
    '.html', '.xml', '.config', '.txt', '.sql', '.http', '.editorconfig', '.ts', '.tsx', '.py'
)

# Files that must not be rewritten even though their extension says otherwise. This script holds
# the old prefix as a literal; rewriting itself mid-run would corrupt it.
$ExcludedFileNames = @('rename-template.ps1', 'remove-samples.ps1', 'test-rename.ps1')

# Reserved words cannot appear as a namespace segment. Contextual keywords are legal and omitted.
$CSharpKeywords = @(
    'abstract', 'as', 'base', 'bool', 'break', 'byte', 'case', 'catch', 'char', 'checked',
    'class', 'const', 'continue', 'decimal', 'default', 'delegate', 'do', 'double', 'else',
    'enum', 'event', 'explicit', 'extern', 'false', 'finally', 'fixed', 'float', 'for',
    'foreach', 'goto', 'if', 'implicit', 'in', 'int', 'interface', 'internal', 'is', 'lock',
    'long', 'namespace', 'new', 'null', 'object', 'operator', 'out', 'override', 'params',
    'private', 'protected', 'public', 'readonly', 'ref', 'return', 'sbyte', 'sealed', 'short',
    'sizeof', 'stackalloc', 'static', 'string', 'struct', 'switch', 'this', 'throw', 'true',
    'try', 'typeof', 'uint', 'ulong', 'unchecked', 'unsafe', 'ushort', 'using', 'virtual',
    'void', 'volatile', 'while'
)

function Write-Step { param([string]$Message) Write-Host $Message -ForegroundColor Cyan }
function Write-Change { param([string]$Message) Write-Host "  $Message" }
function Write-Done { param([string]$Message) Write-Host $Message -ForegroundColor Green }

function Fail {
    param([string]$Message)
    Write-Host "rename-template: $Message" -ForegroundColor Red
    exit 1
}

# --------------------------------------------------------------------------------------------
# 1. Validate the prefix before touching anything.
#    Every check here runs before the first write, so an invalid name leaves the tree untouched.
# --------------------------------------------------------------------------------------------

if ($NewPrefix -notmatch '^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$') {
    Fail "'$NewPrefix' is not a valid C# namespace. Use dot-separated identifiers, e.g. 'Contoso.Identity'."
}

foreach ($segment in $NewPrefix.Split('.')) {
    if ($CSharpKeywords -contains $segment) {
        Fail "'$segment' is a C# reserved word and cannot be a namespace segment."
    }
}

if ($NewPrefix -eq $OldPrefix) {
    Fail "The new prefix is already '$OldPrefix'. Nothing to do."
}

if ($NewPrefix -like "*$OldPrefix*") {
    Fail "The new prefix must not contain '$OldPrefix' — the rewrite would be ambiguous."
}

if ($HttpsPort -ne 0 -and ($HttpsPort -lt 1024 -or $HttpsPort -gt 65535)) {
    Fail "-HttpsPort must be between 1024 and 65535."
}

# --------------------------------------------------------------------------------------------
# 2. Locate and sanity-check the repository.
# --------------------------------------------------------------------------------------------

if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) {
    $RepositoryRoot = Split-Path -Parent $PSScriptRoot
}
$Root = (Resolve-Path -LiteralPath $RepositoryRoot).Path

$HostProjectFile = Join-Path $Root "src/$OldPrefix/$OldPrefix.csproj"
if (-not (Test-Path -LiteralPath $HostProjectFile)) {
    Fail @"
'$Root' does not look like an un-renamed copy of this template — expected to find
src/$OldPrefix/$OldPrefix.csproj.
If you have already run this script, the rename is done; re-running it is not supported.
"@
}

if ((Test-Path -LiteralPath (Join-Path $Root '.git')) -and -not $Force -and -not $Preview) {
    Push-Location $Root
    try { $gitStatus = & git status --porcelain 2>$null } finally { Pop-Location }
    if ($LASTEXITCODE -eq 0 -and $gitStatus) {
        Fail @"
The git working tree has uncommitted or untracked changes. Commit or stash them first so the
rename lands as a reviewable diff, or pass -Force to proceed anyway.
"@
    }
}

# Docker volume names allow [a-zA-Z0-9][a-zA-Z0-9_.-]*; lowercase-with-hyphens is always safe.
$slug = ($NewPrefix -replace '[^A-Za-z0-9]+', '-').Trim('-').ToLowerInvariant()
if (-not $slug) { $slug = 'app' }
$VolumeName = "$slug-sqlserver-data"
$displayName = $NewPrefix.Replace('.', ' ')
$typeName = $NewPrefix.Replace('.', '')
$variableName = $typeName.Substring(0, 1).ToLowerInvariant() + $typeName.Substring(1)

# One pass over the original text, so a prefix that itself contains 'Sales' is never rewritten twice.
$Replacement = [System.Text.RegularExpressions.MatchEvaluator] {
    param($match)
    $groups = $match.Groups
    if ($groups['project'].Success) { return $NewPrefix }
    if ($groups['package'].Success) { return $slug }
    if ($groups['type'].Success) { return $typeName }
    if ($groups['variable'].Success) { return $variableName }
    if ($groups['snake'].Success) { return $slug.Replace('-', '_') }
    return $displayName
}

# Named for the original sample domain. The content pass updates references to it, and step 5
# renames the file.
$SolutionFile = Get-ChildItem -LiteralPath $Root -File -Force -Filter '*.slnx' |
    Select-Object -First 1
$OldSolutionName = if ($null -ne $SolutionFile) { $SolutionFile.Name } else { $null }

$mode = if ($Preview) { 'PREVIEW — no files will be written' } else { 'applying changes' }
Write-Step "Renaming '$OldPrefix' and Sales projects to '$NewPrefix' in $Root ($mode)"

# Plan moves before writing any content. A target such as Sales.Api could otherwise
# overwrite or collide with a project that has yet to move.
$moves = foreach ($item in Get-ChildItem -LiteralPath $Root -Recurse -Force) {
    if ($item.Name -cnotmatch "$ProjectPattern|Sales(?=[A-Z])") { continue }
    $relative = [IO.Path]::GetRelativePath($Root, $item.FullName)
    if (($relative -split '[\\/]') | Where-Object { $_ -in $ExcludedSegments }) { continue }
    $newName = [regex]::Replace($item.Name, $TemplatePattern, $Replacement)
    if ($newName -ceq $item.Name) { continue }
    $target = Join-Path (Split-Path -Parent $item.FullName) $newName
    if (Test-Path -LiteralPath $target) { Fail "Rename target already exists: $target" }
    [pscustomobject]@{ Path = $item.FullName; Relative = $relative; Name = $newName }
}

# --------------------------------------------------------------------------------------------
# 3. Rewrite file contents.
# --------------------------------------------------------------------------------------------

function Test-ShouldProcess {
    param([System.IO.FileInfo]$File)

    if ($ExcludedFileNames -contains $File.Name) { return $false }
    if ($File.Name -ne '.gitignore' -and $TextExtensions -notcontains $File.Extension.ToLowerInvariant()) { return $false }

    $relative = $File.FullName.Substring($Root.Length).TrimStart([char]'/', [char]'\')
    foreach ($segment in $relative -split '[\\/]') {
        if ($ExcludedSegments -contains $segment) { return $false }
    }
    return $true
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$rewritten = 0

Write-Step 'Rewriting file contents'
foreach ($file in Get-ChildItem -LiteralPath $Root -Recurse -File -Force) {
    if (-not (Test-ShouldProcess -File $file)) { continue }

    $original = [System.IO.File]::ReadAllText($file.FullName)
    $content = $original

    $relativePath = [IO.Path]::GetRelativePath($Root, $file.FullName)
    $pattern = if ($relativePath -match $FixturePattern) { "(?<project>$ProjectPattern|\bSales(?=\.slnx\b))" } else { $TemplatePattern }
    $content = [regex]::Replace($content, $TemplateOnlyPattern, '')
    $content = [regex]::Replace($content, $pattern, $Replacement)

    # Every reference moves together. Moving only the endpoint leaves the sample applications
    # requesting tokens from a port nothing listens on.
    if ($HttpsPort -ne 0) {
        $content = $content -replace $HttpsPortPattern, "$HttpsPort"
    }

    if ($content -cne $original) {
        $rewritten++
        $relative = $file.FullName.Substring($Root.Length).TrimStart([char]'/', [char]'\')
        Write-Verbose "  $relative"
        if (-not $Preview) {
            [System.IO.File]::WriteAllText($file.FullName, $content, $utf8NoBom)
        }
    }
}
Write-Change "$rewritten file(s) contain template references"
if ($HttpsPort -ne 0) { Write-Change "identity server HTTPS port $DefaultHttpsPort -> $HttpsPort" }

# --------------------------------------------------------------------------------------------
# 4. Give this instance its own identity.
# --------------------------------------------------------------------------------------------

Write-Step 'Assigning per-instance identity'

# Fresh user-secret stores. Without this, every instance generated from the template reads and
# writes the same secrets on a developer machine.
$secretsUpdated = 0
foreach ($projectFile in Get-ChildItem -LiteralPath $Root -Recurse -File -Force -Filter '*.csproj') {
    $relative = $projectFile.FullName.Substring($Root.Length).TrimStart([char]'/', [char]'\')
    $skip = $false
    foreach ($segment in $relative -split '[\\/]') {
        if ($ExcludedSegments -contains $segment) { $skip = $true; break }
    }
    if ($skip) { continue }

    $content = [System.IO.File]::ReadAllText($projectFile.FullName)
    if ($content -match '<UserSecretsId>.*?</UserSecretsId>') {
        $newId = [Guid]::NewGuid().ToString()
        $updated = $content -replace '<UserSecretsId>.*?</UserSecretsId>', "<UserSecretsId>$newId</UserSecretsId>"
        $secretsUpdated++
        Write-Change "$relative -> UserSecretsId $newId"
        if (-not $Preview) {
            [System.IO.File]::WriteAllText($projectFile.FullName, $updated, $utf8NoBom)
        }
    }
}
if ($secretsUpdated -eq 0) { Write-Change 'no UserSecretsId entries found' }

# The name people see on every page and in emails. The step above leaves it alone, because
# 'IdentityServer' on its own is Duende's product name everywhere else.
$settingsFile = Join-Path $Root "src/$OldPrefix/appsettings.json"
$content = [System.IO.File]::ReadAllText($settingsFile)
$updated = $content -replace '(?<="ApplicationName":\s*")[^"]*', $displayName
if ($updated -ne $content) {
    Write-Change "src/$OldPrefix/appsettings.json -> application name '$displayName'"
    if (-not $Preview) { [System.IO.File]::WriteAllText($settingsFile, $updated, $utf8NoBom) }
}

# A named data volume, so two generated instances do not share one SQL Server data directory.
# Left unnamed, Aspire derives the name from the AppHost project — which this script does not
# rename, so both instances would land on the same volume and the same databases.
$appHostFile = Join-Path $Root 'src/AppHost/AppHost.cs'
if (Test-Path -LiteralPath $appHostFile) {
    $content = [System.IO.File]::ReadAllText($appHostFile)
    $updated = $content -replace '\.WithDataVolume\(\s*\)', ".WithDataVolume(`"$VolumeName`")"
    if ($updated -ne $content) {
        Write-Change "src/AppHost/AppHost.cs -> data volume '$VolumeName'"
        if (-not $Preview) { [System.IO.File]::WriteAllText($appHostFile, $updated, $utf8NoBom) }
    }
}

# --------------------------------------------------------------------------------------------
# 5. Rename files, then directories.
#    Deepest paths first, so renaming a parent never invalidates a queued child path.
# --------------------------------------------------------------------------------------------

Write-Step 'Renaming files and directories'

foreach ($move in $moves | Sort-Object { $_.Path.Length } -Descending) {
    Write-Change "$($move.Relative) -> $($move.Name)"
    if (-not $Preview) {
        Rename-Item -LiteralPath $move.Path -NewName $move.Name
    }
}

# The solution file carries the old sample domain's name rather than the project prefix.
if ($null -ne $OldSolutionName -and $OldSolutionName -ne "$NewPrefix.slnx") {
    Write-Change "$OldSolutionName -> $NewPrefix.slnx"
    if (-not $Preview) {
        Rename-Item -LiteralPath (Join-Path $Root $OldSolutionName) -NewName "$NewPrefix.slnx"
    }
}

# --------------------------------------------------------------------------------------------
# 6. Report.
# --------------------------------------------------------------------------------------------

Write-Host ''
if ($Preview) {
    Write-Done 'Preview complete. Nothing was written. Re-run without -Preview to apply.'
} else {
    Write-Done "Renamed to '$NewPrefix'."
    Write-Host ''
    Write-Host 'Next steps:' -ForegroundColor Cyan
    Write-Host "  1. dotnet build $NewPrefix.slnx"
    Write-Host "  2. dotnet test $NewPrefix.slnx"
    Write-Host '  3. Set the AppHost user secrets listed in README.md (the previous ones do not carry over).'
    Write-Host '  4. Review the diff before committing.'
}
