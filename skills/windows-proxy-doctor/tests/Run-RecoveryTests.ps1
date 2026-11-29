#Requires -Version 5.1
<#
Isolated tests for the Skill-side recovery entry (recovery/Invoke-Recovery.ps1).

What runs: a temporary app folder under %TEMP% is populated with the reviewed
engine files from this repository, then the entry is called with a wrong phrase
(expect refusal, nothing started) and with the operation-bound phrase shown by the
entry itself (expect the isolated rehearsal result and CompleteSuccess=true).

Boundaries: the repository engine files are only read. Nothing is written to HKCU,
no client is started or stopped, no live proxy value is changed, and credentials are
not read. The rehearsal itself runs inside its own %TEMP% folder.

Two host differences decide whether this runner measures the entry or itself:
  - a PowerShell 7 parent hands its own $PSHOME\Modules to the 5.1 child, and pwsh 7
    ships a Microsoft.PowerShell.Utility that Windows PowerShell 5.1 cannot load, so
    Get-FileHash disappears in the child and the entry dies with
    CommandNotFoundException before it writes its JSON;
  - pwsh 7 returns $null from ConvertFrom-Json on empty input where 5.1 throws, so an
    empty capture used to turn every field assertion into "the field is not false" and
    reported "was accepted" / "started a script" for a refusal that never happened.
The child therefore always gets the Windows PowerShell module path, stdout and stderr
are captured separately, and an unparseable capture throws with the captured text
instead of returning $null.

This runner needs the repository sources (proxy_v4\, desktop\scripts\) next to the
skill folder. When they are absent it reports NOT_TESTED and exits 2 instead of
pretending to have tested the entry.

Exit: 0 pass, 1 failure, 2 zero tests.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$testDir = Split-Path -Parent $PSCommandPath
$root = Split-Path -Parent $testDir
$entry = Join-Path $root 'recovery\Invoke-Recovery.ps1'
$repo = Split-Path -Parent (Split-Path -Parent $root)
$shell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'

$failures = New-Object System.Collections.Generic.List[string]
$count = 0
function Assert-True($cond, [string]$msg) { if (-not $cond) { throw $msg } }
function Check([string]$name, [scriptblock]$body) {
    $script:count++
    try { & $body; Write-Host ('PASS ' + $name) }
    catch { $script:failures.Add($name + ': ' + $_.Exception.Message); Write-Host ('FAIL ' + $name + ': ' + $_.Exception.Message) }
}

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

function Get-Head([string]$Text, [int]$Length) {
    if ([string]::IsNullOrEmpty($Text)) { return '' }
    $flat = $Text.Replace("`r`n", ' ').Replace("`n", ' ').Replace("`r", ' ')
    if ($flat.Length -le $Length) { return $flat }
    return $flat.Substring(0, $Length) + '...'
}

# The entry writes exactly one JSON object to stdout. Take the last balanced object so
# nothing an earlier write might have left in front of it can hide the result.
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

# Windows PowerShell 5.1 loads its own Microsoft.PowerShell.Utility (the module that
# owns Get-FileHash) from $PSHOME\Modules. A PowerShell 7 parent puts its own
# $PSHOME\Modules in front of that folder, and module discovery picks the 7 manifest
# first, which 5.1 cannot load: Get-FileHash then does not resolve at all. The child is
# given the Windows PowerShell module folders a real 5.1 caller would have.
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

# ProcessStartInfo takes one raw command line, so quote each argument the way
# CreateProcess parses it. The algorithm is the same in every host, unlike the
# automatic quoting of the call operator, and no value here ends in a backslash or
# contains a double quote.
function ConvertTo-CommandLine([string[]]$Arguments) {
    $parts = foreach ($argument in $Arguments) {
        if ([string]::IsNullOrEmpty($argument)) { '""' }
        elseif ($argument -match '[\s"]') { '"' + $argument.Replace('"', '\"') + '"' }
        else { $argument }
    }
    return ($parts -join ' ')
}

