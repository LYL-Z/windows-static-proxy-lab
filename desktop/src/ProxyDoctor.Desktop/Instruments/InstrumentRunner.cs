using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using ProxyDoctor.Desktop.Diagnosis;

namespace ProxyDoctor.Desktop.Instruments;

/// <summary>
/// Request-level facts the visualiser is allowed to use, recorded while the area runs. They are
/// kept out of <see cref="DiagnosisItemViewModel"/> on purpose: the state machine owns the status
/// vocabulary, and this owns the counts. A string-typed evidence table is not a place to carry
/// arithmetic.
/// </summary>
public sealed record AreaFacts(int Samples, int Failures, string? ErrorClass, TimeSpan Duration, DateTimeOffset MeasuredAt, IReadOnlyList<string> Notes)
{
    public static readonly AreaFacts Empty =
        new(0, 0, null, TimeSpan.Zero, default, Array.Empty<string>());

    /// <summary>Never-null view of <see cref="Notes"/> for the presentation layer.</summary>
    public IReadOnlyList<string> SafeNotes => Notes ?? Array.Empty<string>();
}

/// <summary>
/// The real, read-only executor behind the 10 check groups. It exists so the instrument is driven
/// by evidence instead of sample data. Every branch below either measures something on this machine
/// or returns <see cref="DiagnosisStatus.Unsupported"/> with the reason it could not — no branch
/// guesses a pass.
///
/// Sources, all of which the app already used elsewhere and none of which write anything:
///   software-env      EnginePackage.Resolve()      shipped-file whitelist + hash check
///   system-proxy      CheckRunner "selection"      HKCU Internet Settings
///   client-listen     CheckRunner "listeners" + NetworkReader.ReadObservation
///   reachability      HttpsProbe.SampleAsync + LiveChecks.ClaudeStatusAsync (real GETs, headers only)
///   ip-family         CheckRunner "ipv4" / "ipv6"
///   dns-doh           CheckRunner "dns" / "doh"
///   udp-webrtc        CheckRunner "udp" / "webrtc"
///   transfer          no read-only throughput probe exists in this build
///   performance       the phase latencies measured by the areas above
///   config-recovery   EnginePackage + IntentStore + RecoveryConsent (all reads)
/// </summary>
public sealed class InstrumentRunner : IDiagnosisRunner
{
    private readonly object _gate = new();
    private readonly Dictionary<string, AreaFacts> _facts = new(StringComparer.Ordinal);
    private readonly List<double> _latencies = new();

    /// <summary>
    /// Verification-only: an extra real probe target for the reachability area. Used to capture the
    /// Fail rendering with a request that genuinely failed (name resolution error) instead of
    /// painting a fake red row. Null in normal runs.
    /// </summary>
    public string? FaultTarget { get; set; }

    /// <summary>
    /// Verification-only: run the four network groups without sending any request, so they end as
    /// Unsupported ("not measured in this run") instead of being fabricated. Used to capture the
    /// 覆盖不足 ending with real coverage numbers (4 measured of 10) rather than a mocked status.
    /// </summary>
    public bool SkipNetworkProbes { get; set; }

    public IReadOnlyDictionary<string, AreaFacts> Facts
    {
        get { lock (_gate) return new Dictionary<string, AreaFacts>(_facts, StringComparer.Ordinal); }
    }

    public AreaFacts FactsFor(string id)
    {
        lock (_gate) return _facts.TryGetValue(id, out var facts) ? facts : AreaFacts.Empty;
    }

    public void Reset()
    {
        lock (_gate)
        {
            _facts.Clear();
            _latencies.Clear();
        }
    }

