#Requires -Version 5.1
<#
.SYNOPSIS
  Build the CAB portable Windows x64 release package.

.DESCRIPTION
  Produces dist\cab-<Version>-win-x64.zip and dist\SHA256SUMS.txt.

  The package is laid out so that an unpacked folder is usable immediately:

    cab-<Version>-win-x64\
      app\                        Desktop (WPF), self-contained win-x64
      cli\                        CLI, self-contained win-x64 (no .NET needed)
      cli-framework-dependent\    CLI, framework-dependent (needs .NET 8 Desktop Runtime)
      engine\                     reviewed recovery engine (manifest + 3 scripts)
      skill\windows-proxy-doctor\ Agent Skill (MIT)
      cab-doctor.ps1              read-only diagnosis (PowerShell)
      diag-contract.ps1           shared diagnostic contract for cab-doctor.ps1
      README.md  LICENSE  NOTICE  THIRD-PARTY-NOTICES.md
      SHA256SUMS.txt              one line per packaged file

  Why each app carries its own engine\: ProxyDoctor.Core\EnginePackage.cs resolves
  the engine only from AppContext.BaseDirectory\engine\ in a Release build. The
  package-root engine\ is the canonical reviewed copy; app\engine\, cli\engine\
  and cli-framework-dependent\engine\ are byte-identical copies that the programs
  actually load. The script verifies they are identical instead of assuming it.

  Nothing private is ever assembled: the only files copied are the publish
  outputs above plus the named documents. See release\Test-Release.ps1 for the
  independent scan and install acceptance.

.EXAMPLE
  pwsh -File .\release\Build-Release.ps1

.EXAMPLE
  pwsh -File .\release\Build-Release.ps1 -Version 1.3.0-preview.3 -SkipBuild
#>
[CmdletBinding()]
param(
    # Release label; also the zip name. Keep the Desktop assembly version in mind.
    [string] $Version = '1.3.0-preview.3',

    # Staging lives outside the repository on purpose: publish output, the
    # composed package and the zip are never built inside the checkout.
    [string] $StagingRoot = (Join-Path $env:SystemDrive 'cab-release-build'),

    # Reuse publish output already present in $StagingRoot.
    [switch] $SkipBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
# F83 PRE-BUILD GATE: freeze the source commit before anything is built and refuse a
# dirty tree. This must be defined before BUILD-INFO references it.
$preBuildSha = ([string](& git -C $repoRoot rev-parse HEAD 2>$null)).Trim()
if (-not $preBuildSha) { throw 'F83: cannot determine the source commit before building; refusing to start.' }
$preBuildDirty = @(& git -C $repoRoot status --porcelain 2>$null | Where-Object { $_ })
if ($preBuildDirty.Count -gt 0 -and -not $AllowDirtySource) {
    throw ('F83: refusing to build a release from a dirty tree (' + $preBuildDirty.Count + ' file(s), e.g. ' + $preBuildDirty[0] + ').')
}
Write-Host ('frozen source  : ' + $preBuildSha + $(if ($preBuildDirty.Count) { '  (DIRTY, allowed)' } else { '  (clean)' }))
$desktopProject = Join-Path $repoRoot 'desktop\src\ProxyDoctor.Desktop\ProxyDoctor.Desktop.csproj'
$cliProject = Join-Path $repoRoot 'desktop\src\ProxyDoctor.Cli\ProxyDoctor.Cli.csproj'
$diagTools = Join-Path $repoRoot 'proxy_v4\tools'
$skillSource = Join-Path $repoRoot 'skills\windows-proxy-doctor'

$packageName = "cab-$Version-win-x64"
$packageRoot = Join-Path $StagingRoot 'package'
$packageDir = Join-Path $packageRoot $packageName
$distDir = Join-Path $repoRoot 'dist'
$zipPath = Join-Path $distDir "$packageName.zip"

# Debug symbols are not part of a user-facing package.
$publishCommon = @(
    '-c', 'Release',
    '-p:DebugType=None',
    '-p:DebugSymbols=false',
    '-p:GenerateDocumentationFile=false',
    '--nologo'
)

function Write-Step {
    param([string] $Text)
    Write-Host ''
    Write-Host "==> $Text" -ForegroundColor Cyan
}

function Assert-Path {
    param([string] $Path, [string] $What)
    if (-not (Test-Path -LiteralPath $Path)) {
        throw "$What not found: $Path"
    }
}

function Invoke-DotnetPublish {
    param([string] $Project, [string] $Output, [string[]] $Extra)

    if (Test-Path -LiteralPath $Output) { Remove-Item -LiteralPath $Output -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $Output | Out-Null

    $arguments = @('publish', $Project) + $publishCommon + @('-o', $Output) + $Extra
    Write-Host ("dotnet " + ($arguments -join ' ')) -ForegroundColor DarkGray
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }
}

function Get-TreeHashLines {
    param([string] $Root, [string] $ExcludeRelative)

    $lines = New-Object System.Collections.Generic.List[string]
    $files = Get-ChildItem -LiteralPath $Root -Recurse -File -Force |
        Sort-Object -Property FullName
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($Root.Length + 1).Replace('\', '/')
        if ($ExcludeRelative -and $relative -eq $ExcludeRelative) { continue }
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        $lines.Add("$hash  $relative")
    }
    return $lines
}

function Get-DirectorySize {
    param([string] $Path)
    if (-not (Test-Path -LiteralPath $Path)) { return 0 }
    return (Get-ChildItem -LiteralPath $Path -Recurse -File -Force | Measure-Object -Property Length -Sum).Sum
}

function Format-Megabytes {
    param([long] $Bytes)
    return ('{0:N2} MB' -f ($Bytes / 1MB))
}

Write-Step "CAB release build $Version"
Write-Host "repo      : $repoRoot"
Write-Host "staging   : $StagingRoot"
Write-Host "package   : $packageDir"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'dotnet is not on PATH; install the .NET 8 SDK first.'
}
Write-Host ("dotnet    : " + (& dotnet --version))

