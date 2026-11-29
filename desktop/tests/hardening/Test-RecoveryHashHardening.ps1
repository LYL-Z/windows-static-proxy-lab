#Requires -Version 5.1
<#
  Hardening tests for skills/windows-proxy-doctor/recovery/Invoke-Recovery.ps1.

  Why this file exists
    The Skill-side recovery entry used Get-FileHash for the engine manifest hashes. In Windows
    PowerShell 5.1 Get-FileHash is a function of the Microsoft.PowerShell.Utility script module,
    not part of the engine, so it disappears as soon as module discovery is pointed at a tree the
    host cannot load. That is exactly what a PowerShell 7 parent does: it passes its own
    $PSHOME\Modules down to a 5.1 child, the child resolves the PowerShell 7 manifest first, fails
    to load it, and the command is gone. The entry then died with CommandNotFoundException before
    it wrote its JSON, so an operator could not tell "refused" from "never ran" and the recovery
    gate stopped reporting anything at all.
    The entry now hashes with [System.Security.Cryptography.SHA256] directly.

  What is checked
    1. the entry no longer calls Get-FileHash, and hashes through the base class library;
    2. the extracted Get-Sha256 returns the same upper-case digest as an independent reference,
       for every reviewed engine file;
    3. the LF-normalised branch still means "wrapper normalised, the other two raw bytes";
    4. the negative cases refuse with a readable error instead of passing: missing file, one
       flipped byte, a path that is a reparse point, a directory;
    5. the file stream is released (200 digests, then the file can be deleted);
    6. end to end in a 5.1 child whose Get-FileHash is gone: the entry still writes JSON and still
       accepts a correct engine, still refuses a tampered engine, still refuses a missing engine
       file, and still refuses a phrase that differs only in case;
    7. end to end with an ordinary module path the isolated rehearsal still completes, so the
       hardening did not change the happy path.

  Boundaries
    Everything runs under %TEMP%. The live proxy key is only read, once, to bind the authorization
    phrase the same way the entry does; no system proxy value is written, no client is started and
    no credential is read. The rehearsal itself keeps running inside the entry's own %TEMP% folder.

  The Get-FileHash-blocked environment
    It is built from a real PowerShell 7 installation: its directory is handed to a 5.1 child as
    PSModulePath, which reproduces the field report. A synthesized shim does not work, because
    5.1 still falls back to its own $PSHOME\Modules; the real PowerShell 7 tree does not, because
    5.1 picks its Utilities manifest and cannot load it. Without a PowerShell 7 host the checks
    that need this environment are reported SKIPPED and the run ends with 2, so a green result
    never claims a verification that did not happen.

  Exit: 0 pass, 1 failure, 2 zero tests or one SKIPPED check (the main claim stayed unverified).
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$testDir = Split-Path -Parent $PSCommandPath
# desktop\tests\hardening -> desktop\tests -> desktop -> repository root
$repo = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $testDir))
$entry = Join-Path $repo 'skills\windows-proxy-doctor\recovery\Invoke-Recovery.ps1'
$shell51 = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'

# Must stay identical to $ReviewedSha in the entry and to ProxyDoctor.RecoveryTrust.
# The wrapper is pinned after LF normalisation, the other two as raw bytes.
$pinned = [ordered]@{
    'proxy_v4\rollback-v4.ps1'            = '04EDBA1C16A854F09E45A50F5C084D82A17B868787C5D007CBFC20A4D951EEE9'
    'proxy_v4\lib\V4.ps1'                 = '4D41D4D652690340D6FE75009D1D0CA7B1F9656989578806C251E72D5BABCC7D'
    'scripts\Invoke-IsolatedRecovery.ps1' = '6F0EA61E1668F8D16DE5973066ABB9FCF688BE97C9C7BB054356FEBC191C9999'
}
$sources = [ordered]@{
    'proxy_v4\rollback-v4.ps1'            = Join-Path $repo 'proxy_v4\rollback-v4.ps1'
    'proxy_v4\lib\V4.ps1'                 = Join-Path $repo 'proxy_v4\lib\V4.ps1'
    'scripts\Invoke-IsolatedRecovery.ps1' = Join-Path $repo 'desktop\scripts\Invoke-IsolatedRecovery.ps1'
}