function Invoke-Entry([string]$AppRoot, [string]$Phrase) {
    # Start the 5.1 host with the .NET process API instead of Start-Process or 2>:
    # those two leave the streams to the host, and the hosts disagree (5.1 turns native
    # stderr into error records and throws under ErrorActionPreference=Stop, pwsh 7
    # keeps it as text; Start-Process writes the redirected files differently). Here
    # stdout and stderr are read separately as UTF-8, and the child environment is set
    # explicitly, so neither host can change what the entry produces.
    $arguments = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', $entry, '-Json')
    if (-not [string]::IsNullOrEmpty($AppRoot)) { $arguments += @('-AppRoot', $AppRoot) }
    if (-not [string]::IsNullOrEmpty($Phrase)) { $arguments += @('-ConfirmPhrase', $Phrase) }
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = $shell
    $startInfo.Arguments = ConvertTo-CommandLine $arguments
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true
    $startInfo.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $startInfo.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $startInfo.EnvironmentVariables['PSModulePath'] = $windowsPowerShellModulePath
    $process = [System.Diagnostics.Process]::Start($startInfo)
    try {
        # Read both pipes before waiting so a talkative child cannot fill one of them.
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $stdout = $stdoutTask.Result
        $stderr = $stderrTask.Result
        $exit = $process.ExitCode
    } finally {
        $process.Dispose()
    }
    $jsonText = Get-LastJsonObject $stdout
    if ([string]::IsNullOrEmpty($jsonText)) {
        throw ('entry produced no parseable JSON; stdout=<' + (Get-Head $stdout 200) + '> stderr=<' + (Get-Head $stderr 200) + '> exit=' + $exit)
    }
    try {
        $result = $jsonText | ConvertFrom-Json
    } catch {
        throw ('entry produced no parseable JSON; stdout=<' + (Get-Head $stdout 200) + '> error=<' + $_.Exception.Message + '> exit=' + $exit)
    }
    if ($null -eq $result) {
        throw ('entry produced no parseable JSON; stdout=<' + (Get-Head $stdout 200) + '> exit=' + $exit)
    }
    return [pscustomobject]@{ Exit = $exit; Result = $result; StdOut = $stdout; StdErr = $stderr }
}

# A refusal is only evidence when the result was actually read: "not parseable" and
# "the phrase was accepted" must never produce the same message.
function Assert-Refused($Run, [string]$Label) {
    Assert-True ($null -ne $Run.Result) ($Label + ': the entry result is not parseable, so nothing about the refusal can be judged (exit=' + $Run.Exit + ')')
    Assert-True ($Run.Result.authorized -eq $false) ($Label + ': the entry accepted the authorization phrase (authorized=' + [string]$Run.Result.authorized + ', target=' + [string]$Run.Result.target + ')')
    Assert-True ($Run.Result.ScriptStarted -eq $false) ($Label + ': the entry started a script')
    Assert-True ($Run.Result.CompleteSuccess -eq $false) ($Label + ': the entry counted the run as a success')
}

$windowsPowerShellModulePath = Get-WindowsPowerShellModulePath $shell

$rollback = Join-Path $repo 'proxy_v4\rollback-v4.ps1'
$library = Join-Path $repo 'proxy_v4\lib\V4.ps1'
$wrapper = Join-Path $repo 'desktop\scripts\Invoke-IsolatedRecovery.ps1'
$trustSource = Join-Path $repo 'desktop\src\ProxyDoctor.Core\RecoveryTrust.cs'
if (-not (Test-Path -LiteralPath $entry -PathType Leaf) -or
    -not (Test-Path -LiteralPath $rollback -PathType Leaf) -or
    -not (Test-Path -LiteralPath $library -PathType Leaf) -or
    -not (Test-Path -LiteralPath $wrapper -PathType Leaf) -or
    -not (Test-Path -LiteralPath $trustSource -PathType Leaf)) {
    Write-Host 'NOT_TESTED: the repository engine sources are not next to this skill folder.'
    exit 2
}

