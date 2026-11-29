#Requires -Version 5.1
<#
.SYNOPSIS
  Read-only segmented-latency baseline for the proxy path.  Answers one question:

    "Where does the time go when a browser fetches a foreign page on this
     machine, and which hop is measurable?"

.DESCRIPTION
  Reuses the single probe core in tools/diag-contract.ps1 (Invoke-DiagProbe)
  for the timing matrix, so transport classification, redaction, NO_PROXY
  handling and exit semantics are the ones every other tool already uses.
  The only local curl call is the protocol/reuse variant below, which exists
  because the shared probe does not expose -w %{http_version} or a multi-URL
  invocation; it reuses the contract's classifiers so it cannot invent a new
  status vocabulary.

  PATHS (curl does NOT read the Windows system proxy; a path is used only when
  this script passes -x, and every row records via/proxy so the reader can see
  which hop produced the number):
    DIRECT   no -x, --noproxy "*".  On this machine the IPv4 default route
             points at a tunnel interface, so DIRECT means "OS-routed into
             whatever owns that interface", NOT "out of the physical NIC".
    7897     http://127.0.0.1:7897   (Clash Verge mixed port, rule mode)
    11119    http://127.0.0.1:11119  (local first hop; mihomo uses it as
             dialer-proxy for the static SOCKS5 proxy)

  SEGMENTS: time_namelookup, time_connect, time_appconnect, time_starttransfer,
  time_total, size_download.  Derived: setup = appconnect - connect (proxy
  handshake + remote TLS), wait = starttransfer - appconnect.

  SAMPLING RULES (deliberate, so the numbers mean something):
    * strictly sequential - one curl at a time, never parallel, so a sample
      never competes with another sample for the same uplink
    * -SleepSeconds (default 1s) between two measurements
    * per (path,target) cell: p50, p95, min, max, stdev (jitter), fail rate
    * every cell reports the egress IP it actually observed, when the target
      echoes one

  READ-ONLY GUARANTEES
    * no registry write, no config write, no route/DNS/firewall/TUN change
    * never disables certificate validation (-k / --insecure are never passed)
    * the Clash config and the system proxy are opened read-only; only
      whitelisted scalars are parsed.  Credential keys (username/password/
      secret/uuid/token/subscription url) are skipped, never stored
    * -OutFile is the only file written

  EXIT CODES (shared contract, Get-DiagExitCode):
    0  every planned probe passed
    2  some passed (partial evidence)
    3  nothing passed / nothing measurable

.PARAMETER Paths
  Subset of DIRECT,7897,11119.

.PARAMETER ExpectedEgress
  The documented static egress address.  Used only to label a row MATCH or
  MISMATCH; the script never assumes the address is right.

.PARAMETER SkipExtras
  Skip the MTU / DNS / protocol / chain / reuse probes and emit the matrix only.

.PARAMETER SkipMatrix
  Measure only the extras (cheap re-check of MTU / DNS / protocol / chain /
  reuse).  The matrix is empty, so the run can only ever exit 2 (PARTIAL).

.EXAMPLE
  .\perf-report.ps1
  .\perf-report.ps1 -Json -OutFile baseline.json
  .\perf-report.ps1 -Paths DIRECT,7897 -Samples 3 -SkipExtras
#>
[CmdletBinding()]
param(
    [string[]]$Paths = @('DIRECT', '7897', '11119'),
    [ValidateRange(3, 30)][int]$Samples = 5,
    [int]$TimeoutSec = 15,
    [double]$SleepSeconds = 1.0,
    [string]$ExpectedEgress = '72.245.197.103',
    [switch]$SkipExtras,
    [switch]$SkipMatrix,
    [switch]$Json,
    [string]$OutFile = ''
)
$ErrorActionPreference = 'Continue'

$contractFile = Join-Path $PSScriptRoot 'diag-contract.ps1'
if (-not (Test-Path -LiteralPath $contractFile)) {
    Write-Error ("diag-contract.ps1 not found next to this script: {0}" -f $contractFile)
    exit 3
}
. $contractFile

$pathMap = @{
    'DIRECT' = @{ label = 'DIRECT (OS routing)'; proxy = '' }
    '7897'   = @{ label = 'CLASH-7897 (mixed)'; proxy = 'http://127.0.0.1:7897' }
    '11119'  = @{ label = 'FIRSTHOP-11119'; proxy = 'http://127.0.0.1:11119' }
}

# Declared targets.  Nothing else is contacted.  One row per (path, target).
$targets = @(
    @{ label = 'cloudflare-trace'; class = 'FOREIGN'; url = 'https://www.cloudflare.com/cdn-cgi/trace' }
    @{ label = 'ipify'; class = 'FOREIGN'; url = 'https://api.ipify.org' }
    @{ label = 'baidu'; class = 'DOMESTIC'; url = 'https://www.baidu.com' }
    @{ label = 'ipinfo-ip'; class = 'EGRESS-ECHO'; url = 'https://ipinfo.io/ip' }
    @{ label = 'github'; class = 'FOREIGN-HEAVY'; url = 'https://github.com' }
)

# ------------------------------------------------------------------ statistics

function Get-PerfStats {
    # Thin forwarding only.  The percentile rule, the spread and every statistic live in
    # diag-contract.ps1 (Get-DiagPerfStats); this file keeps no local copy, so a fix there
    # cannot diverge from the numbers printed here.  The returned shape is the same one the
    # previous local implementation produced (n/p50/p95/min/max/stdev/spreadPct), plus jitter.
    param([double[]]$Values)
    return Get-DiagPerfStats -Values $Values
}

function Get-PerfEgressIp {
    param([AllowNull()][string]$Body)
    if (-not $Body) { return $null }
    if ($Body -match '\b(\d{1,3}(?:\.\d{1,3}){3})\b') { return $Matches[1] }
    return $null
}

