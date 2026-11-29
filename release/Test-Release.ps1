#Requires -Version 5.1
<#
.SYNOPSIS
  Independent acceptance test for an unpacked CAB release package.

.DESCRIPTION
  Runs against a package that was unzipped somewhere OUTSIDE the repository and
  checks, in order:

    1. every file matches SHA256SUMS.txt
    2. release-artifact security scan (forbidden names, plaintext credentials)
    3. cli\proxy-doctor.exe --engine-check  (ok, engineRoot, allowRepositorySearch=false)
    4. cli\proxy-doctor.exe --demo
    5. cli\proxy-doctor.exe --isolated-recovery
    6. tamper refusal: delete an engine file, then flip one byte, each refused
       with a non-zero exit, then restored and re-verified

  Tampering happens inside the package and is always undone from a backup taken
  first; the script re-hashes afterwards and fails if restoration is imperfect.

  The scan never prints matched content: it reports counts and file names only.

.EXAMPLE
  pwsh -File .\release\Test-Release.ps1 -PackageDir D:\cab-release-test\cab-1.3.0-preview.1-win-x64
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $PackageDir,

    # Leave the tampered files in place (debug only; the package stays broken).
    [switch] $KeepTampered,

    # Also scan well-known binary extensions for the name rules. Content rules
    # only ever apply to text files, because a framework DLL can legitimately
    # contain the word "password".
    [string] $ReportPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:results = New-Object System.Collections.Generic.List[object]
$script:report = New-Object System.Collections.Generic.List[string]

function Add-Line {
    param([string] $Text = '')
    $script:report.Add($Text)
    Write-Host $Text
}

function Add-Result {
    param([string] $Name, [bool] $Pass, [string] $Detail = '')
    $script:results.Add([pscustomobject]@{ Name = $Name; Pass = $Pass; Detail = $Detail })
    $mark = if ($Pass) { 'PASS' } else { 'FAIL' }
    Write-Host ("  [{0}] {1}{2}" -f $mark, $Name, $(if ($Detail) { " -> $Detail" } else { '' }))
}

function Invoke-Cli {
    param([string] $Exe, [string] $Argument, [string] $Stdin = $null)

    # stderr carries a usage note on every run; only stdout is the payload.
    # Windows PowerShell turns a native program's stderr into error records, and
    # $ErrorActionPreference = 'Stop' would make that terminate the script, so the
    # preference is relaxed for the duration of the call only.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($null -ne $Stdin) {
            # The recovery entry requires a person-bound phrase on stdin. Feeding it here
            # keeps the security property; the test only supplies the phrase it was shown.
            $stdout = $Stdin | & $Exe $Argument 2>$null
        }
        else {
            $stdout = & $Exe $Argument 2>$null
        }
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previous
    }
    return [pscustomobject]@{
        ExitCode = $code
        Text = ($stdout | Out-String)
    }
}

# ---------------------------------------------------------------------------
# 0. sanity
# ---------------------------------------------------------------------------
$PackageDir = (Resolve-Path -LiteralPath $PackageDir).Path
$cliExe = Join-Path $PackageDir 'cli\proxy-doctor.exe'
# Tamper with the engine the CLI actually loads. ProxyDoctor.Core resolves
# AppContext.BaseDirectory\engine, i.e. cli\engine for this executable; the
# package-root engine\ is a documented copy, not a load path.
$engineDir = Join-Path $PackageDir 'cli\engine'
$libFile = Join-Path $engineDir 'proxy_v4\lib\V4.ps1'
$rollbackFile = Join-Path $engineDir 'proxy_v4\rollback-v4.ps1'
$sumsFile = Join-Path $PackageDir 'SHA256SUMS.txt'

Add-Line "CAB release acceptance"
Add-Line ("package : " + $PackageDir)
Add-Line ("host    : " + [Environment]::OSVersion.VersionString)
Add-Line ("dotnet  : " + (& dotnet --version 2>&1))
Add-Line ''

foreach ($required in @($cliExe, $libFile, $rollbackFile, $sumsFile)) {
    if (-not (Test-Path -LiteralPath $required)) { throw "package is incomplete, missing: $required" }
}