$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('wpdoctor-recovery-test-' + [guid]::NewGuid().ToString('N'))
$app = Join-Path $tmp 'app'
$engine = Join-Path $app 'engine'
New-Item -ItemType Directory -Path (Join-Path $engine 'proxy_v4\lib') -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $engine 'scripts') -Force | Out-Null
Copy-Item -LiteralPath $rollback -Destination (Join-Path $engine 'proxy_v4\rollback-v4.ps1')
Copy-Item -LiteralPath $library -Destination (Join-Path $engine 'proxy_v4\lib\V4.ps1')
Copy-Item -LiteralPath $wrapper -Destination (Join-Path $engine 'scripts\Invoke-IsolatedRecovery.ps1')
$manifest = [ordered]@{
    schemaVersion = 1
    engineVersion = 'v4.0'
    files         = @(
        [ordered]@{ path = 'proxy_v4/rollback-v4.ps1'; sha256 = (Get-FileHash -LiteralPath (Join-Path $engine 'proxy_v4\rollback-v4.ps1') -Algorithm SHA256).Hash },
        [ordered]@{ path = 'proxy_v4/lib/V4.ps1'; sha256 = (Get-FileHash -LiteralPath (Join-Path $engine 'proxy_v4\lib\V4.ps1') -Algorithm SHA256).Hash },
        [ordered]@{ path = 'scripts/Invoke-IsolatedRecovery.ps1'; sha256 = (Get-FileHash -LiteralPath (Join-Path $engine 'scripts\Invoke-IsolatedRecovery.ps1') -Algorithm SHA256).Hash }
    )
}
[System.IO.File]::WriteAllText((Join-Path $engine 'engine-manifest.json'), ($manifest | ConvertTo-Json -Depth 4), (New-Object System.Text.UTF8Encoding($false)))

# The phrase is bound to the live target, so the fixture reads the same target instead
# of assuming a host proxy state. Every call below also points -AppRoot at the engine
# copy built here, so no installed app can decide the outcome.
$target = Get-RecoveryTargetFromRegistry
$phrase = 'RECOVER-ISOLATED ' + $target