function Get-PerfCleanErr {
    # curl's own stderr is the evidence; the PowerShell ErrorRecord wrapper that
    # a 2> redirect adds (the localized "at line ... CategoryInfo ..." block) is
    # noise.  Keep the curl line only.  ASCII-only on purpose: this file must
    # survive a round-trip through a non-UTF8 console.
    param([AllowNull()][string]$ErrText)
    if (-not $ErrText) { return '' }
    $e = [string]$ErrText
    # The localized "located at" prefix is built from code points so this file
    # stays ASCII-only; concatenating inside the array literal would be parsed
    # as a numeric cast, so it is built first.
    $locStop = ([string][char]0x6240) + ([string][char]0x5728)
    foreach ($stop in @($locStop, ' At line:', ' CategoryInfo', ' FullyQualifiedErrorId')) {
        $i = $e.IndexOf($stop)
        if ($i -gt 0) { $e = $e.Substring(0, $i) }
    }
    $m = [regex]::Match($e, 'curl:\s*\(\d+\)[^+]*')
    if ($m.Success) { $e = $m.Value }
    return (($e -replace '\s+', ' ').Trim())
}

function Get-PerfMihomoVersion {
    # Read-only: ask the binary itself.  No config touched, no service started.
    foreach ($c in @('C:\Program Files\Clash Verge\verge-mihomo.exe', 'C:\Program Files\Clash Verge\mihomo.exe')) {
        if (-not (Test-Path -LiteralPath $c)) { continue }
        try {
            $v = & $c -v 2>$null | Select-Object -First 1
            if ($v) { return ([string]$v).Trim() }
        }
        catch { }
    }
    return ''
}

# ------------------------------------------------- read-only environment facts

function Get-PerfSystemProxy {
    $k = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    try {
        $p = Get-ItemProperty -Path $k -ErrorAction Stop
        $server = [string]$p.ProxyServer
        return [ordered]@{
            enabled      = ([int]$p.ProxyEnable -eq 1)
            serverMasked = if ($server) { Get-DiagMaskedEndpoint $server } else { '' }
            autoConfig   = if ($p.AutoConfigURL) { 'SET' } else { '' }
            note         = 'curl does not read this value; a browser does'
        }
    }
    catch {
        return [ordered]@{ enabled = $null; serverMasked = ''; error = 'registry_read_failed' }
    }
}

function Get-PerfRoutes {
    $rows = @()
    try { $routes = @(Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction Stop) }
    catch { $routes = @() }
    foreach ($r in $routes) {
        $adp = $null
        try { $adp = Get-NetAdapter -InterfaceIndex $r.InterfaceIndex -ErrorAction Stop } catch { }
        $desc = if ($adp) { [string]$adp.InterfaceDescription } else { '' }
        $rows += [pscustomobject][ordered]@{
            interfaceIndex  = $r.InterfaceIndex
            interfaceAlias  = [string]$r.InterfaceAlias
            description     = $desc
            nextHop         = [string]$r.NextHop
            routeMetric     = [int]$r.RouteMetric
            interfaceMetric = [int]$r.InterfaceMetric
            totalMetric     = [int]$r.RouteMetric + [int]$r.InterfaceMetric
            tunnelLike      = [bool]($desc -match '(?i)tun|sing-tun|wintun|wireguard|tap-')
        }
    }
    $winner = $rows | Sort-Object totalMetric | Select-Object -First 1
    return [ordered]@{
        defaultRoutes  = @($rows)
        winner         = $winner
        winnerIsTunnel = if ($winner) { [bool]$winner.tunnelLike } else { $null }
        explanation    = if ($winner -and $winner.tunnelLike) {
            ('every external IPv4 destination is routed into {0} (description "{1}", metric {2}); DIRECT is therefore a tunnelled path, not a raw NIC path' -f $winner.interfaceAlias, $winner.description, $winner.totalMetric)
        }
        elseif ($winner) {
            ('external IPv4 traffic leaves through {0} (metric {1}): the physical path' -f $winner.interfaceAlias, $winner.totalMetric)
        }
        else { 'no IPv4 default route was readable' }
    }
}

function Get-PerfInterfaceMtu {
    # MTU mismatch is a latency/stall candidate: a tunnel advertising a huge MTU
    # above the real path MTU makes every large segment depend on PMTUD.
    $rows = @()
    try { $ifs = @(Get-NetIPInterface -AddressFamily IPv4 -ErrorAction Stop) } catch { $ifs = @() }
    foreach ($i in $ifs) {
        if ([string]$i.ConnectionState -ne 'Connected') { continue }
        # The loopback pseudo-interface reports an MTU of 4294967295, which does
        # not fit Int32; keep the value as Int64 instead of crashing the row.
        $rows += [pscustomobject][ordered]@{
            interfaceIndex = [int]$i.InterfaceIndex
            alias          = [string]$i.InterfaceAlias
            mtu            = [int64]$i.NlMtu
            metric         = [int64]$i.InterfaceMetric
        }
    }
    # A real NIC/tunnel above 1500 is the interesting case; the loopback pseudo
    # interface reports 4294967295 and is not a path candidate.
    $tun = $rows | Where-Object { $_.mtu -gt 1500 -and $_.mtu -le 65535 -and $_.alias -notmatch '(?i)loopback' }
    return [ordered]@{
        connected = @($rows)
        oversized = @($tun)
        note      = 'an interface MTU above the path MTU only works while PMTUD succeeds; ICMP filtering turns large packets into stalls, not errors'
    }
}

function Get-PerfStack {
    # Which local programs own the path, and what they cost.  No command line,
    # no config path with user data, no credential.
    $rows = @()
    foreach ($p in @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match '(?i)^verge-mihomo$|^clash-verge$|^magicspeed$|^StarSky$' })) {
        $rows += [pscustomobject][ordered]@{
            pid       = $p.Id
            name      = $p.ProcessName
            wsMb      = [Math]::Round($p.WorkingSet64 / 1MB, 1)
            privateMb = [Math]::Round($p.PrivateMemorySize64 / 1MB, 1)
            cpuSec    = [Math]::Round($p.TotalProcessorTime.TotalSeconds, 1)
            startedAt = try { $p.StartTime.ToString('o') } catch { $null }
        }
    }
    $listen = @()
    foreach ($c in @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue)) {
        if ($c.LocalPort -notin @(7897, 7898, 7899, 11119, 9097, 53)) { continue }
        $listen += [pscustomobject][ordered]@{
            localAddress = [string]$c.LocalAddress
            localPort    = [int]$c.LocalPort
            pid          = [int]$c.OwningProcess
            process      = try { (Get-Process -Id $c.OwningProcess -ErrorAction Stop).ProcessName } catch { '' }
        }
    }
    return [ordered]@{ processes = @($rows); listeners = @($listen | Sort-Object localPort) }
}