# ---------------------------------------------------------------------------
# 1. hash verification against the packaged manifest
# ---------------------------------------------------------------------------
Add-Line '1. package SHA256SUMS.txt verification'
$checked = 0
$mismatched = New-Object System.Collections.Generic.List[string]
foreach ($line in Get-Content -LiteralPath $sumsFile) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $parts = $line -split '  ', 2
    if ($parts.Count -ne 2) { $mismatched.Add("malformed line: $line"); continue }
    $expected = $parts[0]
    $relative = $parts[1]
    $full = Join-Path $PackageDir $relative
    if (-not (Test-Path -LiteralPath $full)) { $mismatched.Add("$relative (missing)"); continue }
    $actual = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash
    $checked++
    if ($actual -ne $expected) { $mismatched.Add($relative) }
}
Add-Result 'all packaged files match SHA256SUMS.txt' ($mismatched.Count -eq 0) ("$checked files checked, " + $mismatched.Count + ' mismatched')
# F80 INTEGRITY
$f80Reg = @{}; $f80Dup = 0; $f80Bad = 0
foreach ($line in Get-Content -LiteralPath $sumsFile) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $parts = $line -split '  ', 2
    if ($parts.Count -ne 2) { continue }
    $rel = ($parts[1].Trim() -replace '\\', '/')
    if ($rel -match '(^|/)\.\.(/|$)' -or $rel -match '^[A-Za-z]:' -or $rel.StartsWith('/')) { $f80Bad++; continue }
    $key = $rel.ToLowerInvariant()
    if ($f80Reg.ContainsKey($key)) { $f80Dup++ } else { $f80Reg[$key] = $true }
}
$f80Root = [System.IO.Path]::GetFullPath($PackageDir).TrimEnd('\', '/')
$f80OnDisk = @(Get-ChildItem -LiteralPath $f80Root -Recurse -File -Force | ForEach-Object {
        $_.FullName.Substring($f80Root.Length).TrimStart('\', '/').Replace('\', '/').ToLowerInvariant() })
$f80Extra = @($f80OnDisk | Where-Object { $_ -ne 'sha256sums.txt' -and -not $f80Reg.ContainsKey($_) })
Add-Result 'F80: no unregistered files' ($f80Extra.Count -eq 0) (($f80Extra | Select-Object -First 5) -join ', ')
Add-Result 'F80: no duplicate manifest entries' ($f80Dup -eq 0) ("$f80Dup duplicate(s)")
Add-Result 'F80: no escaping or absolute paths' ($f80Bad -eq 0) ("$f80Bad suspicious")
foreach ($item in $mismatched) { Add-Line ("    MISMATCH " + $item) }
Add-Line ''

# ---------------------------------------------------------------------------
# 2. release-artifact security scan
# ---------------------------------------------------------------------------
Add-Line '2. release-artifact security scan'

$forbiddenDirectoryNames = @('backup', 'logs', 'evidence', '.git')
$forbiddenFileNames = @('settings.json', 'owner.json')
$forbiddenExtensions = @('.log')
$textExtensions = @('.ps1', '.psm1', '.md', '.txt', '.json', '.xml', '.config', '.yml', '.yaml',
                     '.cs', '.js', '.html', '.css', '.manifest', '.targets', '.props', '.sln',
                     '.csproj', '.gitignore', '.gitattributes')

# Rule U: a literal username:password pair inside a proxy URI, e.g.
#   socks5://someone:secret@host   (a real plaintext credential)
# The char classes exclude whitespace, '/', '@' and the '<', '>' used for
# placeholders, so scheme://host:port and scheme://<user>@host do not match.
$uriCredentialRule = '(?i)\b(socks5h?|socks4a?|https?)://[^\s/@<>:$]+:[^\s/@<>]+@'
# Rule P: a password key assigned a literal value, e.g.
#   password: hunter2    password="hunter2"    "pwd":"hunter2"
# A variable, a masked placeholder (***) or a <placeholder> is a structural key,
# not a plaintext secret; \b keeps ALL_PASS: and bypass= out of the result.
$passwordLiteralRule = '(?i)\b(password|passwd|pwd)\b[''"]?\s*[:=]\s*[''"]?[^\s$''"<>{}*]'

$nameHits = New-Object System.Collections.Generic.List[string]
$uriHits = New-Object System.Collections.Generic.List[string]
$passwordHits = New-Object System.Collections.Generic.List[string]
$textScanned = 0
$binarySkipped = 0

foreach ($entry in Get-ChildItem -LiteralPath $PackageDir -Recurse -Force) {
    $relative = $entry.FullName.Substring($PackageDir.Length + 1)
    if ($entry.PSIsContainer) {
        if ($forbiddenDirectoryNames -contains $entry.Name) { $nameHits.Add("$relative (directory)") }
        continue
    }
    if ($forbiddenFileNames -contains $entry.Name) { $nameHits.Add($relative) }
    if ($forbiddenExtensions -contains $entry.Extension.ToLowerInvariant()) { $nameHits.Add($relative) }
}

foreach ($file in Get-ChildItem -LiteralPath $PackageDir -Recurse -Force -File) {
    $relative = $file.FullName.Substring($PackageDir.Length + 1)
    $extension = $file.Extension.ToLowerInvariant()
    if ($textExtensions -notcontains $extension) { $binarySkipped++; continue }
    $textScanned++
    $content = Get-Content -LiteralPath $file.FullName -Raw -ErrorAction SilentlyContinue
    if ($null -eq $content) { continue }
    if ($content -match $uriCredentialRule) { $uriHits.Add($relative) }
    if ($content -match $passwordLiteralRule) { $passwordHits.Add($relative) }
}

Add-Line ("  files scanned for names      : " + (Get-ChildItem -LiteralPath $PackageDir -Recurse -Force -File).Count)
Add-Line ("  text files content-scanned   : " + $textScanned)
Add-Line ("  binary files (names only)    : " + $binarySkipped)
Add-Line ("  forbidden name hits          : " + $nameHits.Count + "  (settings.json, owner.json, backup\, logs\, evidence\, .git, *.log)")
foreach ($hit in $nameHits) { Add-Line ("    HIT " + $hit) }
Add-Line ("  literal userinfo in a URI    : " + $uriHits.Count + "  (scheme://user:pass@)")
foreach ($hit in $uriHits) { Add-Line ("    HIT " + $hit) }
Add-Line ("  literal password assignment  : " + $passwordHits.Count + "  (password: <literal>, variables and placeholders excluded)")
foreach ($hit in $passwordHits) { Add-Line ("    HIT " + $hit) }
Add-Line '  matched content is never printed, only the file names above.'
Add-Result 'no forbidden names in the package' ($nameHits.Count -eq 0)
Add-Result 'no plaintext credentials in the package' (($uriHits.Count + $passwordHits.Count) -eq 0)
Add-Line ''

# ---------------------------------------------------------------------------
# 3. engine check from the unpacked folder
# ---------------------------------------------------------------------------
Add-Line '3. cli\proxy-doctor.exe --engine-check'
$engineCheck = Invoke-Cli -Exe $cliExe -Argument '--engine-check'
Add-Line $engineCheck.Text.TrimEnd()
$engineJson = $null
try { $engineJson = $engineCheck.Text | ConvertFrom-Json } catch { }
$okEngine = ($engineCheck.ExitCode -eq 0) -and $engineJson -and ($engineJson.ok -eq $true)
Add-Result '--engine-check exits 0 with ok=true' ([bool]$okEngine) ("exit=" + $engineCheck.ExitCode)

if ($engineJson) {
    # Strict boundary: normalise both paths and append a separator, so a sibling folder
    # whose name merely shares a prefix (…\pkg vs …\pkg-evil) cannot pass.
    $bndPkg = [System.IO.Path]::GetFullPath($PackageDir).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    $bndRoot = if ($engineJson.engineRoot) { [System.IO.Path]::GetFullPath([string]$engineJson.engineRoot).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar } else { '' }
    $rootOk = [bool]($bndRoot -and $bndRoot.StartsWith($bndPkg, [StringComparison]::OrdinalIgnoreCase))
    Add-Result 'engineRoot points inside the unpacked folder' ([bool]$rootOk) $engineJson.engineRoot
    Add-Result 'allowRepositorySearch is false' ($engineJson.allowRepositorySearch -eq $false) ("allowRepositorySearch=" + $engineJson.allowRepositorySearch)
    Add-Result 'engine reports 3 manifest-verified files' (@($engineJson.files).Count -eq 3) ("files=" + @($engineJson.files).Count)
    Add-Result 'engine version matches this build' ($engineJson.requiredEngineVersion -eq 'v4.0') ("requiredEngineVersion=" + $engineJson.requiredEngineVersion)
}
else {
    Add-Result '--engine-check produced parseable JSON' $false 'no JSON on stdout'
}
Add-Line ''

# ---------------------------------------------------------------------------
# 4. demo
# ---------------------------------------------------------------------------
Add-Line '4. cli\proxy-doctor.exe --demo'
$demo = Invoke-Cli -Exe $cliExe -Argument '--demo'
$demoJson = $null
try { $demoJson = $demo.Text | ConvertFrom-Json } catch { }
Add-Line ("  fault=" + $(if ($demoJson) { $demoJson.fault } else { '<unparsed>' }) + " demo=" + $(if ($demoJson) { $demoJson.demo } else { '<unparsed>' }))
Add-Result '--demo exits 0' ($demo.ExitCode -eq 0) ("exit=" + $demo.ExitCode)
Add-Result '--demo reports demo=true' ([bool]($demoJson -and $demoJson.demo -eq $true))
Add-Line ''

# ---------------------------------------------------------------------------
# 5. isolated recovery
# ---------------------------------------------------------------------------
Add-Line '5. cli\proxy-doctor.exe --isolated-recovery'
# The entry prints the bound phrase in its consent block; ask once to learn the target,
# then authorise with that exact phrase on stdin. No phrase is hardcoded or guessed.
$probe = Invoke-Cli -Exe $cliExe -Argument '--isolated-recovery'
$recoveryTarget = $null
try {
    $probeText = [string]$probe.Text
    $probeJson = $probeText.Substring($probeText.IndexOf('{')) | ConvertFrom-Json
    if ($probeJson.Target) { $recoveryTarget = [string]$probeJson.Target }
} catch { }
if (-not $recoveryTarget) {
    Add-Result 'F81: the recovery target could be parsed' $false 'the entry reported no Target; refusing to guess one'
    $recoveryTarget = ''
}
$boundPhrase = if ($recoveryTarget) { 'RECOVER-ISOLATED ' + $recoveryTarget } else { '' }
$isolated = Invoke-Cli -Exe $cliExe -Argument '--isolated-recovery' -Stdin $boundPhrase
$isolatedJson = $null
try { $isolatedJson = $isolated.Text | ConvertFrom-Json } catch { }
if ($isolatedJson) {
    Add-Line ("  CompleteSuccess=" + $isolatedJson.CompleteSuccess + " ScriptStarted=" + $isolatedJson.ScriptStarted + " ProcessExit=" + $isolatedJson.ProcessExit + " LiveUnchanged=" + $isolatedJson.LiveUnchanged)
    Add-Line ("  Engine=" + $isolatedJson.Engine)
}
Add-Result '--isolated-recovery exits 0' ($isolated.ExitCode -eq 0) ("exit=" + $isolated.ExitCode)
Add-Result '--isolated-recovery reports CompleteSuccess=true' ([bool]($isolatedJson -and $isolatedJson.CompleteSuccess -eq $true))
Add-Result '--isolated-recovery did not change the live proxy' ([bool]($isolatedJson -and $isolatedJson.LiveUnchanged -eq $true))
Add-Line ''

# ---------------------------------------------------------------------------
# 6. tamper refusal
# ---------------------------------------------------------------------------
Add-Line '6. tamper refusal'

$backupDir = Join-Path $env:TEMP ('cab-tamper-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
$libBackup = Join-Path $backupDir 'V4.ps1'
$rollbackBackup = Join-Path $backupDir 'rollback-v4.ps1'
Copy-Item -LiteralPath $libFile -Destination $libBackup -Force
Copy-Item -LiteralPath $rollbackFile -Destination $rollbackBackup -Force
$libOriginalHash = (Get-FileHash -LiteralPath $libFile -Algorithm SHA256).Hash
$rollbackOriginalHash = (Get-FileHash -LiteralPath $rollbackFile -Algorithm SHA256).Hash

function Restore-File {
    param([string] $From, [string] $To, [string] $ExpectedHash, [string] $Label)
    Copy-Item -LiteralPath $From -Destination $To -Force
    $actual = (Get-FileHash -LiteralPath $To -Algorithm SHA256).Hash
    Add-Result ("restored " + $Label + ' to the released bytes') ($actual -eq $ExpectedHash) ("sha256=" + $actual)
}

try {
    # 6a. delete one engine file
    Add-Line '  6a. delete cli\engine\proxy_v4\lib\V4.ps1'
    Remove-Item -LiteralPath $libFile -Force
    $deleteCheck = Invoke-Cli -Exe $cliExe -Argument '--engine-check'
    $deleteJson = $null
    try { $deleteJson = $deleteCheck.Text | ConvertFrom-Json } catch { }
    Add-Line ("      exit=" + $deleteCheck.ExitCode + " ok=" + $(if ($deleteJson) { $deleteJson.ok } else { '?' }) + " detail=" + $(if ($deleteJson) { $deleteJson.detail } else { $deleteCheck.Text.Trim() }))
    Add-Result 'deleted engine file is refused (exit 2)' ($deleteCheck.ExitCode -eq 2) ("exit=" + $deleteCheck.ExitCode)
    Add-Result 'refusal names the missing file' ([bool](($deleteJson -and $deleteJson.detail -match 'V4\.ps1') -or $deleteCheck.Text -match 'Missing engine file'))
    Add-Result 'refused engine reports ok=false' ([bool]($deleteJson -and $deleteJson.ok -eq $false))

    $deleteRecovery = Invoke-Cli -Exe $cliExe -Argument '--isolated-recovery' -Stdin $boundPhrase
    $deleteRecoveryJson = $null
    try { $deleteRecoveryJson = $deleteRecovery.Text | ConvertFrom-Json } catch { }
    Add-Result 'recovery refuses to start with the engine file missing' ([bool]($deleteRecoveryJson -and $deleteRecoveryJson.ScriptStarted -eq $false)) ("ScriptStarted=" + $(if ($deleteRecoveryJson) { $deleteRecoveryJson.ScriptStarted } else { '?' }))
    Add-Result 'recovery refusal exits 2' ($deleteRecovery.ExitCode -eq 2) ("exit=" + $deleteRecovery.ExitCode)

    Restore-File -From $libBackup -To $libFile -ExpectedHash $libOriginalHash -Label 'lib\V4.ps1'
    $afterRestore = Invoke-Cli -Exe $cliExe -Argument '--engine-check'
    Add-Result 'after restoring the deleted file the package validates again' ($afterRestore.ExitCode -eq 0) ("exit=" + $afterRestore.ExitCode)

    # 6b. flip one byte
    Add-Line '  6b. flip one byte in cli\engine\proxy_v4\rollback-v4.ps1'
    $bytes = [System.IO.File]::ReadAllBytes($rollbackFile)
    $index = [int]([math]::Floor($bytes.Length / 2))
    $originalByte = $bytes[$index]
    $bytes[$index] = [byte]($originalByte -bxor 0x01)
    [System.IO.File]::WriteAllBytes($rollbackFile, $bytes)
    Add-Line ("      flipped byte at offset " + $index + ", file still " + $bytes.Length + ' bytes')
    $flipCheck = Invoke-Cli -Exe $cliExe -Argument '--engine-check'
    $flipJson = $null
    try { $flipJson = $flipCheck.Text | ConvertFrom-Json } catch { }
    Add-Line ("      exit=" + $flipCheck.ExitCode + " ok=" + $(if ($flipJson) { $flipJson.ok } else { '?' }) + " detail=" + $(if ($flipJson) { $flipJson.detail } else { $flipCheck.Text.Trim() }))
    Add-Result 'one-byte change is refused (exit 2)' ($flipCheck.ExitCode -eq 2) ("exit=" + $flipCheck.ExitCode)
    Add-Result 'refusal is a SHA-256 mismatch, not a silent pass' ([bool](($flipJson -and $flipJson.detail -match 'SHA-256 mismatch') -or $flipCheck.Text -match 'SHA-256 mismatch'))

    Restore-File -From $rollbackBackup -To $rollbackFile -ExpectedHash $rollbackOriginalHash -Label 'rollback-v4.ps1'
    $afterFlipRestore = Invoke-Cli -Exe $cliExe -Argument '--engine-check'
    Add-Result 'after restoring the flipped file the package validates again' ($afterFlipRestore.ExitCode -eq 0) ("exit=" + $afterFlipRestore.ExitCode)
}
finally {
    if ($KeepTampered) {
        Add-Line ("  -KeepTampered: backups left at " + $backupDir)
    }
    else {
        if (-not (Test-Path -LiteralPath $libFile)) { Copy-Item -LiteralPath $libBackup -Destination $libFile -Force }
        if (-not (Test-Path -LiteralPath $rollbackFile)) { Copy-Item -LiteralPath $rollbackBackup -Destination $rollbackFile -Force }
        Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
Add-Line ''

# ---------------------------------------------------------------------------
# 7. summary
# ---------------------------------------------------------------------------
$failed = @($script:results | Where-Object { -not $_.Pass })
Add-Line ("summary: " + ($script:results.Count - $failed.Count) + '/' + $script:results.Count + ' checks passed')
if ($failed.Count -gt 0) {
    foreach ($item in $failed) { Add-Line ("  FAILED: " + $item.Name) }
}

if ($ReportPath) {
    Set-Content -LiteralPath $ReportPath -Value $script:report -Encoding UTF8
    Write-Host ("report written to " + $ReportPath)
}

if ($failed.Count -gt 0) { exit 1 }
exit 0
