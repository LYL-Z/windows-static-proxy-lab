using System.Diagnostics;
using Microsoft.Win32;

namespace ProxyDoctor;

public sealed record ListenerFact(int Port, string ProcessName, bool Loopback)
{
    public bool Ipv4 { get; init; } = true;
}

public sealed record ProbeFact(string Target, int? StatusCode, long ElapsedMs, string? Error, string PathLabel)
{
    /// <summary>
    /// Classification of <see cref="Error"/> (null on success).  Additive: <see cref="Error"/>
    /// keeps the exception type name every existing caller and report already shows.
    /// </summary>
    public string? ErrorKind { get; init; }

    /// <summary>How many attempts this sample cost (1 when the first attempt produced the evidence).</summary>
    public int Attempts { get; init; } = 1;

    /// <summary>True when the sample came from a request another caller had already started.</summary>
    public bool Shared { get; init; }

    /// <summary>
    /// When the network exchange behind this fact actually happened.  It differs from the
    /// time the fact was read when the evidence came from the cache inside its TTL, which is
    /// what stops cached evidence from being reported with a fresh timestamp.
    /// </summary>
    public DateTimeOffset? SampledAt { get; init; }
}

public sealed record CapabilityFact(string Name, EvidenceState State, string Detail);

public sealed record DiagnosticReport
{
    public required DateTimeOffset SampledAt { get; init; }
    public required bool Demo { get; init; }
    public required FaultObservation Observation { get; init; }
    public required FaultResult Fault { get; init; }
    public required string ProxySelection { get; init; }
    public required bool AutomaticProxySet { get; init; }
    public required IReadOnlyList<ListenerFact> Listeners { get; init; }
    public required IReadOnlyList<string> RunningClients { get; init; }
    public required IReadOnlyList<ProbeFact> Probes { get; init; }
    public required IReadOnlyList<CapabilityFact> Capabilities { get; init; }
    public required IReadOnlyList<string> Events { get; init; }
}

public static class CapabilityCatalog
{
    public static IReadOnlyList<CapabilityFact> Current() =>
    [
        new("进程级失败关闭", EvidenceState.Partial, "实验室里的作业守卫只覆盖它自己启动的进程。这台电脑没有把它安装成系统保护。"),
        new("整机网络阻断", EvidenceState.NotVerified, "给单个测试程序加出站规则时被拒绝访问。没有留下规则，也不能当成整机保护。"),
        new("DNS / DoH", EvidenceState.NotVerified, "这次桌面检查没有重跑隔离 DNS 或 DoH 实验。"),
        new("IPv6", EvidenceState.Partial, "此前回环 TCP 在 connect 得到拒绝访问，UDP 超时。过滤来源仍未知。公网路径没有在本次检查中复测。"),
        new("UDP / WebRTC", EvidenceState.NotVerified, "本次检查没有采集浏览器候选地址或 UDP 回包。"),
        new("浏览数据", EvidenceState.NotVerified, "清理站点数据需要你在浏览器里确认范围。清理不能当成消除设备身份。")
    ];
}