function Get-PerfTcpStats {
    $c = @(Get-NetTCPConnection -ErrorAction SilentlyContinue)
    $byState = @()
    foreach ($g in @($c | Group-Object State | Sort-Object Count -Descending)) {
        $byState += [pscustomobject][ordered]@{ state = $g.Name; count = $g.Count }
    }
    $byProc = @()
    foreach ($g in @($c | Group-Object OwningProcess | Sort-Object Count -Descending | Select-Object -First 8)) {
        $name = ''
        try { $name = (Get-Process -Id ([int]$g.Name) -ErrorAction Stop).ProcessName } catch { }
        $byProc += [pscustomobject][ordered]@{ pid = [int]$g.Name; process = $name; count = $g.Count }
    }
    $tw = ($byState | Where-Object { $_.state -eq 'TimeWait' } | Select-Object -First 1)
    return [ordered]@{
        total     = $c.Count
        byState   = @($byState)
        byProcess = @($byProc)
        note      = 'a large TimeWait/Established count on the proxy process means high connection churn: every new connection re-pays the chain setup'
    }
}

function Get-PerfClashFacts {
    # Whitelist-only read.  Credential keys are skipped before parsing, so their
    # values are never held in memory or written to the report.
    $p = Join-Path $env:APPDATA 'io.github.clash-verge-rev.clash-verge-rev\clash-verge.yaml'
    $fact = [ordered]@{
        path        = 'clash-verge.yaml (runtime config)'
        readable    = $false
        mode        = $null
        mixedPort   = $null
        ipv6        = $null
        tunEnable   = $null
        ruleCount   = 0
        headRules    = @()
        proxies      = @()
        tcpConcurrent = $null
        unifiedDelay  = $null
        note        = 'credential lines are skipped, never parsed'
    }
    if (-not (Test-Path -LiteralPath $p)) { $fact.error = 'config_not_found'; return $fact }
    try { $lines = @(Get-Content -LiteralPath $p -ErrorAction Stop) }
    catch { $fact.error = 'config_read_failed'; return $fact }
    $fact.readable = $true
    $section = ''
    $cur = $null
    foreach ($line in $lines) {
        if ($line -match '^\s*#') { continue }
        if ($line -match '^\s*$') { continue }
        # hard skip: a credential key never reaches the parser
        if ($line -match '(?i)^\s*(secret|password|passwd|username|user|uuid|token|auth|url)\s*:') {
            if ($section -eq 'proxies' -and $line -match '(?i)^\s*username\s*:') { continue }
            continue
        }
        if ($line -match '^([A-Za-z0-9_-]+):\s*(.*)$') {
            $section = $Matches[1]
            $value = $Matches[2].Trim()
            switch ($section) {
                'mode' { $fact.mode = $value }
                'mixed-port' { $fact.mixedPort = $value }
                'ipv6' { $fact.ipv6 = $value }
                'tcp-concurrent' { $fact.tcpConcurrent = $value }
                'unified-delay' { $fact.unifiedDelay = $value }
            }
            continue
        }
        switch ($section) {
            'tun' { if ($line -match '^\s+enable:\s*(\S+)') { $fact.tunEnable = $Matches[1] } }
            'rules' {
                if ($line -match '^\s*-\s*(.+?)\s*$') {
                    $fact.ruleCount++
                    if ($fact.headRules.Count -lt 4) { $fact.headRules += $Matches[1] }
                }
            }
            'proxies' {
                if ($line -match '^\s*-\s*name:\s*(.+?)\s*$') {
                    $cur = [ordered]@{ name = $Matches[1]; type = $null; server = $null; port = $null; dialerProxy = $null }
                    $fact.proxies += $cur
                }
                elseif ($cur -and $line -match '^\s+(type|server|port|dialer-proxy):\s*(.+?)\s*$') {
                    switch ($Matches[1]) {
                        'type' { $cur.type = $Matches[2] }
                        'server' { $cur.server = $Matches[2] }
                        'port' { $cur.port = $Matches[2] }
                        'dialer-proxy' { $cur.dialerProxy = $Matches[2] }
                    }
                }
            }
        }
    }
    return $fact
}

# ------------------------------------------------------- local curl variant

function Invoke-PerfCurlVariant {
    <#
      Used ONLY for the protocol/reuse extras: the shared probe does not expose
      -w %{http_version} nor a multi-URL invocation.  Classification, redaction
      and NO_PROXY handling are borrowed from the contract so no second status
      vocabulary appears.  It never disables certificate validation.
    #>
    param(
        [Parameter(Mandatory = $true)][string[]]$Urls,
        [string]$ProxyArg = '',
        [string[]]$ExtraArgs = @(),
        [int]$TimeoutSec = 15
    )
    # Additive accounting, same unit as Get-DiagProbeCount: one curl child per invocation.
    $script:PerfVariantCount = [int]$script:PerfVariantCount + 1
    $fmt = 'code=%{http_code};dns=%{time_namelookup};conn=%{time_connect};tls=%{time_appconnect};ttfb=%{time_starttransfer};total=%{time_total};dl=%{size_download};httpv=%{http_version}'
    $cargs = @('-sS', '-m', "$TimeoutSec", '-o', 'NUL', '-w', ($fmt + '\n'))
    if ($ProxyArg) { $cargs += @('-x', $ProxyArg, '--noproxy=') } else { $cargs += @('--noproxy', '*') }
    if ($ExtraArgs.Count) { $cargs += $ExtraArgs }
    $cargs += $Urls

    $snapshot = Get-DiagNoProxySnapshot
    $errFile = [IO.Path]::GetTempFileName()
    $out = @()
    $rc = 1
    $err = ''
    try {
        if ($ProxyArg) { Clear-DiagNoProxy }
        try {
            $raw = & curl.exe @cargs 2> $errFile
            $rc = $LASTEXITCODE
            $out = @($raw)
        }
        catch { $rc = 1; $err = 'curl.exe could not be started' }
        try { $err = (($err + ' ' + [string](Get-Content -LiteralPath $errFile -Raw -ErrorAction SilentlyContinue)) -replace '\s+', ' ').Trim() } catch { }
    }
    finally {
        Remove-Item -LiteralPath $errFile -Force -ErrorAction SilentlyContinue
        Restore-DiagNoProxy -Snapshot $snapshot
    }

    $rows = @()
    foreach ($line in $out) {
        if ($line -notmatch 'code=(\d+);dns=([\d.]+);conn=([\d.]+);tls=([\d.]+);ttfb=([\d.]+);total=([\d.]+);dl=(\d+);httpv=(\S*)') { continue }
        $rows += [pscustomobject][ordered]@{
            httpStatus = if ($Matches[1] -eq '000') { $null } else { [int]$Matches[1] }
            dns        = [double]$Matches[2]
            connect    = [double]$Matches[3]
            tls        = [double]$Matches[4]
            ttfb       = [double]$Matches[5]
            total      = [double]$Matches[6]
            bytes      = [int]$Matches[7]
            httpVersion = [string]$Matches[8]
        }
    }
    $transport = Get-DiagTransportKind -Rc $rc -ErrText (Hide-DiagUserInfo $err)
    if ($rows.Count -gt 0 -and $rc -eq 0) { $transport = 'OK' }
    return [pscustomobject][ordered]@{
        rc        = $rc
        transport = $transport
        err       = (Hide-DiagUserInfo $err)
        transfers = @($rows)
    }
}