try {
    Check 'skill-entry-points-at-the-packaged-engine' {
        $text = Get-Content -LiteralPath $entry -Raw -Encoding UTF8
        Assert-True ($text.Contains('Invoke-IsolatedRecovery.ps1')) 'entry does not call the packaged engine wrapper'
        Assert-True ($text.Contains('engine-manifest.json')) 'entry does not read the engine manifest'
        Assert-True ($text.Contains('RECOVER-ISOLATED')) 'entry does not carry the bound operation name'
        Assert-True ($text.Contains('真实生产写入：未实现')) 'entry does not state that the production write is not implemented'
        Assert-True ($text.Contains('不写 HKCU Internet Settings')) 'entry does not state that it avoids the live proxy key'
        Assert-True ($text.Contains('RecoveryVerdict.ps1')) 'entry does not reuse the existing verdict'
    }

    Check 'pinned-hashes-match-proxy-doctor-core' {
        $trust = Get-Content -LiteralPath $trustSource -Raw -Encoding UTF8
        $entryText = Get-Content -LiteralPath $entry -Raw -Encoding UTF8
        $pairs = @(
            @{ field = 'RollbackSha256'; name = 'proxy_v4\rollback-v4.ps1' },
            @{ field = 'LibrarySha256'; name = 'proxy_v4\lib\V4.ps1' },
            @{ field = 'ScriptSha256'; name = 'scripts\Invoke-IsolatedRecovery.ps1' }
        )
        foreach ($pair in $pairs) {
            $match = [regex]::Match($trust, $pair.field + '\s*=\s*"([0-9A-Fa-f]{64})"')
            Assert-True $match.Success ('RecoveryTrust.' + $pair.field + ' not found')
            $value = $match.Groups[1].Value.ToUpperInvariant()
            Assert-True ($entryText.ToUpperInvariant().Contains($value)) ('skill entry does not pin ' + $pair.name)
        }
        $skillRollback = [regex]::Match($entryText, "'proxy_v4\\rollback-v4\.ps1'\s*=\s*'([0-9A-Fa-f]{64})'").Groups[1].Value.ToUpperInvariant()
        Assert-True ($skillRollback -eq (Get-FileHash -LiteralPath $rollback -Algorithm SHA256).Hash.ToUpperInvariant()) 'pinned rollback hash differs from the reviewed file'
    }

    Check 'missing-engine-is-refused-without-starting' {
        $run = Invoke-Entry (Join-Path $tmp 'no-such-app') $phrase
        # The semantic half first: an exit code alone must never be able to hide
        # "the phrase was accepted" behind a different failure message.
        Assert-Refused $run 'missing engine'
        Assert-True ($run.Exit -eq 1) ('exit=' + $run.Exit)
        Assert-True (($run.Result.Reasons -join ' ') -match 'engine unavailable') 'engine refusal reason missing'
        # stdout carries the result and nothing else; the consent brief stays on stderr.
        Assert-True ($run.StdOut.TrimStart().StartsWith('{')) 'stdout carried more than the JSON result'
        Assert-True ($run.StdErr.Length -gt 0) 'the consent brief was not captured on stderr'
    }

    Check 'wrong-phrase-is-refused-and-starts-nothing' {
        # Wrong phrases must be wrong on every host, not only where the live target
        # differs: another target, another case, an extra word and an empty value must
        # all be refused whatever the host proxy state is.
        $wrongs = @(
            ('RECOVER-ISOLATED-X ' + $target),
            ('RECOVER-ISOLATED ' + $target + '-x'),
            ('recover-isolated ' + $target),
            ('RECOVER-ISOLATED  ' + $target),
            'YES',
            ''
        )
        foreach ($wrong in $wrongs) {
            $run = Invoke-Entry $app $wrong
            Assert-Refused $run ('phrase <' + $wrong + '>')
            Assert-True ($run.Exit -eq 1) ('phrase <' + $wrong + '> exit=' + $run.Exit)
        }
    }

    Check 'tampered-engine-is-refused' {
        $tamper = Join-Path $engine 'proxy_v4\lib\V4.ps1'
        $libraryHash = (Get-FileHash -LiteralPath $tamper -Algorithm SHA256).Hash
        $originalBytes = $null
        try {
            # Byte-exact backup: restoring through text would change the BOM and the line
            # endings, the file would fail its manifest hash, and every later check would
            # inherit a dirty engine and report that as its own failure.
            $originalBytes = [System.IO.File]::ReadAllBytes($tamper)
            $append = [byte[]](13, 10, 35, 32, 116, 97, 109, 112, 101, 114, 101, 100, 13, 10)
            $tamperedBytes = New-Object byte[] ($originalBytes.Length + $append.Length)
            [System.Array]::Copy($originalBytes, $tamperedBytes, $originalBytes.Length)
            [System.Array]::Copy($append, 0, $tamperedBytes, $originalBytes.Length, $append.Length)
            [System.IO.File]::WriteAllBytes($tamper, $tamperedBytes)
            $run = Invoke-Entry $app $phrase
            Assert-True ($null -ne $run.Result) 'tampered engine result is not parseable'
            # The phrase is the bound one, so the refusal has to come from the engine and
            # not from an authorization mismatch.
            Assert-True ($run.Result.authorized -eq $true) 'the bound phrase was refused, so this does not prove the engine refused'
            Assert-True ($run.Result.ScriptStarted -eq $false) 'tampered engine started a script'
            Assert-True ($run.Result.CompleteSuccess -eq $false) 'tampered engine counted as a success'
            Assert-True (($run.Result.Detail -join ' ') -match 'SHA-256|reviewed|whitelist') 'tampered engine refusal is not specific'
            Assert-True ($run.Exit -eq 1) ('tampered engine exit=' + $run.Exit)
        } finally {
            if ($null -ne $originalBytes) { [System.IO.File]::WriteAllBytes($tamper, $originalBytes) }
        }
        # The restore is part of the check: a dirty engine left here would be reported by
        # the next check instead of this one.
        Assert-True ($null -ne $originalBytes) 'the original engine bytes were never captured'
        $restoredBytes = [System.IO.File]::ReadAllBytes($tamper)
        Assert-True ($restoredBytes.Length -eq $originalBytes.Length) 'tampered engine was not restored to its original length'
        Assert-True ([System.Convert]::ToBase64String($restoredBytes) -ceq [System.Convert]::ToBase64String($originalBytes)) 'tampered engine was not restored byte for byte'
        Assert-True ((Get-FileHash -LiteralPath $tamper -Algorithm SHA256).Hash -eq $libraryHash) 'the restored engine no longer matches the hash the manifest pins'
    }

    Check 'bound-phrase-runs-the-isolated-rehearsal' {
        $run = Invoke-Entry $app $phrase
        Assert-True ($null -ne $run.Result) 'the bound run result is not parseable'
        Assert-True ($run.Exit -eq 0) ('exit=' + $run.Exit + '; reasons=' + (@($run.Result.Reasons) -join ','))
        Assert-True ($run.Result.authorized -eq $true) 'authorization missing'
        Assert-True ($run.Result.grantedBy -eq 'skill-user-phrase') 'grant source missing'
        Assert-True ($run.Result.target -eq $target) ('target is not the bound one: entry=' + [string]$run.Result.target + ' fixture=' + $target)
        Assert-True ($run.Result.ScriptStarted -eq $true) 'script did not start'
        Assert-True ($run.Result.TransactionExit -eq 32) ('transaction exit=' + $run.Result.TransactionExit)
        Assert-True ($run.Result.ProfileRestored -eq $true) 'profile was not restored'
        Assert-True ($run.Result.WritesMatch -eq $true) 'writes do not match the scenario'
        Assert-True ($run.Result.JournalClear -eq $true) 'journal was not cleared'
        Assert-True ($run.Result.LiveUnchanged -eq $true) 'live proxy fingerprint changed'
        Assert-True ($run.Result.CompleteSuccess -eq $true) ('incomplete: ' + ($run.Result.Reasons -join ','))
        Assert-True ($run.Result.Writes.Trim() -eq 'enabled=0 server=old:8080') 'raw writes differ'
    }

    Check 'skill-md-documents-the-three-stages' {
        $skill = Get-Content -LiteralPath (Join-Path $root 'SKILL.md') -Raw -Encoding UTF8
        Assert-True ($skill.Contains('只读诊断')) 'missing read-only diagnosis section'
        Assert-True ($skill.Contains('隔离演练')) 'missing isolated rehearsal section'
        Assert-True ($skill.Contains('需要授权的真实操作')) 'missing authorized real-operation section'
        Assert-True ($skill.Contains('真实生产写入未实现')) 'missing the not-implemented statement'
        Assert-True ($skill.Contains('recovery/Invoke-Recovery.ps1')) 'skill does not point at the recovery entry'
        Assert-True ($skill.Contains('RECOVER-ISOLATED')) 'skill does not explain the bound phrase'
    }
}
finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ('COUNTS=' + $count + ' failures=' + $failures.Count)
if ($failures.Count) { $failures | ForEach-Object { Write-Host ('  - ' + $_) }; exit 1 }
if ($count -eq 0) { exit 2 }
exit 0