$failures = New-Object System.Collections.Generic.List[string]
$notes = New-Object System.Collections.Generic.List[string]
$count = 0
$skipped = 0
function Assert-True($cond, [string]$msg) { if (-not $cond) { throw $msg } }
# "SKIP" is carried as an exception so a skipped check can never print PASS: a check that
# could not build its precondition must not look like evidence.
$SkipMarker = 'SKIP-MARKER'
function Skip([string]$why) { throw ($SkipMarker + ' ' + $why) }
function Check([string]$name, [scriptblock]$body) {
    $script:count++
    try {
        & $body
        Write-Host ('PASS ' + $name)
    } catch {
        $message = [string]$_.Exception.Message
        if ($message.StartsWith($SkipMarker)) {
            $script:skipped++
            Write-Host ('SKIP ' + $name + ': ' + $message.Substring($SkipMarker.Length).Trim())
        } else {
            # The first stack frame makes "Argument types do not match" actionable.
            $frame = ''
            if ($_.ScriptStackTrace) { $frame = ' [' + (($_.ScriptStackTrace -split "`n")[0].Trim()) + ']' }
            $script:failures.Add($name + ': ' + $message + $frame)
            Write-Host ('FAIL ' + $name + ': ' + $message + $frame)
        }
    }
}

# ---------------------------------------------------------------------------------------------
# Independent reference implementations. They never call the code under test.
# ---------------------------------------------------------------------------------------------
function Get-ReferenceHash([string]$Path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $stream = $null
    try {
        $stream = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::Read)
        return ([System.BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '')
    } finally {
        if ($null -ne $stream) { $stream.Dispose() }
        $sha.Dispose()
    }
}

function Get-ReferenceTextHash([string]$Path) {
    $text = [System.IO.File]::ReadAllText($Path).Replace("`r`n", "`n").Replace("`r", "`n")
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        return ([System.BitConverter]::ToString($sha.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($text)))).Replace('-', '')
    } finally { $sha.Dispose() }
}

# Pull one top-level function out of the entry and define it here. The entry cannot be
# dot-sourced: its top level resolves an engine, prints a consent brief and exits. Extracting the
# function text is what lets a unit-level check exercise the real implementation instead of a
# paraphrase of it.
function Get-FunctionSource([string]$Text, [string]$Name) {
    $pattern = '(?s)(?m)^function\s+' + [regex]::Escape($Name) + '\s*\([^)]*\)\s*\{.*?^\}'
    $match = [regex]::Match($Text, $pattern)
    if (-not $match.Success) { throw ('cannot find function ' + $Name + ' in the entry') }
    return $match.Value
}

function Get-CalledCode([string]$Name) {
    return (Get-FunctionSource $entryText $Name)
}

# Returns the refusal message of a call that must throw, or $null when nothing was thrown.
function Get-RefusalMessage([scriptblock]$Body) {
    try { $null = & $Body }
    catch { return [string]$_.Exception.Message }
    return $null
}

# ---------------------------------------------------------------------------------------------
# Process helpers, so a 5.1 child can be given an explicit module path.
# ---------------------------------------------------------------------------------------------
function ConvertTo-CommandLine([string[]]$Arguments) {
    $parts = foreach ($argument in $Arguments) {
        if ([string]::IsNullOrEmpty($argument)) { '""' }
        elseif ($argument -match '[\s"]') { '"' + $argument.Replace('"', '\"') + '"' }
        else { $argument }
    }
    return ($parts -join ' ')
}

function Invoke-ChildProcess([string]$FileName, [string[]]$Arguments, [hashtable]$Environment) {
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $FileName
    $startInfo.Arguments = ConvertTo-CommandLine $Arguments
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $startInfo.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    if ($null -ne $Environment) {
        foreach ($key in $Environment.Keys) { $startInfo.EnvironmentVariables[$key] = [string]$Environment[$key] }
    }
    $process = [System.Diagnostics.Process]::Start($startInfo)
    try {
        $outTask = $process.StandardOutput.ReadToEndAsync()
        $errTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $out = $outTask.Result
        $err = $errTask.Result
        $code = $process.ExitCode
    } finally { $process.Dispose() }
    return [pscustomobject]@{ Exit = $code; StdOut = $out; StdErr = $err }
}