# ---------------------------------------------------------- extras: MTU

function Get-PerfMtuProbe {
    # DF ping ladder.  Read-only: it sends ICMP and reads the result.  When ICMP
    # is filtered the answer is UNKNOWN, never "fine".
    param([string[]]$Addresses, [int[]]$Sizes = @(1400, 1450, 1472, 1500, 4000, 8972))
    $out = @()
    foreach ($a in $Addresses) {
        $best = $null
        $detail = @()
        $reachable = $false
        foreach ($sz in $Sizes) {
            $r = & ping.exe -n 1 -w 2000 -f -l $sz $a 2>&1
            $text = (($r | Out-String) -replace '\s+', ' ')
            $ok = [bool]($text -match '(?i)TTL=|bytes=\d+')
            $tooBig = [bool]($text -match '(?i)too large|packet needs to be fragmented')
            $timeout = [bool]($text -match '(?i)timed out|100% packet loss|Request timed out')
            $detail += [pscustomobject][ordered]@{ size = $sz; ok = $ok; tooBig = $tooBig; timeout = $timeout }
            if ($ok) { $reachable = $true; if ($null -eq $best -or $sz -gt $best) { $best = $sz } }
        }
        $verdict = 'UNKNOWN'
        if (-not $reachable) { $verdict = 'NO_ICMP_OR_UNREACHABLE' }
        elseif ($null -ne $best) { $verdict = ('PATH_MTU_AT_LEAST_{0}' -f ($best + 28)) }
        $out += [pscustomobject][ordered]@{
            address  = $a
            maxDfPayload = $best
            pathMtuLowerBound = if ($null -ne $best) { $best + 28 } else { $null }
            verdict  = $verdict
            detail   = @($detail)
            note     = 'ICMP may be filtered end to end; a missing answer is UNKNOWN, not a pass'
        }
        Start-Sleep -Milliseconds 300
    }
    return @($out)
}

# ---------------------------------------------------------- extras: DNS

function Get-PerfDnsTiming {
    param([string[]]$Hosts, [int]$Count = 5)
    $rows = @()
    foreach ($h in $Hosts) {
        $ms = @()
        $addr = @()
        for ($i = 0; $i -lt $Count; $i++) {
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $r = @(Resolve-DnsName -Name $h -Type A -DnsOnly -ErrorAction SilentlyContinue)
            $sw.Stop()
            $ms += $sw.Elapsed.TotalSeconds
            if ($i -eq 0) { $addr = @($r | ForEach-Object { $_.IPAddress } | Where-Object { $_ }) }
            Start-Sleep -Milliseconds 150
        }
        $st = Get-PerfStats $ms
        $rows += [pscustomobject][ordered]@{
            host      = $h
            samples   = $Count
            p50ms     = $st.p50
            maxMs     = $st.max
            stdevMs   = $st.stdev
            addresses = @($addr)
            note      = 'first query may be the only cold one; later samples are cache hits, so p50 understates a cold lookup'
        }
    }
    return @($rows)
}

# ---------------------------------------------------------- measurement

$startedAt = [datetimeoffset]::Now
$measurements = @()
$rawCells = @()
# Every probe result collected by the matrix, for the run-level perf block.
$matrixProbes = @()
# Curl children started by the protocol/reuse extras (Invoke-PerfCurlVariant).
$script:PerfVariantCount = 0

Write-Host ''
Write-Host ('  SEGMENTED LATENCY BASELINE   paths={0}   samples/cell={1}   sleep={2}s' -f ($Paths -join ','), $Samples, $SleepSeconds) -ForegroundColor Cyan
Write-Host ('  ' + ('-' * 104)) -ForegroundColor DarkGray