public static class NetworkReader
{
    public static string LiveProxyStamp()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
        var enable = key?.GetValue("ProxyEnable")?.ToString() ?? "missing";
        var server = key?.GetValue("ProxyServer") as string ?? "";
        return enable + "|" + server;
    }

    public static FaultObservation ReadObservation(ListenerSnapshot? listeners = null)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
        if (key is null)
            return new FaultObservation { InvalidEvidence = true };

        var enable = key.GetValue("ProxyEnable");
        bool? proxyEnabled = enable is int number && number is 0 or 1 ? number == 1 : null;
        var server = key.GetValue("ProxyServer") as string;
        var auto = key.GetValue("AutoConfigURL") as string;
        listeners ??= ReadListeners();
        var coreListener = listeners.Complete ? ChooseCore(listeners.Rows, server) : null;
        var corePort = listeners.Complete ? coreListener is not null : (bool?)null;
        var coreOwned = corePort;
        var hopOpen = listeners.Complete
            ? listeners.Rows.Any(item => item.ProcessName.Equals("magicspeed", StringComparison.OrdinalIgnoreCase))
            : (bool?)null;
        var targets = listeners.Complete && coreListener is not null &&
            string.Equals(server?.Trim(), "127.0.0.1:" + coreListener.Port, StringComparison.Ordinal);
        var clients = ReadClients();
        var hopExpected = hopOpen == true || clients.Any(name =>
            name.Equals("magicspeed", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("StarSky", StringComparison.OrdinalIgnoreCase));
        var coreRunning = clients.Any(IsCore);

        return new FaultObservation
        {
            ProxyEnabled = proxyEnabled,
            UiEnabled = ReadClashUiEnabled(),
            PacConfigured = !string.IsNullOrWhiteSpace(auto),
            ProxyTargetsExpected = proxyEnabled == true ? (bool?)targets : null,
            CoreRunning = coreRunning,
            MixedPortOpen = corePort,
            MixedIpv4CoreOwned = coreOwned,
            FirstHopExpected = hopExpected,
            FirstHopOpen = hopOpen,
            UserTurnedProxyOff = IntentStore.Read()
        };
    }

    public static string DescribeSelection()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
        if (key?.GetValue("ProxyEnable") is not int enable)
            return "UNKNOWN";
        return FormatProxyServer(enable, key.GetValue("ProxyServer") as string);
    }

    public static string FormatProxyServer(int enable, string? server)
    {
        if (enable == 0) return "OFF";
        if (enable != 1) return "UNKNOWN";
        return TryParseLoopback(server, out var text) ? text : "TARGET_OTHER";
    }

    public static bool TryParseLoopback(string? server, out string normalized)
    {
        normalized = "";
        var text = server?.Trim();
        if (string.IsNullOrEmpty(text)) return false;
        var parts = text.Split(':');
        if (parts.Length != 2 || !parts[0].Equals("127.0.0.1", StringComparison.Ordinal)) return false;
        if (!int.TryParse(parts[1], out var port) || port is < 1 or > 65535) return false;
        normalized = "127.0.0.1:" + port;
        return true;
    }

    public static ListenerFact? ChooseCore(IReadOnlyList<ListenerFact> listeners, string? proxyServer)
    {
        var cores = listeners.Where(item => item.Ipv4 && IsCore(item.ProcessName)).ToArray();
        if (cores.Length == 0) return null;
        if (cores.Length == 1) return cores[0];
        if (!TryParseLoopback(proxyServer, out var selected)) return null;
        var port = int.Parse(selected.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
        var matching = cores.Where(item => item.Port == port).ToArray();
        return matching.Length == 1 ? matching[0] : null;
    }

    public static bool AutomaticProxySet()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
        return !string.IsNullOrWhiteSpace(key?.GetValue("AutoConfigURL") as string);
    }

    public static IReadOnlyList<string> ReadClients()
    {
        string[] names = ["StarSky", "magicspeed", "clash-verge", "verge-mihomo", "mihomo"];
        return names.Where(ProcessExists).ToArray();
    }

    private static bool ProcessExists(string name)
    {
        var matches = Process.GetProcessesByName(name);
        foreach (var process in matches) process.Dispose();
        return matches.Length > 0;
    }

    public static ListenerSnapshot ReadListeners()
    {
        var read = ReadLoopbackOwners();
        var rows = read.Rows
            .Where(item => IsProxyProcess(item.ProcessName))
            .Select(item => new ListenerFact(item.Port, item.ProcessName, true) { Ipv4 = item.Ipv4 })
            .Distinct()
            .ToArray();
        return new ListenerSnapshot(rows, read.Complete);
    }

    private static bool? ReadClashUiEnabled()
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "io.github.clash-verge-rev.clash-verge-rev",
            "verge.yaml");
        if (!File.Exists(path)) return null;
        foreach (var line in File.ReadLines(path))
        {
            var text = line.Trim();
            if (text.StartsWith("enable_system_proxy:", StringComparison.Ordinal))
            {
                if (text.EndsWith("true", StringComparison.OrdinalIgnoreCase)) return true;
                if (text.EndsWith("false", StringComparison.OrdinalIgnoreCase)) return false;
            }
        }
        return null;
    }

    public static int OtherLoopbackListenerCount()
    {
        var read = ReadLoopbackOwners();
        return read.Complete ? read.Rows.Count(item => !IsProxyProcess(item.ProcessName)) : -1;
    }

    private static bool IsProxyProcess(string name) =>
        IsCore(name) ||
        name.Equals("magicspeed", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("clash-verge", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("StarSky", StringComparison.OrdinalIgnoreCase);

    private static bool IsCore(string name) =>
        name.Equals("verge-mihomo", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("mihomo", StringComparison.OrdinalIgnoreCase);

    private static RawListeners ReadLoopbackOwners()
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netstat.exe"), "-ano")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = Process.Start(start);
        if (process is null) return new RawListeners([], false);
        var read = process.StandardOutput.ReadToEndAsync();
        var exited = process.WaitForExit(4000);
        if (!exited)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        }
        if (!read.Wait(1000)) return new RawListeners([], false);
        var output = read.Result;
        var rows = new List<(int Port, string ProcessName, bool Ipv4)>();
        foreach (var line in output.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5 || !parts[0].Equals("TCP", StringComparison.OrdinalIgnoreCase)) continue;
            if (!parts[^2].Equals("LISTENING", StringComparison.OrdinalIgnoreCase) &&
                !parts[^2].Contains("侦听", StringComparison.Ordinal)) continue;
            var local = parts[1];
            var loopback = local.StartsWith("127.0.0.1:", StringComparison.Ordinal) ||
                           local.StartsWith("[::1]:", StringComparison.Ordinal);
            if (!loopback) continue;
            var portText = local.Split(':')[^1];
            if (!int.TryParse(portText, out var port)) continue;
            if (!int.TryParse(parts[^1], out var pid)) continue;
            string name;
            try { using var owner = Process.GetProcessById(pid); name = owner.ProcessName; }
            catch { name = "unknown"; }
            rows.Add((port, name, local.StartsWith("127.0.0.1:", StringComparison.Ordinal)));
        }
        return new RawListeners(rows, exited && process.ExitCode == 0);
    }
}