    public async Task<DiagnosisItemResult> RunItemAsync(DiagnosisArea area, CancellationToken cancellationToken)
    {
        if (area is null) throw new ArgumentNullException(nameof(area));
        var watch = Stopwatch.StartNew();
        var measuredAt = DateTimeOffset.Now;
        AreaFacts facts;
        DiagnosisItemResult result;
        try
        {
            (result, facts) = area.Id switch
            {
                "software-env" => SoftwareEnvironment(watch, measuredAt),
                "system-proxy" => await SystemProxyAsync(watch, measuredAt, cancellationToken).ConfigureAwait(false),
                "client-listen" => ClientListen(watch, measuredAt),
                "reachability" => SkipNetworkProbes
                    ? NotAttempted("国内外可达性", watch, measuredAt)
                    : await ReachabilityAsync(watch, measuredAt, cancellationToken).ConfigureAwait(false),
                "ip-family" => await AddressFamilyAsync(watch, measuredAt, cancellationToken).ConfigureAwait(false),
                "dns-doh" => SkipNetworkProbes
                    ? NotAttempted("DNS 与 DoH", watch, measuredAt)
                    : await DnsAsync(watch, measuredAt, cancellationToken).ConfigureAwait(false),
                "udp-webrtc" => SkipNetworkProbes
                    ? NotAttempted("UDP 与 WebRTC", watch, measuredAt)
                    : await UdpAsync(watch, measuredAt, cancellationToken).ConfigureAwait(false),
                "transfer" => Transfer(watch, measuredAt),
                "performance" => SkipNetworkProbes
                    ? NotAttempted("网络性能", watch, measuredAt)
                    : Performance(watch, measuredAt),
                "config-recovery" => ConfigRecovery(watch, measuredAt),
                _ => (new DiagnosisItemResult(DiagnosisStatus.Unsupported,
                    "这个检查组没有只读执行器，本次没有测量。"), AreaFacts.Empty with { MeasuredAt = measuredAt })
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var failed = new DiagnosisItemResult(DiagnosisStatus.Fail,
                "读取证据时抛出 " + ex.GetType().Name + "，这次没有拿到有效证据。",
                new DiagnosisEvidence(area.Title, "本机只读读取", 1, 0, 1, watch.Elapsed, ex.GetType().Name,
                    measuredAt, new[] { new DiagnosisEvidenceRow("错误信息", ex.Message) }));
            facts = new AreaFacts(1, 1, ex.GetType().Name, watch.Elapsed, measuredAt, new[] { ex.Message });
            lock (_gate) _facts[area.Id] = facts;
            return failed;
        }
        finally
        {
            watch.Stop();
        }

        lock (_gate) _facts[area.Id] = facts;
        return result;
    }

    // ------------------------------------------------------------------ areas

    private static (DiagnosisItemResult, AreaFacts) SoftwareEnvironment(Stopwatch watch, DateTimeOffset at)
    {
        var engine = EnginePackage.Resolve();
        var assembly = typeof(InstrumentRunner).Assembly.GetName();
        var notes = new List<string>
        {
            "系统 " + Environment.OSVersion.VersionString,
            "运行时 " + RuntimeInformation.FrameworkDescription,
            "程序 " + (assembly.Name ?? "ProxyDoctor") + " " + (assembly.Version?.ToString() ?? "未知版本"),
            "打包引擎 " + (engine.Ok ? "白名单完整" : engine.Detail)
        };
        var evidence = new DiagnosisEvidence(
            "打包依赖与引擎白名单",
            "%BASE%\\engine 与运行中的程序集",
            1,
            engine.Ok ? 1 : 0,
            engine.Ok ? 0 : 1,
            watch.Elapsed,
            engine.Ok ? null : "EnginePackage",
            at,
            new[]
            {
                new DiagnosisEvidenceRow("引擎目录", engine.EngineRoot ?? "—"),
                new DiagnosisEvidenceRow("白名单文件", engine.Files.Count.ToString(CultureInfo.InvariantCulture))
            });
        var status = engine.Ok ? DiagnosisStatus.Pass : DiagnosisStatus.Fail;
        var summary = engine.Ok
            ? "只读读取了系统/运行时版本和打包引擎白名单；文件都在。"
            : "打包引擎白名单不完整：" + engine.Detail;
        return (new DiagnosisItemResult(status, summary, evidence),
            new AreaFacts(1, engine.Ok ? 0 : 1, engine.Ok ? null : "EnginePackage", watch.Elapsed, at, notes));
    }

    private static async Task<(DiagnosisItemResult, AreaFacts)> SystemProxyAsync(
        Stopwatch watch, DateTimeOffset at, CancellationToken token)
    {
        var check = await CheckRunner.RunOne("selection", token).ConfigureAwait(false);
        var outcome = MapEvidence(check.State);
        var notes = new List<string> { check.Method, check.Detail };
        var evidence = Evidence("当前用户的代理开关", "HKCU Internet Settings", 1,
            check.State == EvidenceState.Fault ? 0 : 1, check.State == EvidenceState.Fault ? 1 : 0,
            watch.Elapsed, check.State == EvidenceState.Fault ? "ProxySelection" : null, check.SampledAt, notes);
        return (Result(outcome, check.Detail, evidence),
            new AreaFacts(1, check.State == EvidenceState.Fault ? 1 : 0,
                check.State == EvidenceState.Fault ? "ProxySelection" : null, watch.Elapsed, at, notes));
    }

    private static (DiagnosisItemResult, AreaFacts) ClientListen(Stopwatch watch, DateTimeOffset at)
    {
        var read = NetworkReader.ReadListeners();
        var clients = NetworkReader.ReadClients();
        var observation = NetworkReader.ReadObservation(read);
        var notes = new List<string>
        {
            "进程：" + (clients.Count == 0 ? "没有发现 StarSky 或 Clash" : string.Join("、", clients)),
            "回环监听：" + (read.Rows.Count == 0 ? "没有读到" : string.Join("；", read.Rows.Select(row => row.Port + " " + row.ProcessName))),
            "核心运行 " + Describe(observation.CoreRunning) + " · 混合端口 " + Describe(observation.MixedPortOpen)
                + " · 首跳 " + Describe(observation.FirstHopOpen)
        };
        if (!read.Complete)
        {
            var unknown = Evidence("客户端进程与回环监听", "netstat -ano + 进程名", 1, 0, 0, watch.Elapsed, "ListenerReadIncomplete", at,
                new[] { "监听读取超时或不完整，不能把缺少的行当成端口已关闭。" });
            return (new DiagnosisItemResult(DiagnosisStatus.Unsupported,
                    "监听读取不完整，这次不给结论：缺行不等于端口已关闭。", unknown),
                new AreaFacts(1, 0, "ListenerReadIncomplete", watch.Elapsed, at, notes));
        }
        var samples = Math.Max(1, read.Rows.Count);
        var coreDown = observation.CoreRunning == false && clients.Count > 0;
        var portDown = observation.CoreRunning == true && observation.MixedPortOpen == false;
        var firstHopDown = observation.FirstHopExpected == true && observation.FirstHopOpen == false;
        if (coreDown || portDown || firstHopDown)
        {
            var cause = coreDown ? "CoreDown" : portDown ? "MixedPortClosed" : "FirstHopDown";
            var fail = Evidence("客户端进程与回环监听", "netstat -ano + 进程名", samples, 0, 1, watch.Elapsed, cause, at, notes);
            return (new DiagnosisItemResult(DiagnosisStatus.Fail,
                    "本机客户端证据相互矛盾：" + (coreDown ? "有客户端进程但核心没有运行。" : portDown ? "核心在运行但混合端口没有监听。" : "首跳进程在但没有监听。"),
                    fail),
                new AreaFacts(samples, 1, cause, watch.Elapsed, at, notes));
        }
        if (clients.Count == 0 && read.Rows.Count == 0)
        {
            var warn = Evidence("客户端进程与回环监听", "netstat -ano + 进程名", 1, 1, 0, watch.Elapsed, null, at, notes);
            return (new DiagnosisItemResult(DiagnosisStatus.Warn,
                    "没有发现代理客户端进程，也没有代理回环监听；这台机器这次不需要它们。", warn),
                new AreaFacts(1, 0, null, watch.Elapsed, at, notes));
        }
        var pass = Evidence("客户端进程与回环监听", "netstat -ano + 进程名", samples, samples, 0, watch.Elapsed, null, at, notes);
        return (new DiagnosisItemResult(DiagnosisStatus.Pass,
                "进程与回环监听一致；监听正常不等于上游可用。", pass),
            new AreaFacts(samples, 0, null, watch.Elapsed, at, notes));
    }

    private async Task<(DiagnosisItemResult, AreaFacts)> ReachabilityAsync(
        Stopwatch watch, DateTimeOffset at, CancellationToken token)
    {
        var verificationTargets = (FaultTarget ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        List<ProbeFact> probes;
        if (verificationTargets.Length > 0)
        {
            // Verification build only: this group is pointed at deliberately unreachable targets.
            // Each request is a real HTTP GET through the same path as every other probe and really
            // fails (the hosts do not resolve), so the Fail rendering is produced by failed requests
            // rather than by a painted red row. Several targets share one error class on purpose:
            // that is how "N failed requests, ONE outage" becomes visible in the screenshots.
            // Normal runs never take this branch.
            probes = new List<ProbeFact>(verificationTargets.Length);
            foreach (var target in verificationTargets)
            {
                ProbeTransport.Shared.RefreshForProxyState();
                var fault = await ProbeScheduler.Shared.RunAsync(
                    new ProbeRequest(target, HttpsProbe.Via, ProbeDeadlines.Default.Https,
                        HttpCompletionOption.ResponseHeadersRead),
                    token).ConfigureAwait(false);
                probes.Add(fault.ToProbeFact("验证用目标（故意不可达）"));
            }
        }
        else
        {
            probes = (await HttpsProbe.SampleAsync(token).ConfigureAwait(false)).ToList();
            probes.Add(await LiveChecks.ClaudeStatusAsync(token).ConfigureAwait(false));
        }

        var failures = probes.Count(probe => probe.StatusCode is null || probe.StatusCode >= 400 || probe.Error is not null);
        var notes = probes.Select(probe => probe.Target + " "
            + (probe.StatusCode is { } code ? "HTTP " + code : probe.Error ?? "无响应")
            + " · " + probe.ElapsedMs + " ms").ToList();
        foreach (var probe in probes) AddLatency(probe.ElapsedMs);
        var errorClass = probes.Where(probe => probe.StatusCode is null)
            .Select(probe => probe.ErrorKind)
            .FirstOrDefault(kind => !string.IsNullOrWhiteSpace(kind));
        var evidence = Evidence("境内外与官方状态目标", "系统代理路径，只读响应头",
            probes.Count, probes.Count - failures, failures, watch.Elapsed, errorClass, at, notes);
        var outcome = failures == 0 ? DiagnosisStatus.Pass
            : failures == probes.Count ? DiagnosisStatus.Fail
            : DiagnosisStatus.Warn;
        var summary = failures == 0
            ? $"{probes.Count} 个目标都拿到了响应；一个站点的响应不代表其他应用。"
            : $"{failures} / {probes.Count} 个目标没有拿到响应；逐项见证据表。";
        return (new DiagnosisItemResult(outcome, summary, evidence),
            new AreaFacts(probes.Count, failures, errorClass, watch.Elapsed, at, notes));
    }

    private static async Task<(DiagnosisItemResult, AreaFacts)> AddressFamilyAsync(
        Stopwatch watch, DateTimeOffset at, CancellationToken token)
    {
        var ipv4 = await CheckRunner.RunOne("ipv4", token).ConfigureAwait(false);
        var ipv6 = await CheckRunner.RunOne("ipv6", token).ConfigureAwait(false);
        var checks = new[] { ipv4, ipv6 };
        var notes = checks.Select(check => check.Name + "：" + check.Detail).ToList();
        var failures = checks.Count(check => check.State == EvidenceState.Fault);
        var unsupported = checks.Count(check => MapEvidence(check.State) == DiagnosisStatus.Unsupported);
        var outcome = failures > 0 ? DiagnosisStatus.Fail
            : unsupported == checks.Length ? DiagnosisStatus.Unsupported
            : unsupported > 0 ? DiagnosisStatus.Warn
            : DiagnosisStatus.Pass;
        var evidence = Evidence("IPv4 与 IPv6 回环", "本进程发起并接收一次回环交换", 2,
            2 - failures - unsupported, failures, watch.Elapsed, failures > 0 ? "AddressFamily" : null, at, notes);
        return (Result(outcome, "两种地址族分别测试：" + string.Join("；", checks.Select(check => check.State)), evidence),
            new AreaFacts(2, failures, failures > 0 ? "AddressFamily" : null, watch.Elapsed, at, notes));
    }

    private static async Task<(DiagnosisItemResult, AreaFacts)> DnsAsync(
        Stopwatch watch, DateTimeOffset at, CancellationToken token)
    {
        var dns = await CheckRunner.RunOne("dns", token).ConfigureAwait(false);
        var doh = await CheckRunner.RunOne("doh", token).ConfigureAwait(false);
        var checks = new[] { dns, doh };
        var notes = checks.Select(check => check.Name + "：" + check.Detail).ToList();
        var failures = checks.Count(check => check.State == EvidenceState.Fault);
        var unsupported = checks.Count(check => MapEvidence(check.State) == DiagnosisStatus.Unsupported);
        var outcome = failures > 0 ? DiagnosisStatus.Fail
            : unsupported == checks.Length ? DiagnosisStatus.Unsupported
            : unsupported > 0 ? DiagnosisStatus.Warn
            : DiagnosisStatus.Pass;
        var evidence = Evidence("系统解析器与公共 DoH 端点", "系统解析器 + 系统代理路径", 2,
            2 - failures - unsupported, failures, watch.Elapsed, failures > 0 ? "DnsPath" : null, at, notes);
        return (Result(outcome, "有应答只说明解析器可用，没有证明解析路径或泄漏已修复。", evidence),
            new AreaFacts(2, failures, failures > 0 ? "DnsPath" : null, watch.Elapsed, at, notes));
    }

    private async Task<(DiagnosisItemResult, AreaFacts)> UdpAsync(
        Stopwatch watch, DateTimeOffset at, CancellationToken token)
    {
        var udp = await CheckRunner.RunOne("udp", token).ConfigureAwait(false);
        var webrtc = await CheckRunner.RunOne("webrtc", token).ConfigureAwait(false);
        var notes = new List<string> { "UDP 回环：" + udp.Detail, "WebRTC：" + webrtc.Detail };
        AddLatency(udp.Elapsed?.TotalMilliseconds ?? 0);
        var udpOutcome = MapEvidence(udp.State);
        // WebRTC has no executor in this build (no browser candidate collection): it is recorded as
        // Unsupported below the UDP result, never as a pass and never as a failure.
        var outcome = udpOutcome == DiagnosisStatus.Fail ? DiagnosisStatus.Fail
            : udpOutcome == DiagnosisStatus.Pass ? DiagnosisStatus.Pass
            : udpOutcome == DiagnosisStatus.Warn ? DiagnosisStatus.Warn
            : DiagnosisStatus.Unsupported;
        var failures = udpOutcome == DiagnosisStatus.Fail ? 1 : 0;
        var evidence = Evidence("UDP 出口与 WebRTC 候选", "UDP 回环 + 浏览器候选（未执行）", 1,
            failures == 0 ? 1 : 0, failures, watch.Elapsed, failures > 0 ? "UdpLoopback" : null, at, notes);
        return (Result(outcome, "UDP 回环单独测试；WebRTC 候选地址这次没有采集，所以不给结论。", evidence),
            new AreaFacts(1, failures, failures > 0 ? "UdpLoopback" : null, watch.Elapsed, at, notes));
    }

    private static (DiagnosisItemResult, AreaFacts) Transfer(Stopwatch watch, DateTimeOffset at)
    {
        var notes = new[] { "这一版没有实现上传/下载吞吐探测，避免为了动画而制造数字。" };
        var evidence = Evidence("上传与下载吞吐", "未执行", 0, 0, 0, watch.Elapsed, "NoExecutor", at, notes);
        return (new DiagnosisItemResult(DiagnosisStatus.Unsupported,
                "本机没有只读吞吐探测执行器，这一项未测量；不显示成通过，也不显示成失败。", evidence),
            new AreaFacts(0, 0, "NoExecutor", watch.Elapsed, at, notes));
    }

    private (DiagnosisItemResult, AreaFacts) Performance(Stopwatch watch, DateTimeOffset at)
    {
        double[] latencies;
        lock (_gate) latencies = _latencies.Where(value => value > 0).ToArray();
        if (latencies.Length == 0)
        {
            var empty = Evidence("本次阶段延迟", "尚未有可用的延迟样本", 0, 0, 0, watch.Elapsed, "NoSamples", at, Array.Empty<string>());
            return (new DiagnosisItemResult(DiagnosisStatus.Unsupported,
                    "这次运行还没有产生可用的阶段延迟样本。", empty),
                new AreaFacts(0, 0, "NoSamples", watch.Elapsed, at, Array.Empty<string>()));
        }
        var sorted = latencies.OrderBy(value => value).ToArray();
        var median = sorted[sorted.Length / 2];
        var slow = latencies.Count(value => value > 2500);
        var notes = new[]
        {
            $"样本 {latencies.Length} 个 · 中位 {median:0} ms · 最慢 {sorted[^1]:0} ms",
            $"慢于 2500 ms 的样本 {slow} 个；慢不等于请求失败，所以它们不进失败请求数。"
        };
        var outcome = slow == 0 && median <= 800 ? DiagnosisStatus.Pass
            : slow == latencies.Length ? DiagnosisStatus.Fail
            : DiagnosisStatus.Warn;
        // A slow phase is NOT a failed request: it moves the group's verdict, not the request-level
        // failure count. That keeps "失败请求数" and "独立故障事件数" comparable.
        var evidence = Evidence("本次各探测的阶段耗时", "本进程实测延迟", latencies.Length,
            latencies.Length, 0, watch.Elapsed, slow > 0 ? "SlowPhase" : null, at, notes);
        return (Result(outcome, $"本次 {latencies.Length} 个阶段延迟样本落在本次实测范围；它不是长期性能结论。", evidence),
            new AreaFacts(latencies.Length, 0, slow > 0 ? "SlowPhase" : null, watch.Elapsed, at, notes));
    }

    private static (DiagnosisItemResult, AreaFacts) ConfigRecovery(Stopwatch watch, DateTimeOffset at)
    {
        var engine = EnginePackage.Resolve();
        bool? intent;
        string target;
        try
        {
            intent = IntentStore.Read();
            target = RecoveryConsent.ReadTarget();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            intent = null;
            target = "读取失败：" + ex.GetType().Name;
        }
        var notes = new[]
        {
            "隔离恢复器：" + (engine.Ok ? "白名单与哈希通过" : engine.Detail),
            "本机关闭意图记录：" + (intent is null ? "没有记录" : intent.Value ? "记录了关闭" : "记录了开启"),
            "恢复目标：" + target
        };
        var samples = 3;
        var failures = engine.Ok ? 0 : 1;
        var evidence = Evidence("配置完整性与恢复器状态", "%LOCALAPPDATA%\\ProxyDoctor + engine", samples,
            samples - failures, failures, watch.Elapsed, engine.Ok ? null : "EnginePackage", at, notes);
        return (Result(engine.Ok ? DiagnosisStatus.Pass : DiagnosisStatus.Fail,
                engine.Ok ? "隔离恢复器文件与哈希都在；这只说明配置完整，不代表恢复已经执行过。" : "隔离恢复器不可用：" + engine.Detail,
                evidence),
            new AreaFacts(samples, failures, engine.Ok ? null : "EnginePackage", watch.Elapsed, at, notes));
    }

    // ------------------------------------------------------------------ helpers

    private void AddLatency(double milliseconds)
    {
        if (milliseconds <= 0) return;
        lock (_gate) _latencies.Add(milliseconds);
    }

    /// <summary>
    /// A group that was deliberately not attempted. It is Unsupported — not a pass, not a failure —
    /// and it carries zero samples, so it can never move the health denominator.
    /// </summary>
    private static (DiagnosisItemResult, AreaFacts) NotAttempted(string target, Stopwatch watch, DateTimeOffset at)
    {
        var notes = new[] { "验证模式：这次运行不发起网络请求，因此这一组没有测量。" };
        var evidence = Evidence(target, "未执行（验证模式不联网）", 0, 0, 0, watch.Elapsed, "NotAttempted", at, notes);
        return (new DiagnosisItemResult(DiagnosisStatus.Unsupported,
                "这次运行没有发起网络请求，这一组未测量；不显示成通过，也不显示成失败。", evidence),
            new AreaFacts(0, 0, "NotAttempted", watch.Elapsed, at, notes));
    }

    private static string Describe(bool? value) => value switch
    {
        true => "是",
        false => "否",
        _ => "未知"
    };

    /// <summary>
    /// Contract mapping. Only Verified/Partial/Fault can carry a conclusion; Unknown and
    /// NotVerified become Unsupported, because "we could not measure it" is not a result.
    /// </summary>
    private static DiagnosisStatus MapEvidence(EvidenceState state) => state switch
    {
        EvidenceState.Verified => DiagnosisStatus.Pass,
        EvidenceState.Partial => DiagnosisStatus.Warn,
        EvidenceState.Fault => DiagnosisStatus.Fail,
        _ => DiagnosisStatus.Unsupported
    };

    private static DiagnosisItemResult Result(DiagnosisStatus status, string summary, DiagnosisEvidence evidence) =>
        new(status, summary, evidence);

    private static DiagnosisEvidence Evidence(string target, string path, int samples, int successes, int failures,
        TimeSpan elapsed, string? errorClass, DateTimeOffset at, IReadOnlyList<string> notes)
    {
        var extra = notes
            .Where(note => !string.IsNullOrWhiteSpace(note))
            .Select((note, index) => new DiagnosisEvidenceRow("说明 " + (index + 1), note))
            .ToList();
        return new DiagnosisEvidence(target, path, samples, Math.Max(0, successes), Math.Max(0, failures), elapsed,
            errorClass, at, extra);
    }
}