foreach ($pathKey in $Paths) {
    if ($SkipMatrix) { break }
    if (-not $pathMap.ContainsKey($pathKey)) { Write-Warning ("unknown path '{0}' skipped" -f $pathKey); continue }
    $def = $pathMap[$pathKey]
    foreach ($t in $targets) {
        $runs = @()
        for ($i = 0; $i -lt $Samples; $i++) {
            $runs += Invoke-DiagProbe -Url $t.url -ProxyArg $def.proxy -TimeoutSec $TimeoutSec -ForceIPv4 -CaptureBody
            if ($i -lt ($Samples - 1) -and $SleepSeconds -gt 0) { Start-Sleep -Milliseconds ([int]($SleepSeconds * 1000)) }
        }
        $okRuns = @($runs | Where-Object { $_.ok })
        $badRuns = @($runs | Where-Object { -not $_.ok })
        $firstBad = $badRuns | Select-Object -First 1

        $dnsStats = Get-PerfStats @($okRuns | ForEach-Object { $_.metrics.dns })
        $connStats = Get-PerfStats @($okRuns | ForEach-Object { $_.metrics.connect })
        $tlsStats = Get-PerfStats @($okRuns | ForEach-Object { $_.metrics.tls })
        $ttfbStats = Get-PerfStats @($okRuns | ForEach-Object { $_.metrics.ttfb })
        $totalStats = Get-PerfStats @($okRuns | ForEach-Object { $_.metrics.total })
        $setupMs = @($okRuns | ForEach-Object { [Math]::Round(([double]$_.metrics.tls - [double]$_.metrics.connect) * 1000, 0) })
        $waitMs = @($okRuns | ForEach-Object { [Math]::Round(([double]$_.metrics.ttfb - [double]$_.metrics.tls) * 1000, 0) })
        $setupStats = Get-PerfStats @($setupMs | ForEach-Object { $_ / 1000.0 })
        $waitStats = Get-PerfStats @($waitMs | ForEach-Object { $_ / 1000.0 })

        # Throughput: what is left of time_total after the first byte is body
        # transfer.  A big page that takes seconds here is a bandwidth/chain
        # problem, not a latency problem, so it is reported separately.  It is
        # only computed when the transfer is long enough and the body big enough
        # to be meaningful; otherwise KB/s from a 200-byte echo is pure noise.
        $dlSec = @($okRuns | ForEach-Object { [double]$_.metrics.total - [double]$_.metrics.ttfb } | Where-Object { $_ -gt 0 })
        $dlStats = Get-PerfStats $dlSec
        $thr = @($okRuns | ForEach-Object {
                $d = [double]$_.metrics.total - [double]$_.metrics.ttfb
                if ($d -ge 0.05 -and [double]$_.metrics.downloadBytes -ge 4096) { ([double]$_.metrics.downloadBytes / 1024.0) / $d }
            })
        $thrP50 = $null
        if ($thr.Count) {
            # plain nearest-rank percentile: Get-PerfStats would scale a rate by
            # 1000 the way it scales seconds into milliseconds.
            $s = @($thr | Sort-Object)
            $idx = [Math]::Min($s.Count - 1, [int][Math]::Floor($s.Count * 0.5))
            $thrP50 = [Math]::Round($s[$idx], 0)
        }

        $egress = $null
        foreach ($r in $okRuns) { $e = Get-PerfEgressIp $r.body; if ($e) { $egress = $e; break } }

        # Contract perf block for this cell, produced by the shared function.
        $cellPerf = New-DiagPerfSummary -Probes $runs -Channel 'perf-report-cell' -Via $pathKey `
            -Targets @($t.label) -RetryPolicy 'none'

        $cell = [pscustomobject][ordered]@{
            path        = $pathKey
            pathLabel   = $def.label
            via         = if ($def.proxy) { 'PROXY' } else { 'DIRECT' }
            proxy       = if ($def.proxy) { Get-DiagMaskedEndpoint $def.proxy } else { '' }
            target      = $t.label
            targetClass = $t.class
            url         = (Hide-DiagUserInfo $t.url)
            samples     = $Samples
            pass        = $okRuns.Count
            fail        = $badRuns.Count
            failRatePct = [Math]::Round(100.0 * $badRuns.Count / $Samples, 0)
            transport   = if ($okRuns.Count -eq $Samples) { 'OK' } elseif ($firstBad) { $firstBad.transport } else { 'OK' }
            httpStatus  = if ($firstBad -and -not $firstBad.httpStatus) { $null } elseif ($firstBad) { $firstBad.httpStatus } elseif ($okRuns.Count) { $okRuns[0].httpStatus } else { $null }
            egressIp    = $egress
            egressMatch = if ($egress) { [bool]($egress -eq $ExpectedEgress) } else { $null }
            bytes       = if ($okRuns.Count) { $okRuns[0].metrics.downloadBytes } else { $null }
            dns         = $dnsStats
            connect     = $connStats
            appconnect  = $tlsStats
            ttfb        = $ttfbStats
            total       = $totalStats
            setupMs     = $setupStats
            waitMs      = $waitStats
            download    = $dlStats
            throughputKBsP50 = $thrP50
            err         = if ($firstBad) { Get-PerfCleanErr $firstBad.err } else { '' }
            perf        = $cellPerf
        }
        $measurements += $cell
        $matrixProbes += @($runs)
        Write-Host ('  {0,-7} {1,-16} pass={2}/{3} p50={4,6}ms p95={5,6}ms setup={6,6}ms wait={7,5}ms thr={8,6}KB/s egress={9}' -f `
                $pathKey, $t.label, $cell.pass, $cell.samples, $cell.total.p50, $cell.total.p95, $cell.setupMs.p50, $cell.waitMs.p50,
            $cell.throughputKBsP50, $(if ($egress) { $egress } else { '-' }))
        if ($SleepSeconds -gt 0) { Start-Sleep -Milliseconds ([int]($SleepSeconds * 1000)) }
    }
}

# --------------------------------------------------------------- extras