public sealed record ListenerSnapshot(IReadOnlyList<ListenerFact> Rows, bool Complete);
public sealed record RawListeners(IReadOnlyList<(int Port, string ProcessName, bool Ipv4)> Rows, bool Complete);

public static class HttpsProbe
{
    /// <summary>The probe path this class always used: the system proxy.</summary>
    public const string Via = "system-proxy";

    public static async Task<IReadOnlyList<ProbeFact>> SampleAsync(CancellationToken cancellationToken)
    {
        string[] targets = ["https://www.baidu.com", "https://github.com"];
        var results = new List<ProbeFact>(targets.Length);
        // One shared pool for the process; discard it when the proxy selection changed,
        // because pooled sockets are bound to the old proxy endpoint.
        ProbeTransport.Shared.RefreshForProxyState();
        foreach (var target in targets)
        {
            // Headers only: the evidence has always been "did the request get a status",
            // and downloading a page body would change what the measured latency means.
            var result = await ProbeScheduler.Shared.RunAsync(
                new ProbeRequest(target, Via, ProbeDeadlines.Default.Https, HttpCompletionOption.ResponseHeadersRead),
                cancellationToken);
            results.Add(result.ToProbeFact("HttpClient 默认代理"));
        }
        return results;
    }
}

public static class DiagnosticEngine
{
    public static DiagnosticReport ReadLocal(bool persistEvent = true)
    {
        var listeners = NetworkReader.ReadListeners();
        var observation = NetworkReader.ReadObservation(listeners);
        var fault = FaultClassifier.Classify(observation);
        return Build(false, observation, fault, NetworkReader.DescribeSelection(), NetworkReader.AutomaticProxySet(), persistEvent,
            listeners.Rows, NetworkReader.ReadClients(),
            [],
            [new CapabilityFact("本地心跳", listeners.Complete ? EvidenceState.Partial : EvidenceState.Unknown,
                listeners.Complete
                    ? $"{DateTimeOffset.Now:HH:mm:ss} 只读了代理开关、进程和回环监听。这次心跳没有做外部 HTTPS。监听正常不等于上游可用。"
                    : $"{DateTimeOffset.Now:HH:mm:ss} 监听读取不完整，不能当成端口已经关闭。")]);
    }