foreach ($path in @($desktopProject, $cliProject, $diagTools, $skillSource)) { Assert-Path $path 'required source' }

# ---------------------------------------------------------------------------
# 1. publish
# ---------------------------------------------------------------------------
$publishDesktop = Join-Path $StagingRoot 'desktop'
$publishCliSelfContained = Join-Path $StagingRoot 'cli-sc'
$publishCliFramework = Join-Path $StagingRoot 'cli-fd'

if ($SkipBuild) {
    Write-Step 'skip publish (-SkipBuild): reusing existing staging output'
    Assert-Path $publishDesktop 'staged Desktop publish'
    Assert-Path $publishCliSelfContained 'staged self-contained CLI publish'
    Assert-Path $publishCliFramework 'staged framework-dependent CLI publish'
}
else {
    Write-Step 'publish Desktop (self-contained win-x64)'
    Invoke-DotnetPublish -Project $desktopProject -Output $publishDesktop `
        -Extra @('-r', 'win-x64', '--self-contained', 'true')

    Write-Step 'publish CLI (self-contained win-x64)'
    Invoke-DotnetPublish -Project $cliProject -Output $publishCliSelfContained `
        -Extra @('-r', 'win-x64', '--self-contained', 'true')

    Write-Step 'publish CLI (framework-dependent)'
    Invoke-DotnetPublish -Project $cliProject -Output $publishCliFramework `
        -Extra @('-r', 'win-x64', '--self-contained', 'false')
}

foreach ($path in @($publishDesktop, $publishCliSelfContained, $publishCliFramework)) {
    Assert-Path (Join-Path $path 'engine\engine-manifest.json') 'generated engine manifest in publish output'
}

# ---------------------------------------------------------------------------
# 2. compose
# ---------------------------------------------------------------------------
Write-Step 'compose package folder'
if (Test-Path -LiteralPath $packageDir) { Remove-Item -LiteralPath $packageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $packageDir | Out-Null

$appTarget = Join-Path $packageDir 'app'
$cliTarget = Join-Path $packageDir 'cli'
$cliFrameworkTarget = Join-Path $packageDir 'cli-framework-dependent'
$engineTarget = Join-Path $packageDir 'engine'
$skillTarget = Join-Path $packageDir 'skill\windows-proxy-doctor'

foreach ($pair in @(
        @($publishDesktop, $appTarget, 'Desktop'),
        @($publishCliSelfContained, $cliTarget, 'CLI (self-contained)'),
        @($publishCliFramework, $cliFrameworkTarget, 'CLI (framework-dependent)'))) {
    Write-Host ("copy " + $pair[2] + " -> " + $pair[1].Substring($packageDir.Length + 1))
    Copy-Item -LiteralPath $pair[0] -Destination $pair[1] -Recurse -Force
}

# Canonical engine copy at the package root, taken from the reviewed publish output.
Copy-Item -LiteralPath (Join-Path $appTarget 'engine') -Destination $engineTarget -Recurse -Force
Write-Host 'copy engine (from app\engine) -> engine'

foreach ($tool in @('cab-doctor.ps1', 'diag-contract.ps1', 'perf-report.ps1', 'path-report.ps1', 'webrtc-probe.ps1', 'stun-egress-probe.py')) {
    Copy-Item -LiteralPath (Join-Path $diagTools $tool) -Destination (Join-Path $packageDir $tool) -Force
    Write-Host "copy $tool -> $tool"
}

Copy-Item -LiteralPath $skillSource -Destination $skillTarget -Recurse -Force
Write-Host 'copy skill\windows-proxy-doctor'

$documents = @(
    @('release\README-release.md', 'README.md'),
    @('LICENSE', 'LICENSE'),
    @('NOTICE', 'NOTICE'),
    @('THIRD-PARTY-NOTICES.md', 'THIRD-PARTY-NOTICES.md')
)
foreach ($document in $documents) {
    $source = Join-Path $repoRoot $document[0]
    Assert-Path $source 'package document'
    Copy-Item -LiteralPath $source -Destination (Join-Path $packageDir $document[1]) -Force
    Write-Host ("copy " + $document[0] + " -> " + $document[1])
}

# The three engine copies must be byte-identical; a drift here would make the
# root engine\ a different thing than the one the programs actually load.
Write-Step 'verify every packaged engine copy matches the canonical one'
$canonical = Get-TreeHashLines -Root $engineTarget
foreach ($copy in @($appTarget, $cliTarget, $cliFrameworkTarget)) {
    $candidate = Get-TreeHashLines -Root (Join-Path $copy 'engine')
    if (@($candidate).Count -ne @($canonical).Count) {
        throw ("engine file count differs under " + $copy)
    }
    foreach ($line in $canonical) {
        if ($candidate -notcontains $line) {
            throw ("engine copy under " + $copy + " differs: " + $line)
        }
    }
    Write-Host ("ok  " + $copy.Substring($packageDir.Length + 1) + "\engine")
}

# ---------------------------------------------------------------------------
# 3. per-file manifest inside the package
# ---------------------------------------------------------------------------
# IN-PACKAGE BUILD-INFO: written before the manifest is computed so its own hash is
# included. It cannot contain the zip hash (a file cannot contain its own artifact hash);
# the zip hash lives in dist\BUILD-INFO.json next to the artifact.
$toolchain = [ordered]@{
    powershell = $PSVersionTable.PSVersion.ToString()
    dotnet     = ([string](& dotnet --version 2>$null)).Trim()
    git        = ([string](& git --version 2>$null)).Trim()
    os         = [System.Environment]::OSVersion.VersionString
}
$inInfo = [ordered]@{
    product   = 'CAB'
    version   = $Version
    sourceSha = $preBuildSha
    sourceDirty = [bool]($preBuildDirty.Count -gt 0)
    builtAt   = [datetimeoffset]::Now.ToString('o')
    toolchain = $toolchain
    scope     = 'This file describes the build inputs. It cannot contain the artifact hash.'
}
Set-Content -LiteralPath (Join-Path $packageDir 'BUILD-INFO.json') -Value ($inInfo | ConvertTo-Json -Depth 5) -Encoding UTF8
Write-Host 'write BUILD-INFO.json (in package)'
Write-Step 'write package SHA256SUMS.txt (one line per file)'
$packageHashes = Get-TreeHashLines -Root $packageDir -ExcludeRelative 'SHA256SUMS.txt'
$manifestPath = Join-Path $packageDir 'SHA256SUMS.txt'
Set-Content -LiteralPath $manifestPath -Value $packageHashes -Encoding ASCII
Write-Host ("lines: " + @($packageHashes).Count)

# ---------------------------------------------------------------------------
# 4. zip
# ---------------------------------------------------------------------------
Write-Step 'create zip'
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

# bsdtar writes forward-slash entries, which every unzip tool accepts. The explicit
# deflate option matters: `tar -a -f x.zip` stores without compressing, which would
# turn a ~230 MB payload into a ~230 MB download. Compress-Archive is the fallback
# when tar.exe is unavailable.
$tar = Get-Command tar.exe -ErrorAction SilentlyContinue
if ($tar) {
    & $tar.Source -c -f $zipPath --format zip --options 'zip:compression=deflate' -C $packageRoot $packageName
    if ($LASTEXITCODE -ne 0) { throw "tar failed with exit code $LASTEXITCODE" }
}
else {
    Write-Warning 'tar.exe not found; falling back to Compress-Archive (slower).'
    Compress-Archive -Path (Join-Path $packageRoot '*') -DestinationPath $zipPath -CompressionLevel Optimal -Force
}

# ---------------------------------------------------------------------------
# 5. dist-level manifest
# ---------------------------------------------------------------------------
Write-Step 'write dist\SHA256SUMS.txt'
$distHashes = Get-TreeHashLines -Root $distDir -ExcludeRelative 'SHA256SUMS.txt'
Set-Content -LiteralPath (Join-Path $distDir 'SHA256SUMS.txt') -Value $distHashes -Encoding ASCII
$distHashes | Write-Host

# ---------------------------------------------------------------------------
# 6. summary
# ---------------------------------------------------------------------------
$zipBytes = (Get-Item -LiteralPath $zipPath).Length
Write-Step 'summary'
Write-Host ("package folder : " + (Format-Megabytes (Get-DirectorySize $packageDir)) + "  (" + (Get-ChildItem -LiteralPath $packageDir -Recurse -File -Force).Count + " files)")
Write-Host ("app\           : " + (Format-Megabytes (Get-DirectorySize $appTarget)))
Write-Host ("cli\           : " + (Format-Megabytes (Get-DirectorySize $cliTarget)))
Write-Host ("cli-framework-dependent\ : " + (Format-Megabytes (Get-DirectorySize $cliFrameworkTarget)))
Write-Host ("zip            : " + $zipPath + "  " + (Format-Megabytes $zipBytes) + " (" + $zipBytes + " bytes)")
Write-Host ("sha256         : " + (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash)

[pscustomobject]@{
    Version = $Version
    PackageDir = $packageDir
    ZipPath = $zipPath
    ZipBytes = $zipBytes
    ZipSha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    PackageFileCount = $packageHashes.Count
} | Format-List
# ---------------------------------------------------------------------------
# F83: bind the artifact to an exact source commit, version and hash. The record sits
# next to the zip (it cannot live inside it - a file cannot contain its own hash).
$sourceSha = ([string](& git -C $repoRoot rev-parse HEAD 2>$null)).Trim()
if (-not $sourceSha) { throw 'F83: cannot determine the source commit SHA; refusing to ship an unbound package.' }
$dirty = @(& git -C $repoRoot status --porcelain 2>$null | Where-Object { $_ })
$artifact = [ordered]@{
    product       = 'CAB'
    version       = $Version
    sourceSha     = $sourceSha
    sourceDirty   = ($dirty.Count -gt 0)
    builtAt       = [datetimeoffset]::Now.ToString('o')
    packageFile   = (Split-Path -Leaf $zipPath)
    packageSha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    packageBytes  = $zipBytes
    packageFiles  = $packageHashes.Count
}
$infoPath = Join-Path (Split-Path -Parent $zipPath) 'BUILD-INFO.json'
Set-Content -LiteralPath $infoPath -Value ($artifact | ConvertTo-Json -Depth 4) -Encoding UTF8
Write-Host ('source sha     : ' + $sourceSha + $(if ($dirty.Count) { '  (working tree DIRTY - ' + $dirty.Count + ' files)' } else { '  (clean)' }))
Write-Host ('build info     : ' + $infoPath)
if ($dirty.Count) { Write-Warning 'F83: the working tree is dirty; this artifact does not correspond to a clean commit.' }