$extras = [ordered]@{ skipped = [bool]$SkipExtras }
if (-not $SkipExtras) {
    Write-Host ''
    Write-Host '  extras: MTU / DNS / protocol / chain / reuse (read-only)' -ForegroundColor DarkGray

    # MTU: the tunnel interface claims a large MTU; probe the real path.
    $mtuAddresses = @('1.1.1.1', '223.5.5.5')
    $mtu = Get-PerfMtuProbe -Addresses $mtuAddresses
    $extras.mtu = [ordered]@{
        interfaceMtu = Get-PerfInterfaceMtu
        probes       = @($mtu)
    }

    $extras.dns = Get-PerfDnsTiming -Hosts @('www.cloudflare.com', 'api.ipify.org', 'www.baidu.com', 'github.com') -Count 5

    # Protocol: HTTP/2 (default) vs HTTP/1.1 through the same path.  A client
    # without HTTP/2 cannot answer this, and a "comparison" between two HTTP/1.1
    # runs would be a fabricated protocol effect - so capability is measured
    # first and the result is UNKNOWN when the client cannot speak h2.
    $curlFeatures = ''
    try { $curlFeatures = ((& curl.exe -V 2>$null) -join ' ') } catch { $curlFeatures = '' }
    $hasHttp2 = [bool]($curlFeatures -match 'HTTP2')
    $proto = @()
    if (-not $hasHttp2) {
        $proto += [pscustomobject][ordered]@{
            mode        = 'http2-vs-http1.1'
            supported   = $false
            httpVersion = ''
            p50Ms       = $null
            p95Ms       = $null
            n           = 0
            verdict     = 'UNKNOWN_CLIENT_HAS_NO_HTTP2'
            note        = 'this curl build has no HTTP2 feature, so no h2 sample exists; a browser speaking h2 to the same origin is NOT measurable with this tool'
            err         = ''
        }
    }
    else {
        foreach ($mode in @(@{ name = 'h2'; args = @() }, @{ name = 'http1.1'; args = @('--http1.1') })) {
            $totals = @(); $versions = @(); $errs = @()
            for ($i = 0; $i -lt 3; $i++) {
                $res = Invoke-PerfCurlVariant -Urls @('https://www.cloudflare.com/cdn-cgi/trace') -ProxyArg 'http://127.0.0.1:7897' -ExtraArgs $mode.args -TimeoutSec $TimeoutSec
                if ($res.transfers.Count) {
                    $totals += $res.transfers[0].total
                    $versions += $res.transfers[0].httpVersion
                }
                else { $errs += $res.err }
                Start-Sleep -Milliseconds 800
            }
            $st = Get-PerfStats $totals
            $observed = @($versions | Sort-Object -Unique) -join ','
            $proto += [pscustomobject][ordered]@{
                mode        = $mode.name
                supported   = $true
                httpVersion = $observed
                p50Ms       = $st.p50
                p95Ms       = $st.p95
                n           = $st.n
                verdict     = if ($mode.name -eq 'h2' -and $observed -notmatch '^2') { 'NO_H2_OBSERVED' } else { 'MEASURED' }
                note        = ''
                err         = Get-PerfCleanErr (@($errs | Select-Object -First 1) -join '')
            }
        }
    }
    $extras.protocol = @($proto)

    # Chain overhead: plain HTTP (no TLS) isolates the proxy setup cost, so the
    # 7897-vs-11119 delta is the extra hop the dialer-proxy chain adds.
    $chain = @()
    foreach ($pathKey in @('7897', '11119', 'DIRECT')) {
        if (-not $pathMap.ContainsKey($pathKey)) { continue }
        $def = $pathMap[$pathKey]
        $ttfb = @(); $conn = @()
        for ($i = 0; $i -lt 3; $i++) {
            $r = Invoke-DiagProbe -Url 'http://api.ipify.org' -ProxyArg $def.proxy -TimeoutSec $TimeoutSec -ForceIPv4
            if ($r.ok) { $ttfb += $r.metrics.ttfb; $conn += $r.metrics.connect }
            Start-Sleep -Milliseconds 800
        }
        $chain += [pscustomobject][ordered]@{
            path       = $pathKey
            samples    = $ttfb.Count
            connectP50 = (Get-PerfStats $conn).p50
            ttfbP50    = (Get-PerfStats $ttfb).p50
            ttfbP95    = (Get-PerfStats $ttfb).p95
        }
    }
    $extras.chainHttpOnly = @($chain)

    # Reuse: two same-origin URLs in one curl invocation keeps the connection
    # (and therefore the chain) alive; two invocations pay the setup twice.
    $reuseTotals = @(); $reuseFirst = @(); $reuseSecond = @(); $reuseVersions = @()
    for ($i = 0; $i -lt 3; $i++) {
        $res = Invoke-PerfCurlVariant -Urls @('https://www.cloudflare.com/cdn-cgi/trace', 'https://www.cloudflare.com/robots.txt') -ProxyArg 'http://127.0.0.1:7897' -TimeoutSec $TimeoutSec
        if ($res.transfers.Count -ge 2) {
            $reuseFirst += $res.transfers[0].total
            $reuseSecond += $res.transfers[1].total
            $reuseVersions += $res.transfers[0].httpVersion
            $reuseTotals += ($res.transfers[0].total + $res.transfers[1].total)
        }
        Start-Sleep -Milliseconds 800
    }
    $sep = 0.0
    foreach ($m in @($measurements | Where-Object { $_.path -eq '7897' -and $_.target -eq 'cloudflare-trace' })) {
        if ($m.total.p50) { $sep = [double]$m.total.p50 / 1000.0 }
    }
    $reuseP50 = (Get-PerfStats $reuseTotals).p50
    $extras.reuse = [ordered]@{
        sameOrigin     = 'www.cloudflare.com x2 in one invocation via 7897'
        httpVersion    = (@($reuseVersions | Sort-Object -Unique) -join ',')
        n              = $reuseTotals.Count
        firstP50Ms     = (Get-PerfStats $reuseFirst).p50
        secondP50Ms    = (Get-PerfStats $reuseSecond).p50
        pairTotalP50Ms = $reuseP50
        separate2xP50Ms = if ($sep -gt 0) { [Math]::Round($sep * 2 * 1000, 0) } else { $null }
        savedPerPairMs = if ($sep -gt 0 -and $null -ne $reuseP50) { [Math]::Round(($sep * 2 * 1000) - $reuseP50, 0) } else { $null }
        note           = 'a browser reuses one connection per origin for many requests, so this pair saving is the per-request benefit already available without any config change'
    }
}

# -------------------------------------------------------------- facts + verdict

$envFacts = [ordered]@{
    capturedAt   = [datetimeoffset]::Now.ToString('o')
    host         = $env:COMPUTERNAME
    systemProxy  = Get-PerfSystemProxy
    routes       = Get-PerfRoutes
    stack        = Get-PerfStack
    tcp          = Get-PerfTcpStats
    clash        = Get-PerfClashFacts
    mihomo       = Get-PerfMihomoVersion
    curl         = Get-DiagCurlVersion
}

$pass = ($measurements | Measure-Object pass -Sum).Sum
$fail = ($measurements | Measure-Object fail -Sum).Sum
# An extras-only run measured nothing of the matrix, so it can never claim a
# full pass: it is PARTIAL by construction.
$exitCode = if ($SkipMatrix) { $script:DiagExit.PARTIAL } else { Get-DiagExitCode -Pass ([int]$pass) -Total ([int]($pass + $fail)) }

# Egress identity per path: does each path really leave through the declared
# static address?  A mismatch is a finding, not a failure.
$egressByPath = [ordered]@{}
foreach ($m in $measurements) {
    if (-not $m.egressIp) { continue }
    if (-not $egressByPath.Contains($m.path)) { $egressByPath[$m.path] = @() }
    if ($egressByPath[$m.path] -notcontains $m.egressIp) { $egressByPath[$m.path] += $m.egressIp }
}