    public static async Task<DiagnosticReport> ReadLiveAsync(CancellationToken cancellationToken)
    {
        var listeners = NetworkReader.ReadListeners();
        var observation = NetworkReader.ReadObservation(listeners);
        var fault = FaultClassifier.Classify(observation);
        var probes = new List<ProbeFact>(await HttpsProbe.SampleAsync(cancellationToken))
        {
            await LiveChecks.ClaudeStatusAsync(cancellationToken)
        };
        var capabilities = new List<CapabilityFact>
        {
            LiveChecks.Loopback("IPv4 回环", System.Net.Sockets.AddressFamily.InterNetwork),
            LiveChecks.Loopback("IPv6 回环", System.Net.Sockets.AddressFamily.InterNetworkV6),
            new("DNS / DoH", EvidenceState.NotVerified, $"{DateTimeOffset.Now:HH:mm:ss} 这次没有向受控解析器发送查询，不能判断系统或浏览器的解析路径。"),
            new("WebRTC", EvidenceState.NotVerified, $"{DateTimeOffset.Now:HH:mm:ss} 这次没有启动浏览器，也没有接收端计数。"),
            new("整机网络阻断", EvidenceState.NotVerified, "没有在本次检查中安装防火墙规则。进程守卫不是整机阻断。")
        };
        return Build(false, observation, fault, NetworkReader.DescribeSelection(), NetworkReader.AutomaticProxySet(), true,
            listeners.Rows, NetworkReader.ReadClients(), probes, capabilities);
    }

    public static DiagnosticReport Demo()
    {
        var observation = new FaultObservation
        {
            ProxyEnabled = true,
            UiEnabled = true,
            PacConfigured = false,
            ProxyTargetsExpected = true,
            CoreRunning = true,
            MixedPortOpen = true,
            MixedIpv4CoreOwned = true,
            FirstHopExpected = true,
            FirstHopOpen = true
        };
        return Build(true, observation, FaultClassifier.Classify(observation), "127.0.0.1:7897", false, false,
            [new ListenerFact(7897, "verge-mihomo", true), new ListenerFact(11119, "magicspeed", true)],
            ["StarSky", "clash-verge", "verge-mihomo", "magicspeed"],
            [new ProbeFact("https://www.baidu.com", null, 0, null, "演示，未发送请求")],
            [new CapabilityFact("演示", EvidenceState.NotVerified, "演示模式不代表这台电脑完成了检测。")]);
    }

    private static DiagnosticReport Build(bool demo, FaultObservation observation, FaultResult fault, string selection,
        bool automatic, bool persistEvent, IReadOnlyList<ListenerFact> listeners, IReadOnlyList<string> clients, IReadOnlyList<ProbeFact> probes,
        IReadOnlyList<CapabilityFact> capabilities)
    {
        // The stored line must not repeat the timestamp: EventLog.Append adds one, and
        // FormatEventLine prints that stored "at". The in-memory copy keeps a readable stamp.
        var line = $"{DateTimeOffset.Now:HH:mm:ss} 完成一次只读采样。分类 {fault.Class}。";
        if (!demo && persistEvent) EventLog.Append("完成一次只读采样。分类 " + fault.Class + "。");
        var events = new List<string> { line };
        events.AddRange(EventLog.Recent());
        if (fault.Class == FaultClass.Aligned)
            events.Add("本地选择与监听一致。应用路径仍未验证。");
        if (!demo)
            events.Add("本次没有修改系统代理、防火墙或客户端。");
        return new DiagnosticReport
        {
            SampledAt = DateTimeOffset.Now,
            Demo = demo,
            Observation = observation,
            Fault = fault,
            ProxySelection = selection,
            AutomaticProxySet = automatic,
            Listeners = listeners,
            RunningClients = clients,
            Probes = probes,
            Capabilities = capabilities,
            Events = events
        };
    }
}