function Get-WindowsPowerShellModulePath([string]$ShellPath) {
    $windowsPowerShellHome = Split-Path -Parent $ShellPath
    $paths = New-Object System.Collections.Generic.List[string]
    $documents = [Environment]::GetFolderPath('MyDocuments')
    if (-not [string]::IsNullOrWhiteSpace($documents)) {
        $personal = Join-Path $documents 'WindowsPowerShell\Modules'
        if (Test-Path -LiteralPath $personal -PathType Container) { $paths.Add($personal) }
    }
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $shared = Join-Path $env:ProgramFiles 'WindowsPowerShell\Modules'
        if (Test-Path -LiteralPath $shared -PathType Container) { $paths.Add($shared) }
    }
    $paths.Add((Join-Path $windowsPowerShellHome 'Modules'))
    return ($paths -join ';')
}

# A PowerShell 7 host whose directory makes Get-FileHash unresolvable in a 5.1 child.
function Find-PowerShell7Home {
    $candidates = New-Object System.Collections.Generic.List[string]
    $command = Get-Command pwsh -ErrorAction SilentlyContinue
    if ($null -ne $command -and -not [string]::IsNullOrWhiteSpace($command.Source)) { $candidates.Add($command.Source) }
    if (-not [string]::IsNullOrWhiteSpace($env:ProgramFiles)) {
        $candidates.Add((Join-Path $env:ProgramFiles 'PowerShell\7\pwsh.exe'))
    }
    if (-not [string]::IsNullOrWhiteSpace($env:TEMP)) {
        foreach ($directory in @(Get-ChildItem -LiteralPath $env:TEMP -Directory -Filter 'pwsh-*' -ErrorAction SilentlyContinue)) {
            $candidates.Add((Join-Path $directory.FullName 'pwsh.exe'))
        }
    }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return (Split-Path -Parent $candidate)
        }
    }
    return $null
}

# The entry writes exactly one JSON object to stdout; take the last balanced object.
function Get-LastJsonObject([string]$Text) {
    if ([string]::IsNullOrWhiteSpace($Text)) { return $null }
    $found = New-Object System.Collections.Generic.List[string]
    $index = 0
    while ($index -lt $Text.Length) {
        if ($Text[$index] -ne [char]'{') { $index++; continue }
        $depth = 0
        $inString = $false
        $escaped = $false
        $end = -1
        for ($i = $index; $i -lt $Text.Length; $i++) {
            $character = [char]$Text[$i]
            if ($inString) {
                if ($escaped) { $escaped = $false }
                elseif ($character -eq [char]'\') { $escaped = $true }
                elseif ($character -eq [char]'"') { $inString = $false }
                continue
            }
            if ($character -eq [char]'"') { $inString = $true; continue }
            if ($character -eq [char]'{') { $depth++ }
            elseif ($character -eq [char]'}') {
                $depth--
                if ($depth -eq 0) { $end = $i; break }
            }
        }
        if ($end -lt 0) { break }
        $found.Add($Text.Substring($index, $end - $index + 1))
        $index = $end + 1
    }
    if ($found.Count -eq 0) { return $null }
    return $found[$found.Count - 1]
}

function Get-Head([string]$Text, [int]$Length) {
    if ([string]::IsNullOrEmpty($Text)) { return '' }
    $flat = $Text.Replace("`r`n", ' ').Replace("`n", ' ').Replace("`r", ' ')
    if ($flat.Length -le $Length) { return $flat }
    return $flat.Substring(0, $Length) + '...'
}

# Runs the real entry in a 5.1 child with an explicit module path. It reads the live proxy key
# only to bind the phrase, exactly like the entry does; nothing is written.
function Invoke-Entry([string]$AppRoot, [string]$Phrase, [string]$ModulePath) {
    $arguments = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $entry, '-Json')
    if (-not [string]::IsNullOrEmpty($AppRoot)) { $arguments += @('-AppRoot', $AppRoot) }
    if (-not [string]::IsNullOrEmpty($Phrase)) { $arguments += @('-ConfirmPhrase', $Phrase) }
    $run = Invoke-ChildProcess $shell51 $arguments @{ PSModulePath = $ModulePath }
    $jsonText = Get-LastJsonObject $run.StdOut
    $result = $null
    if (-not [string]::IsNullOrEmpty($jsonText)) {
        try { $result = $jsonText | ConvertFrom-Json } catch { $result = $null }
    }
    return [pscustomobject]@{ Exit = $run.Exit; Result = $result; StdOut = $run.StdOut; StdErr = $run.StdErr }
}