# Derived: is the dialer-proxy chain paying an extra handshake on every new
# connection?  Compare the same target on 7897 vs 11119.  Only measurable
# quantities are used: connect (local TCP to the proxy) and appconnect
# (proxy setup + remote TLS).
$chainDelta = @()
foreach ($t in $targets) {
    $a = $measurements | Where-Object { $_.path -eq '7897' -and $_.target -eq $t.label } | Select-Object -First 1
    $b = $measurements | Where-Object { $_.path -eq '11119' -and $_.target -eq $t.label } | Select-Object -First 1
    if (-not $a -or -not $b) { continue }
    if ($null -eq $a.appconnect.p50 -or $null -eq $b.appconnect.p50) { continue }
    $chainDelta += [pscustomobject][ordered]@{
        target            = $t.label
        connectP50_7897   = $a.connect.p50
        connectP50_11119  = $b.connect.p50
        connectDeltaMs    = if ($null -ne $a.connect.p50 -and $null -ne $b.connect.p50) { $a.connect.p50 - $b.connect.p50 } else { $null }
        appconnectP50_7897 = $a.appconnect.p50
        appconnectP50_11119 = $b.appconnect.p50
        setupDeltaMs      = $a.appconnect.p50 - $b.appconnect.p50
        setupP50_7897     = $a.setupMs.p50
        setupP50_11119    = $b.setupMs.p50
        note              = 'connect is measured to the LOCAL proxy port (milliseconds); the remote handshake of every hop lands in appconnect, so the appconnect delta is the chain cost a new connection pays'
    }
}

# Unknowns are listed, never guessed.  Anything this tool cannot measure is
# named here so the report cannot imply coverage it does not have.
$unknowns = @(
    'first-hop node (StarSky/magicspeed upstream) internal latency: only its local intake is observable, not its own handshake/RTT decomposition',
    'static SOCKS5 server (72.245.197.103) RTT and load: measured only as part of appconnect, never isolated',
    'server-side time (origin processing, CDN edge selection, TCP congestion control of the exit)',
    'Wi-Fi link quality and the ISP access network beyond the local default route',
    'browser-side cost (renderer, extension, QUIC, per-origin connection pool) - this probe is not a browser',
    'UDP/QUIC behaviour: not tested here (see webrtc-probe.ps1)',
    'packet loss and retransmission (needs packet capture, out of scope for a read-only timing tool)'
)

# Run-level perf block: every matrix probe, rendered by the shared contract function.
# It carries firstFailureRate and retrySuccessRate as separate fields; this report never
# retries, so retrySuccessRate is null and cannot be confused with a post-retry rate.
$overallPerf = New-DiagPerfSummary -Probes $matrixProbes -Channel 'perf-report-matrix' `
    -Via 'mixed (DIRECT/7897/11119)' -Targets @($targets | ForEach-Object { $_.label }) -RetryPolicy 'none'

$result = [ordered]@{
    observedAt   = $startedAt.ToString('o')
    finishedAt   = [datetimeoffset]::Now.ToString('o')
    tool         = 'perf-report.ps1'
    readOnly     = $true
    contract     = Get-DiagContractInfo
    targets      = @($targets | ForEach-Object { [ordered]@{ label = $_.label; class = $_.class; url = (Hide-DiagUserInfo $_.url) } })
    pathsPlanned = @($Paths)
    expectedEgress = $ExpectedEgress
    systemProxyNote = 'curl ignores the Windows system proxy; only rows with via=PROXY went through an explicit -x hop. A browser follows the system proxy, so 7897 is the browser path.'
    env          = $envFacts
    matrix       = @($measurements)
    egressByPath = $egressByPath
    chainDelta   = @($chainDelta)
    extras       = $extras
    perf         = $overallPerf
    perfConnections = [ordered]@{
        probeInvocations   = (Get-DiagProbeCount)
        variantInvocations = [int]$script:PerfVariantCount
        curlChildren       = (Get-DiagProbeCount) + [int]$script:PerfVariantCount
        basis              = 'one curl child per invocation (Invoke-DiagProbe / Invoke-PerfCurlVariant); curl does not share a connection between processes, so each child opens at least one fresh TCP connection. This is a measured invocation count, not an estimate of sockets.'
        retries            = 0
        retryNote          = 'this report retries nothing: retrySuccessRate is null in every perf block, so first-attempt failure is never mixed with post-retry success'
    }
    summary      = [ordered]@{
        pass      = [int]$pass
        fail      = [int]$fail
        passRate  = if (($pass + $fail) -gt 0) { [Math]::Round(100.0 * $pass / ($pass + $fail), 0) } else { 0 }
        exitCode  = $exitCode
    }
    unknowns     = @($unknowns)
}

if ($Json) {
    # NOTE: $Json is the [switch] parameter and is type-locked, so the payload
    # must live in a differently named variable.
    $jsonText = $result | ConvertTo-Json -Depth 12
    if ($OutFile) {
        $dir = Split-Path -Parent $OutFile
        if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        Set-Content -LiteralPath $OutFile -Value $jsonText -Encoding UTF8
        Write-Host ("  json written: {0}" -f $OutFile) -ForegroundColor DarkGray
    }
    Write-Output $jsonText
}
else {
    Write-Host ''
    Write-Host ('  ' + ('=' * 104)) -ForegroundColor DarkGray
    Write-Host ('  {0,-7} {1,-16} {2,-5} {3,-6} {4,-6} {5,-6} {6,-6} {7,-6} {8,-7} {9,-8} {10}' -f 'path', 'target', 'pass', 'dnsP50', 'connP50', 'tlsP50', 'ttfbP50', 'totP50', 'totP95', 'KB/s', 'egress') -ForegroundColor DarkGray
    foreach ($m in $measurements) {
        Write-Host ('  {0,-7} {1,-16} {2,-5} {3,-6} {4,-6} {5,-6} {6,-6} {7,-6} {8,-7} {9,-8} {10}' -f `
                $m.path, $m.target, ('{0}/{1}' -f $m.pass, $m.samples), $m.dns.p50, $m.connect.p50, $m.appconnect.p50, $m.ttfb.p50, $m.total.p50, $m.total.p95,
            $m.throughputKBsP50, $(if ($m.egressIp) { $m.egressIp } else { '-' }))
    }
    Write-Host ''
    Write-Host ('  system proxy : enabled={0} server={1}  (curl ignores it; browsers follow it)' -f $envFacts.systemProxy.enabled, $envFacts.systemProxy.serverMasked) -ForegroundColor DarkGray
    if ($envFacts.routes.winner) {
        Write-Host ('  ipv4 default : {0} -> {1} (metric {2}) tunnel={3}' -f $envFacts.routes.winner.interfaceAlias, $envFacts.routes.winner.nextHop, $envFacts.routes.winner.totalMetric, $envFacts.routes.winnerIsTunnel) -ForegroundColor DarkGray
    }
    if ($envFacts.clash.readable) {
        Write-Host ('  clash        : mode={0} mixed-port={1} tun.enable(file)={2} ipv6={3} rules={4}' -f $envFacts.clash.mode, $envFacts.clash.mixedPort, $envFacts.clash.tunEnable, $envFacts.clash.ipv6, $envFacts.clash.ruleCount) -ForegroundColor DarkGray
    }
    foreach ($k in $egressByPath.Keys) {
        $v = @($egressByPath[$k])
        $mark = if ($v.Count -eq 1 -and $v[0] -eq $ExpectedEgress) { 'MATCH' } else { 'MISMATCH' }
        Write-Host ('  egress[{0}] = {1}  -> {2} (declared {3})' -f $k, ($v -join ','), $mark, $ExpectedEgress) -ForegroundColor DarkGray
    }
    if ($chainDelta.Count) {
        Write-Host ''
        Write-Host '  chain delta (7897 vs 11119, same target):' -ForegroundColor DarkGray
        foreach ($d in $chainDelta) {
            Write-Host ('    {0,-16} connect {1}ms vs {2}ms  appconnect {3}ms vs {4}ms  delta={5}ms' -f $d.target, $d.connectP50_7897, $d.connectP50_11119, $d.appconnectP50_7897, $d.appconnectP50_11119, $d.setupDeltaMs)
        }
    }
    if (-not $SkipExtras) {
        Write-Host ''
        if ($extras.mtu) {
            foreach ($o in @($extras.mtu.interfaceMtu.oversized)) {
                Write-Host ('  mtu          : {0} claims MTU {1} (metric {2}) - above 1500, so PMTUD decides whether large packets pass' -f $o.alias, $o.mtu, $o.metric) -ForegroundColor DarkGray
            }
            foreach ($p in @($extras.mtu.probes)) {
                Write-Host ('  mtu probe    : {0,-12} verdict={1} maxDfPayload={2}' -f $p.address, $p.verdict, $p.maxDfPayload) -ForegroundColor DarkGray
            }
        }
        foreach ($d in @($extras.dns)) {
            Write-Host ('  dns          : {0,-22} p50={1}ms max={2}ms (cache hits after the first query)' -f $d.host, $d.p50ms, $d.maxMs) -ForegroundColor DarkGray
        }
        foreach ($p in @($extras.protocol)) {
            $p50 = if ($null -ne $p.p50Ms) { $p.p50Ms } else { '-' }
            $p95 = if ($null -ne $p.p95Ms) { $p.p95Ms } else { '-' }
            Write-Host ('  protocol     : {0,-18} {1,-6} n={2} p50={3}ms p95={4}ms verdict={5}' -f $p.mode, $p.httpVersion, $p.n, $p50, $p95, $p.verdict) -ForegroundColor DarkGray
        }
        foreach ($c2 in @($extras.chainHttpOnly)) {
            Write-Host ('  chain (http) : {0,-7} n={1} connectP50={2}ms ttfbP50={3}ms ttfbP95={4}ms' -f $c2.path, $c2.samples, $c2.connectP50, $c2.ttfbP50, $c2.ttfbP95) -ForegroundColor DarkGray
        }
        if ($extras.reuse) {
            $pairTxt = if ($null -ne $extras.reuse.pairTotalP50Ms) { $extras.reuse.pairTotalP50Ms } else { '-' }
            $sepTxt = if ($null -ne $extras.reuse.separate2xP50Ms) { $extras.reuse.separate2xP50Ms } else { '-' }
            $savTxt = if ($null -ne $extras.reuse.savedPerPairMs) { $extras.reuse.savedPerPairMs } else { '-' }
            Write-Host ('  reuse        : pair={0}ms vs separate 2x={1}ms  saved/pair={2}ms  (http {3})' -f $pairTxt, $sepTxt, $savTxt, $extras.reuse.httpVersion) -ForegroundColor DarkGray
        }
    }
    $c = if ($exitCode -eq 0) { 'Green' } elseif ($exitCode -eq 2) { 'Yellow' } else { 'Red' }
    Write-Host ''
    Write-Host ('  perf         : samples={0} success={1} failure={2} firstFailureRate={3}% retrySuccessRate={4} p50={5}ms p95={6}ms jitter={7}%' -f `
            $overallPerf.samples, $overallPerf.success, $overallPerf.failure, $overallPerf.firstFailureRate, $(if ($null -eq $overallPerf.retrySuccessRate) { 'n/a' } else { "$($overallPerf.retrySuccessRate)%" }),
        $overallPerf.total.p50, $overallPerf.total.p95, $overallPerf.jitter) -ForegroundColor DarkGray
    Write-Host ('  connections  : curl children={0} (probes={1} + variants={2}); one fresh connection each, no retries' -f `
            ($result.perfConnections.curlChildren), $result.perfConnections.probeInvocations, $result.perfConnections.variantInvocations) -ForegroundColor DarkGray
    if ($overallPerf.errorKinds.Count -gt 0) {
        Write-Host ('  error kinds  : {0}' -f (($overallPerf.errorKinds.Keys | ForEach-Object { '{0}={1}' -f $_, $overallPerf.errorKinds[$_] }) -join ' ')) -ForegroundColor DarkGray
    }
    if ($SkipMatrix) {
        Write-Host ('  RESULT extras-only (matrix skipped)  exit={0}' -f $exitCode) -ForegroundColor Yellow
    }
    else {
        Write-Host ('  RESULT {0}/{1} pass ({2}%)  exit={3}' -f $pass, ($pass + $fail), $result.summary.passRate, $exitCode) -ForegroundColor $c
    }
    Write-Host ('  not measured : {0}' -f (($unknowns | ForEach-Object { ($_ -split ':')[0] }) -join '; ')) -ForegroundColor DarkGray
    Write-Host ''
}

# 0 every planned probe passed, 2 partial, 3 nothing measurable.
exit $exitCode