# The phrase is bound to the live target, so the fixture reads the same target instead of
# assuming a host proxy state.
function Get-RecoveryTargetFromRegistry {
    try {
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Internet Settings')
        if ($null -eq $key) { return 'unknown' }
        try {
            $enable = $key.GetValue('ProxyEnable')
            $server = $key.GetValue('ProxyServer')
        } finally { $key.Dispose() }
    } catch { return 'unknown' }
    if ($enable -isnot [int]) { return 'unknown' }
    if ($enable -eq 0) { return 'off' }
    if ($enable -ne 1) { return 'unknown' }
    if ($server -is [string] -and $server.Trim() -match '^127\.0\.0\.1:(\d{1,5})$') {
        $port = [int]$Matches[1]
        if ($port -ge 1 -and $port -le 65535) { return '127.0.0.1:' + $port }
    }
    return 'other'
}

# Builds an app folder whose engine matches the manifest the fixture writes from the reference
# hashes, i.e. the engine a correct install would contain.
function New-EngineFixture([string]$AppRoot) {
    $engine = Join-Path $AppRoot 'engine'
    New-Item -ItemType Directory -Path (Join-Path $engine 'proxy_v4\lib') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $engine 'scripts') -Force | Out-Null
    $files = New-Object System.Collections.Generic.List[object]
    foreach ($relative in $sources.Keys) {
        Copy-Item -LiteralPath $sources[$relative] -Destination (Join-Path $engine $relative) -Force
        $files.Add([ordered]@{ path = $relative.Replace('\', '/'); sha256 = (Get-ReferenceHash (Join-Path $engine $relative)) })
    }
    # ToArray() keeps Windows PowerShell 5.1 happy: [ordered]@{ x = @($genericList) } throws
    # "Argument types do not match" there.
    $manifest = [ordered]@{ schemaVersion = 1; engineVersion = 'v4.0'; files = @($files.ToArray()) }
    [System.IO.File]::WriteAllText((Join-Path $engine 'engine-manifest.json'), ($manifest | ConvertTo-Json -Depth 4),
        (New-Object System.Text.UTF8Encoding($false)))
    return $engine
}

if (-not (Test-Path -LiteralPath $entry -PathType Leaf)) {
    Write-Host ('NOT_TESTED: the recovery entry is missing at ' + $entry)
    exit 2
}
foreach ($relative in $sources.Keys) {
    if (-not (Test-Path -LiteralPath $sources[$relative] -PathType Leaf)) {
        Write-Host ('NOT_TESTED: the reviewed engine source is missing: ' + $sources[$relative])
        exit 2
    }
}

$entryText = Get-Content -LiteralPath $entry -Raw -Encoding UTF8
$shaSource = Get-CalledCode 'Get-Sha256'
$lfSource = Get-CalledCode 'Get-LfSha256'
Invoke-Expression $shaSource
Invoke-Expression $lfSource

$windowsModulePath = Get-WindowsPowerShellModulePath $shell51
$pwsh7Home = Find-PowerShell7Home
$target = Get-RecoveryTargetFromRegistry
$phrase = 'RECOVER-ISOLATED ' + $target

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('wpdoctor-harden-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp -Force | Out-Null
$tmp = [System.IO.Path]::GetFullPath($tmp)

# Build and prove the blocked environment before any check that depends on it. Pointing a 5.1
# child at a real PowerShell 7 directory is what removes Get-FileHash; a synthesized shim does
# not, because 5.1 falls back to its own $PSHOME\Modules.
$blockedEnvironment = $null
if ($null -ne $pwsh7Home) {
    $probePath = Join-Path $tmp 'blocked-probe.ps1'
    [System.IO.File]::WriteAllText($probePath,
        "if (Get-Command Get-FileHash -ErrorAction SilentlyContinue) { 'AVAILABLE' } else { 'MISSING' }`r`n",
        (New-Object System.Text.UTF8Encoding($false)))
    $probeRun = Invoke-ChildProcess $shell51 @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $probePath) @{ PSModulePath = $pwsh7Home }
    if ($probeRun.StdOut.Trim() -eq 'MISSING') { $blockedEnvironment = $pwsh7Home }
}

try {
    Check 'entry-hashes-through-the-bcl-and-not-get-filehash' {
        # Parse instead of searching the text: the comment above Get-Sha256 names Get-FileHash on
        # purpose, and a substring test could not tell a mention from a call. This counts real
        # command calls, so any future call site fails the check.
        $tokens = $null
        $parseErrors = $null
        $ast = [System.Management.Automation.Language.Parser]::ParseInput($entryText, [ref]$tokens, [ref]$parseErrors)
        Assert-True (@($parseErrors).Count -eq 0) ('the entry does not parse: ' + (@($parseErrors) -join '; '))
        $calls = $ast.FindAll({
                param($node)
                $node -is [System.Management.Automation.Language.CommandAst] -and
                [string]$node.GetCommandName() -eq 'Get-FileHash'
            }, $true)
        Assert-True (@($calls).Count -eq 0) ('the entry still calls Get-FileHash at line ' + (@($calls) | ForEach-Object { $_.Extent.StartLineNumber }) -join ',')
        Assert-True ($shaSource.Contains('[System.Security.Cryptography.SHA256]::Create()')) 'the hash is not computed by [System.Security.Cryptography.SHA256]'
        Assert-True ($shaSource.Contains('finally')) 'the hash function has no finally block, so the stream can leak'
        Assert-True ($shaSource.Contains('Dispose')) 'the hash function never disposes the stream or the hash object'
        Assert-True ($shaSource.Contains('ReparsePoint')) 'the hash function does not refuse reparse points itself'
    }

    Check 'strict-ordinal-authorisation-is-kept' {
        Assert-True ($entryText.Contains('[System.StringComparison]::Ordinal')) 'the authorization phrase is no longer compared with StringComparison.Ordinal'
        Assert-True ($entryText.Contains('SHA-256 mismatch against the manifest')) 'the manifest comparison phrase changed'
        Assert-True ($entryText.Contains('file does not match the reviewed hash')) 'the reviewed comparison phrase changed'
        Assert-True ($entryText.Contains('Get-LfSha256')) 'the LF-normalised branch disappeared'
    }

    Check 'digest-matches-an-independent-reference' {
        foreach ($relative in $sources.Keys) {
            $path = $sources[$relative]
            $expected = Get-ReferenceHash $path
            $actual = Get-Sha256 $path
            Assert-True ($actual -ceq $expected) ($relative + ': digest differs from the reference (' + $actual + ' vs ' + $expected + ')')
            Assert-True ($actual -cmatch '^[0-9A-F]{64}$') ($relative + ': digest is not 64 upper-case hex characters: ' + $actual)
            if ($relative -ne 'scripts\Invoke-IsolatedRecovery.ps1') {
                Assert-True ($actual -ceq $pinned[$relative]) ($relative + ': digest is not the pinned reviewed value')
            }
        }
    }

    Check 'lf-branch-keeps-its-meaning' {
        $wrapper = $sources['scripts\Invoke-IsolatedRecovery.ps1']
        Assert-True ((Get-LfSha256 $wrapper) -ceq $pinned['scripts\Invoke-IsolatedRecovery.ps1']) 'the LF-normalised wrapper digest no longer matches the pinned value'
        $rawText = [System.IO.File]::ReadAllText($wrapper)
        if ($rawText.Contains("`r`n")) {
            # Only meaningful when the reviewed wrapper really carries CRLF: that is what makes
            # "normalised for the wrapper, raw for the others" more than a comment.
            Assert-True ((Get-Sha256 $wrapper) -cne (Get-LfSha256 $wrapper)) 'the wrapper is now hashed the same way with and without LF normalisation, so the branch is dead'
        } else {
            $script:notes.Add('the reviewed wrapper has no CRLF in this checkout, so raw and LF digests coincide here')
        }
        foreach ($relative in @('proxy_v4\rollback-v4.ps1', 'proxy_v4\lib\V4.ps1')) {
            $path = $sources[$relative]
            $raw = Get-Sha256 $path
            $lf = Get-LfSha256 $path
            if ($raw -cne $lf) {
                # These two must keep using the raw bytes: normalising them would change the
                # compared value and make the pinned hash unfindable.
                Assert-True ($raw -ceq $pinned[$relative]) ($relative + ': raw digest is not the pinned value')
                Assert-True ($lf -cne $pinned[$relative]) ($relative + ': LF-normalised digest equals the pinned raw value, so the branch no longer distinguishes them')
            }
        }
    }

    Check 'missing-file-is-refused' {
        $missing = Join-Path $tmp 'no-such-engine-file.ps1'
        $message = Get-RefusalMessage { Get-Sha256 $missing }
        Assert-True ($null -ne $message) 'a missing file produced a digest instead of a refusal'
        Assert-True ($message.Contains('SHA-256 refused')) ('the refusal is not readable: ' + $message)
        $empty = Get-RefusalMessage { Get-Sha256 '' }
        Assert-True ($null -ne $empty) 'an empty path produced a digest instead of a refusal'
    }

    Check 'flipped-byte-changes-the-digest' {
        $copy = Join-Path $tmp 'flipped-rollback.ps1'
        $bytes = [System.IO.File]::ReadAllBytes($sources['proxy_v4\rollback-v4.ps1'])
        [System.IO.File]::WriteAllBytes($copy, $bytes)
        Assert-True ((Get-Sha256 $copy) -ceq $pinned['proxy_v4\rollback-v4.ps1']) 'the untouched copy does not hash to the pinned value'
        $bytes[$bytes.Length - 1] = $bytes[$bytes.Length - 1] -bxor 0x01
        [System.IO.File]::WriteAllBytes($copy, $bytes)
        $tampered = Get-Sha256 $copy
        Assert-True ($tampered -cne $pinned['proxy_v4\rollback-v4.ps1']) 'one flipped byte kept the pinned digest'
        Assert-True ($tampered -ceq (Get-ReferenceHash $copy)) 'the digest after tampering differs from the reference for the same bytes'
    }

    Check 'directory-and-reparse-paths-are-refused' {
        $directoryMessage = Get-RefusalMessage { Get-Sha256 $tmp }
        Assert-True ($null -ne $directoryMessage) 'a directory produced a digest instead of a refusal'
        Assert-True ($directoryMessage.Contains('is a directory')) ('the directory refusal is not readable: ' + $directoryMessage)

        # A file symbolic link needs elevation, so the reparse branch is exercised with a
        # directory junction, which is a real reparse point and needs no elevation.
        $real = Join-Path $tmp 'reparse-real'
        $junction = Join-Path $tmp 'reparse-junction'
        New-Item -ItemType Directory -Path $real -Force | Out-Null
        $junctionMade = $false
        try { New-Item -ItemType Junction -Path $junction -Target $real -ErrorAction Stop | Out-Null; $junctionMade = $true }
        catch { }
        if ($junctionMade) {
            $junctionMessage = Get-RefusalMessage { Get-Sha256 $junction }
            Assert-True ($null -ne $junctionMessage) 'a reparse point produced a digest instead of a refusal'
            Assert-True ($junctionMessage.Contains('reparse point')) ('the reparse refusal is not readable: ' + $junctionMessage)
        } else {
            Skip 'a junction could not be created here, so the reparse branch stayed unverified'
        }
    }

    Check 'the-file-stream-is-released' {
        $copy = Join-Path $tmp 'released-rollback.ps1'
        [System.IO.File]::WriteAllBytes($copy, [System.IO.File]::ReadAllBytes($sources['proxy_v4\rollback-v4.ps1']))
        for ($i = 0; $i -lt 200; $i++) { $null = Get-Sha256 $copy }
        # The hash opens with FileShare.Read, which does not allow delete. A leaked handle makes
        # this throw, so a successful delete is evidence that every stream was closed.
        $deleted = $false
        try { [System.IO.File]::Delete($copy); $deleted = $true } catch { }
        Assert-True $deleted 'the file could not be deleted after 200 digests, so a handle was leaked'
        Assert-True (-not (Test-Path -LiteralPath $copy)) 'the file survived the delete'
    }

    Check 'the-blocked-module-path-really-disables-get-filehash' {
        if ($null -eq $pwsh7Home) { Skip 'no PowerShell 7 host found to reproduce the module-path leak' }
        Assert-True ($null -ne $blockedEnvironment) ('a PowerShell 7 host was found at ' + $pwsh7Home + ' but a 5.1 child still resolved Get-FileHash with it as PSModulePath, so the blocked case would not prove anything')
    }

    Check 'entry-accepts-the-correct-engine-under-a-blocked-get-filehash' {
        if ($null -eq $blockedEnvironment) {
            Skip 'no PowerShell 7 host could be turned into a Get-FileHash-blocked environment'
        }
        $app = Join-Path $tmp 'app-blocked-ok'
        $null = New-EngineFixture $app
        $run = Invoke-Entry $app $phrase $blockedEnvironment
        Assert-True ($null -ne $run.Result) ('the entry produced no parseable JSON with Get-FileHash missing; stdout=<' + (Get-Head $run.StdOut 200) + '> stderr=<' + (Get-Head $run.StdErr 200) + '> exit=' + $run.Exit)
        Assert-True ($run.Result.authorized -eq $true) 'the bound phrase was refused'
        # ScriptStarted can only be true when the engine package produced no issue, so this is the
        # positive: manifest and reviewed hashes were verified although Get-FileHash was gone.
        Assert-True ($run.Result.ScriptStarted -eq $true) ('the engine package was refused although it matches: ' + [string]$run.Result.Detail)
        $detail = ([string]$run.Result.Detail + ' ' + (@($run.Result.Reasons) -join ' '))
        Assert-True ($detail -notmatch 'engine package refused') ('the engine package was refused: ' + $detail)
        if ($run.Result.CompleteSuccess -ne $true) {
            # The pinned wrapper still calls Get-FileHash itself, which is outside this file. Say
            # so instead of pretending the rehearsal completed in this environment.
            $script:notes.Add('with Get-FileHash missing the pinned wrapper still fails on its own Get-FileHash, so the rehearsal reports complete=false here; the entry verification above is what this change fixes')
        }
    }

    Check 'entry-refuses-a-tampered-engine-under-a-blocked-get-filehash' {
        if ($null -eq $blockedEnvironment) {
            Skip 'no PowerShell 7 host could be turned into a Get-FileHash-blocked environment'
        }
        $app = Join-Path $tmp 'app-blocked-tampered'
        $engine = New-EngineFixture $app
        $tampered = Join-Path $engine 'proxy_v4\lib\V4.ps1'
        $bytes = [System.IO.File]::ReadAllBytes($tampered)
        $bytes[$bytes.Length - 1] = $bytes[$bytes.Length - 1] -bxor 0x01
        [System.IO.File]::WriteAllBytes($tampered, $bytes)
        $run = Invoke-Entry $app $phrase $blockedEnvironment
        Assert-True ($null -ne $run.Result) ('the entry produced no parseable JSON; exit=' + $run.Exit)
        Assert-True ($run.Result.authorized -eq $true) 'the bound phrase was refused, so this does not prove the engine was refused'
        Assert-True ($run.Result.ScriptStarted -eq $false) 'a tampered engine started a script'
        Assert-True ($run.Result.CompleteSuccess -eq $false) 'a tampered engine counted as a success'
        $detail = ([string]$run.Result.Detail + ' ' + (@($run.Result.Reasons) -join ' '))
        Assert-True ($detail -match 'SHA-256') ('the tampered engine refusal is not specific: ' + $detail)
        Assert-True ($run.Exit -eq 1) ('exit=' + $run.Exit)
    }

    Check 'entry-refuses-a-missing-engine-file-under-a-blocked-get-filehash' {
        if ($null -eq $blockedEnvironment) {
            Skip 'no PowerShell 7 host could be turned into a Get-FileHash-blocked environment'
        }
        $app = Join-Path $tmp 'app-blocked-missing'
        $engine = New-EngineFixture $app
        Remove-Item -LiteralPath (Join-Path $engine 'proxy_v4\lib\V4.ps1') -Force
        $run = Invoke-Entry $app $phrase $blockedEnvironment
        Assert-True ($null -ne $run.Result) ('the entry produced no parseable JSON; exit=' + $run.Exit)
        Assert-True ($run.Result.ScriptStarted -eq $false) 'an incomplete engine started a script'
        Assert-True ($run.Result.CompleteSuccess -eq $false) 'an incomplete engine counted as a success'
        $detail = ([string]$run.Result.Detail + ' ' + (@($run.Result.Reasons) -join ' '))
        Assert-True ($detail -match 'missing engine file') ('the missing-file refusal is not specific: ' + $detail)
        Assert-True ($run.Exit -eq 1) ('exit=' + $run.Exit)
    }

    Check 'entry-still-refuses-a-case-flipped-phrase' {
        $app = Join-Path $tmp 'app-phrase'
        $null = New-EngineFixture $app
        $run = Invoke-Entry $app $phrase.ToLowerInvariant() $windowsModulePath
        Assert-True ($null -ne $run.Result) ('the entry produced no parseable JSON; exit=' + $run.Exit)
        Assert-True ($run.Result.authorized -eq $false) 'a lower-cased phrase authorized the run, so the Ordinal comparison is gone'
        Assert-True ($run.Result.ScriptStarted -eq $false) 'a refused phrase started a script'
        Assert-True ($run.Exit -eq 1) ('exit=' + $run.Exit)
    }

    Check 'correct-engine-and-bound-phrase-complete-the-rehearsal' {
        $app = Join-Path $tmp 'app-normal'
        $null = New-EngineFixture $app
        $run = Invoke-Entry $app $phrase $windowsModulePath
        Assert-True ($null -ne $run.Result) ('the entry produced no parseable JSON; stdout=<' + (Get-Head $run.StdOut 200) + '> stderr=<' + (Get-Head $run.StdErr 200) + '> exit=' + $run.Exit)
        Assert-True ($run.Result.authorized -eq $true) 'the bound phrase was refused'
        Assert-True ($run.Result.target -eq $target) ('target is not the bound one: ' + [string]$run.Result.target + ' vs ' + $target)
        Assert-True ($run.Result.ScriptStarted -eq $true) 'the script did not start'
        Assert-True ($run.Result.CompleteSuccess -eq $true) ('the rehearsal did not complete: ' + (@($run.Result.Reasons) -join ',') + ' ' + [string]$run.Result.Detail)
        Assert-True ($run.Exit -eq 0) ('exit=' + $run.Exit)
    }
} finally {
    $resolved = [System.IO.Path]::GetFullPath($tmp).TrimEnd('\')
    if ($resolved -like '*\wpdoctor-harden-*' -and (Test-Path -LiteralPath $resolved)) {
        Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
    }
}

foreach ($note in $notes) { Write-Host ('NOTE ' + $note) }
Write-Host ('COUNTS=' + $count + ' failures=' + $failures.Count + ' skipped=' + $skipped)
if ($failures.Count) { $failures | ForEach-Object { Write-Host ('  - ' + $_) }; exit 1 }
if ($count -eq 0 -or $skipped -gt 0) { exit 2 }
exit 0
