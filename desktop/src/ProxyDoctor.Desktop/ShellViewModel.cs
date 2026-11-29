using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxyDoctor;
using ProxyDoctor.Desktop.Instruments;

namespace ProxyDoctor.Desktop;

public partial class ShellViewModel : ObservableObject
{
    public ShellViewModel()
    {
        Instrument = new InstrumentPanelViewModel();
    }

    /// <summary>
    /// The instrument panel. Presentation only: it reads the real diagnosis, it never decides
    /// anything about the machine and it has no path to a writer.
    /// </summary>
    public InstrumentPanelViewModel Instrument { get; }

    /// <summary>
    /// Verification-only probe target (<c>--fault-target</c>). Forwarded to the instrument's
    /// reachability group so the fail rendering can be captured from a request that really failed.
    /// </summary>
    public string? FaultTarget { get; set; }

    /// <summary>Verification-only (<c>--offline-areas</c>): leave the network groups unmeasured.</summary>
    public bool SkipNetworkProbes { get; set; }

    /// <summary>Incremented by the one-second monitor tick; used to prove monitoring survives minimising.</summary>
    public int MonitorTicks => Volatile.Read(ref _monitorTicks);

    private int _monitorTicks;

    [ObservableProperty] private string _section = "overview";
    [ObservableProperty] private bool _dark;
    [ObservableProperty] private bool _demo;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _status = "尚未采样";
    [ObservableProperty] private string _summary = "按“只读检查”读取这台电脑的当前代理状态。绿色只会出现在有证据的项目上。";
    [ObservableProperty] private string _proxy = "—";
    [ObservableProperty] private string _clients = "—";
    [ObservableProperty] private string _listeners = "—";
    [ObservableProperty] private string _probes = "尚未请求";
    [ObservableProperty] private string _capabilities = "";
    [ObservableProperty] private string _events = "";
    [ObservableProperty] private string _advice = "还没有诊断结果。";
    [ObservableProperty] private bool _sampled;
    [ObservableProperty] private bool _paused;
    [ObservableProperty] private string _monitor = "监测尚未开始";
    [ObservableProperty] private string _recoveryLog = "还没有预览。授权之前不会运行恢复脚本。";
    [ObservableProperty] private string _channels = "本地心跳、上游和协议检查还没有各自的采样。";
    [ObservableProperty] private string _clientLine = "还没有把进程、监听和上游放在一起看。";
    [ObservableProperty] private string _clientSteps = "还没有采样。手动步骤只在读完进程、监听和这次上游之后才给出。";
    [ObservableProperty] private string _monitorEvents = "监测事件窗口还没有内容。";

    public ObservableCollection<CheckRow> Checks { get; } = new();
    public event Action<string>? AlertRequested;

    // ------------------------------------------------------------------
    // Home ("network control centre") presentation state.
    // These values are derived once per refresh from the read-only result
    // above. They are presentation only: nothing here probes, writes or
    // changes diagnosis, monitoring or recovery behaviour.
    // ------------------------------------------------------------------
    [ObservableProperty] private string _homeHeadline = "尚未检查";
    [ObservableProperty] private string _homeTone = "Idle";
    [ObservableProperty] private string _homeBadge = "等待采样";
    [ObservableProperty] private string _homeDetail = "还没有只读检查结果。点“立即诊断”读取这台电脑的当前状态，不会修改任何设置。";
    [ObservableProperty] private string _homeMeta = "尚未检测 · 只读采样每 20 秒";
    [ObservableProperty] private string _anomalyDetail = "路径段与监测通道还没有采样。";
    [ObservableProperty] private string _latestAlert = "本次会话还没有告警。";
    [ObservableProperty] private string _latestAlertMeta = "监测事件窗口为空。";
    [ObservableProperty] private string _coverageText = "0/5 条路径有证据";
    [ObservableProperty] private string _diagnoseLabel = "立即诊断";
    [ObservableProperty] private int _anomalyCount;
    [ObservableProperty] private int _coveragePercent;

    /// <summary>Five fixed path segments, in application order. Unknown is an explicit state.</summary>
    public ObservableCollection<PathRow> PathRows { get; } = new();


    /// <summary>
    /// F72: set by the window. It must show the same consent text a person would see
    /// on the CLI or in the Skill and return true only after they clicked confirm.
    /// There is deliberately no default: without a host dialog nothing is authorized.
    /// </summary>
    public Func<RecoveryConsentBrief, bool>? ConfirmRecovery { get; set; }

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CancellationTokenSource _monitorStop = new();
    private MonitorEngine _monitorEngine = new();
    private DiagnosticReport? _latestLocal;
    private int _monitorStarted;
    private int _networkChangePending;
    private int _busyGate;
    private int _epoch;

    public string ModeLabel => Demo ? "演示数据，不是这台电脑的实时结果" : Paused ? "实时只读，监测已暂停" : "实时只读，每 20 秒采样";

    partial void OnDemoChanged(bool value)
    {
        Interlocked.Increment(ref _epoch);
        Status = "模式已切换";
        Summary = value ? "演示数据，不是这台电脑的实时结果。上一次实时结果已清除。" : "已离开演示。上一次结果已清除。";
        Proxy = Clients = Listeners = Probes = Capabilities = Events = "—";
        Checks.Clear();
        _latestLocal = null;
        _monitorEngine = new MonitorEngine();
        if (Volatile.Read(ref _monitorStarted) == 1 && !value && !Paused)
            _monitorEngine.Start(DateTimeOffset.Now);
        RenderChannels();
        Advice = "等待新的采样。";
        Sampled = false;
        ClientLine = value
            ? "演示数据不判断这台电脑的客户端。进程和端口来自固定样例。"
            : "已离开演示。上一次客户端结论已清除。";
        ClientSteps = value
            ? "演示数据不给出手动步骤。"
            : "已离开演示。上一次手动步骤已清除。";
        OnPropertyChanged(nameof(ModeLabel));
    }

    public string PauseLabel => Paused ? "继续监测" : "暂停监测";

    partial void OnPausedChanged(bool value)
    {
        Interlocked.Increment(ref _epoch);
        if (!Demo && Volatile.Read(ref _monitorStarted) == 1)
        {
            if (value) _monitorEngine.Pause(DateTimeOffset.Now);
            else _monitorEngine.Start(DateTimeOffset.Now);
        }
        PersistEvent(value ? "监测已暂停。" : "监测已继续。");
        RenderChannels();
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(PauseLabel));
    }

    partial void OnSectionChanged(string value)
    {
        if (value is "overview" or "checks" or "monitor" or "privacy" or "clients" or "recovery" or "events" or "guide")
            return;
        Section = "overview";
    }

    partial void OnStatusChanged(string value) => RefreshHome();

    partial void OnBusyChanged(bool value) => RefreshHome();

    public void StartMonitor()
    {
        if (Interlocked.CompareExchange(ref _monitorStarted, 1, 0) != 0) return;
        RestoreMonitorEvents();
        if (!Paused && !Demo) _monitorEngine.Start(DateTimeOffset.Now);
        _refresh.Tick += RefreshMonitor;
        _refresh.Start();
        NetworkChange.NetworkAddressChanged += NetworkAddressChanged;
        _ = PollAsync(MonitorEngine.LocalHeartbeat, SampleLocalAsync);
        _ = PollAsync(MonitorEngine.UpstreamHttps, SampleHttpsAsync);
        Monitor = "本地每 20 秒采样。地址变化会提示补测。上游 HTTPS 每 90 秒采样。协议检查按需执行。";
        PersistEvent("监测已开始。");
        RefreshHome();
    }

    public void StopMonitor()
    {
        if (Interlocked.CompareExchange(ref _monitorStarted, 2, 1) != 1) return;
        Interlocked.Increment(ref _epoch);
        NetworkChange.NetworkAddressChanged -= NetworkAddressChanged;
        _refresh.Stop();
        _refresh.Tick -= RefreshMonitor;
        _monitorEngine.Stop(DateTimeOffset.Now);
        PersistMonitorEvents();
        _monitorStop.Cancel();
        PersistEvent("监测已停止。");
    }

    // The monitor event window is the only writer of monitor-events.jsonl. The session EventLog keeps
    // events.jsonl and its {at,message} lines. MonitorEngine refuses the other file name, so the events
    // page cannot end up reading MonitorEvent JSON.
    private void RestoreMonitorEvents()
    {
        if (Demo || _monitorEngine.Events.Count > 0) return;
        try
        {
            _monitorEngine.LoadEvents(MonitorEngine.DefaultEventPath);
        }
        catch (FileNotFoundException) { }
        catch (InvalidDataException)
        {
            Monitor = "上一次的监测事件文件读不懂，这次从空窗口开始。文件没有被覆盖。";
        }
        catch (IOException)
        {
            Monitor = "上一次的监测事件文件读不出来，这次从空窗口开始。";
        }
    }

    private int _eventSaveGate;

    private void PersistMonitorEvents()
    {
        if (Demo || _monitorEngine.Events.Count == 0) return;
        if (Interlocked.Exchange(ref _eventSaveGate, 1) == 1) return;
        try
        {
            _monitorEngine.SaveEvents(MonitorEngine.DefaultEventPath);
        }
        catch (Exception ex)
        {
            Monitor = "监测事件窗口没有写入：" + ex.GetType().Name + "。";
        }
        finally
        {
            Interlocked.Exchange(ref _eventSaveGate, 0);
        }
    }

    private void NetworkAddressChanged(object? sender, EventArgs e) =>
        Interlocked.Exchange(ref _networkChangePending, 1);

    private async void RefreshMonitor(object? sender, EventArgs e)
    {
        Interlocked.Increment(ref _monitorTicks);
        RenderChannels();
        if (Paused || Demo || Busy || Volatile.Read(ref _monitorStarted) != 1 ||
            Interlocked.Exchange(ref _networkChangePending, 0) == 0) return;
        await SampleLocalAsync();
    }

    private async Task PollAsync(MonitorChannelDefinition channel, Func<Task> sample)
    {
        using var timer = new PeriodicTimer(channel.Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(_monitorStop.Token))
                await sample();
        }
        catch (OperationCanceledException) when (_monitorStop.IsCancellationRequested) { }
    }

    private bool CanPublish(int epoch) => Volatile.Read(ref _monitorStarted) == 1 &&
        SampleGate.Accept(epoch, Volatile.Read(ref _epoch), Paused, Demo);

    private async Task SampleLocalAsync() =>
        await SampleAsync(MonitorEngine.LocalChannelId, async (epoch, watch) =>
        {
            var report = await Task.Run(() => DiagnosticEngine.ReadLocal(persistEvent: false), _monitorStop.Token);
            if (!CanPublish(epoch)) return;
            Apply(report, replaceRemote: false);
            NoteLocal(report, watch.Elapsed);
        });

    private async Task SampleHttpsAsync() =>
        await SampleAsync(MonitorEngine.UpstreamChannelId, async (epoch, watch) =>
        {
            var check = await CheckRunner.RunOne("https", _monitorStop.Token);
            if (CanPublish(epoch)) NoteHttps(check, watch.Elapsed);
        });

    private async Task SampleAsync(string channel, Func<int, Stopwatch, Task> sample)
    {
        var epoch = Volatile.Read(ref _epoch);
        if (!CanPublish(epoch) || Interlocked.Exchange(ref _busyGate, 1) == 1) return;
        var watch = Stopwatch.StartNew();
        try { await sample(epoch, watch); }
        catch (OperationCanceledException) when (_monitorStop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (CanPublish(epoch))
                Record(channel, new MonitorSample(EvidenceState.Fault, "采样失败", ex.GetType().Name, watch.Elapsed), DateTimeOffset.Now);
        }
        finally { Interlocked.Exchange(ref _busyGate, 0); }
    }

    [RelayCommand]
    private void Show(string section) => Section = section;

    [RelayCommand]
    private void TogglePause() => Paused = !Paused;

    [RelayCommand]
    private void RefreshEvents() => Events = FormatEvents(EventLog.Recent());

    [RelayCommand]
    private async Task DiagnoseAsync()
    {
        if (Busy || Interlocked.Exchange(ref _busyGate, 1) == 1) return;
        Busy = true;
        Status = "正在读取";
        var seen = Volatile.Read(ref _epoch);
        var demo = Demo;
        try
        {
            var watch = Stopwatch.StartNew();
            var report = demo ? DiagnosticEngine.Demo() : await Task.Run(() => DiagnosticEngine.ReadLocal(), _monitorStop.Token);
            var localLatency = watch.Elapsed;
            if (!SampleGate.Accept(seen, Volatile.Read(ref _epoch), false, false) || Demo != demo) return;
            Apply(report, replaceRemote: true);
            if (demo)
            {
                // Demo mode is fixed sample data, so the instrument deliberately does NOT run:
                // a fabricated ten-group run would be indistinguishable from a real verdict.
                ReplaceChecks(Array.Empty<CheckResult>());
                return;
            }

            // The instrument owns the progressive ten-group run; the flat check list is refreshed
            // from the same probe cache afterwards, so both views describe one measurement.
            Instrument.FaultTarget = FaultTarget;
            Instrument.SkipNetworkProbes = SkipNetworkProbes;
            var reading = await Instrument.RunAsync();
            if (reading.Outcome == Instruments.RunOutcome.Cancelled)
            {
                // A cancelled run keeps the previous check list: re-probing after the person asked
                // to stop would be the opposite of what the cancel button promised.
                PersistEvent("检测已被用户取消。");
                return;
            }
            if (!SampleGate.Accept(seen, Volatile.Read(ref _epoch), false, false)) return;
            var checks = await Task.Run(() => CheckRunner.RunAll(_monitorStop.Token), _monitorStop.Token);
            ReplaceChecks(checks);
            Probes = string.Join("\n", checks.Where(item => item.Id is "https" or "claude-status" or "dns" or "doh")
                .Select(item => item.Name + "  " + item.Detail));
            Capabilities = string.Join("\n", checks.Select(item => item.State + "  " + item.Name + "：" + item.Detail));
            var https = checks.FirstOrDefault(item => item.Id == "https");
            if (https is not null && https.Elapsed is { } elapsed) NoteHttps(https, elapsed);
            NoteLocal(report, localLatency);
            Record(MonitorEngine.ProtocolChannelId, new MonitorSample(EvidenceState.Partial,
                "协议样本请逐项查看。", null, watch.Elapsed - localLatency), DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            Status = "读取失败";
            Summary = ex.GetType().Name;
            Advice = "这次读取没有完成。系统设置没有被修改。";
        }
        finally
        {
            Busy = false;
            Interlocked.Exchange(ref _busyGate, 0);
        }
    }

    [RelayCommand]
    private void PreviewRecovery()
    {
        var process = !Demo && _latestLocal?.Observation.CoreRunning == true;
        var port = !Demo && _latestLocal?.Observation.MixedPortOpen == true;
        RecoveryLog = IsolatedRecovery.Preview(
            Enum.TryParse<FaultClass>(Status, out var fault) ? fault : FaultClass.Unknown,
            IntentStore.Read() == true, process, port, CurrentUpstreamOk(), RecoveryConsent.ReadTarget());
        Section = "recovery";
    }

    [RelayCommand]
    private async Task RunIsolatedRecoveryAsync()
    {
        if (Demo || Busy || Interlocked.Exchange(ref _busyGate, 1) == 1) return;
        Busy = true;
        Interlocked.Increment(ref _epoch);
        Section = "recovery";
        try
        {
            var brief = RecoveryConsent.Describe();
            var confirm = ConfirmRecovery;
            if (confirm is null)
            {
                RecoveryLog = "没有可用的确认对话框，所以这次没有授权。没有启动脚本。" + Environment.NewLine
                    + RecoveryConsent.RefusalText;
                return;
            }
            if (!confirm(brief))
            {
                RecoveryLog = string.Join(Environment.NewLine,
                [
                    "已拒绝授权。没有启动脚本。",
                    "目标：" + brief.Target,
                    RecoveryConsent.RefusalText
                ]);
                EventLog.Append("用户拒绝授权隔离演练。没有启动脚本。");
                Events = FormatEvents(EventLog.Recent());
                return;
            }
            RecoveryLog = "正在临时目录里运行 rollback-v4.ps1。当前 Windows 代理不会被写入。";
            var run = await IsolatedRecovery.ExecuteAsync(RecoveryApproval.FromDialog(brief.Target), _monitorStop.Token);
            RecoveryLog = FormatRun(run);
            EventLog.Append(run.ScriptStarted
                ? "隔离回滚退出 " + run.TransactionExit + "。当前 Windows 代理" + (run.LiveUnchanged ? "未变" : "指纹发生变化") + "。"
                : "恢复没有启动。");
            Events = FormatEvents(EventLog.Recent());
        }
        catch (Exception ex)
        {
            RecoveryLog = "隔离恢复没有完成：" + ex.GetType().Name + "。";
        }
        finally
        {
            Busy = false;
            Interlocked.Exchange(ref _busyGate, 0);
        }
    }

    [RelayCommand]
    private async Task RecheckAsync(string id)
    {
        if (Demo || Busy || string.IsNullOrWhiteSpace(id)) return;
        if (Interlocked.Exchange(ref _busyGate, 1) == 1) return;
        Busy = true;
        var epoch = Volatile.Read(ref _epoch);
        var watch = Stopwatch.StartNew();
        try
        {
            var result = await Task.Run(() => CheckRunner.RunOne(id, _monitorStop.Token), _monitorStop.Token);
            if (!SampleGate.Accept(epoch, Volatile.Read(ref _epoch), false, Demo)) return;
            var row = new CheckRow(result.Id, result.Name, result.State.ToString(), result.State + "  " + result.SampledAt.ToString("HH:mm:ss"), result.Method + " " + result.Detail, result.Purpose);
            var index = Checks.ToList().FindIndex(item => item.Id == id);
            if (index >= 0) Checks[index] = row;
            else Checks.Add(row);
            if (id == "selection")
                Proxy = result.State + "  " + result.SampledAt.ToString("HH:mm:ss") + "  " + result.Detail;
            if (id == "listeners")
                Listeners = result.State + "  " + result.SampledAt.ToString("HH:mm:ss") + "  " + result.Detail;
            if (id == "https") NoteHttps(result, result.Elapsed ?? watch.Elapsed);
            if (id is "ipv4" or "ipv6" or "udp" or "dns" or "doh" or "webrtc")
                Record(MonitorEngine.ProtocolChannelId,
                    new MonitorSample(result.State, result.Name + "。逐项证据见检查页。", null, watch.Elapsed), result.SampledAt);
            PersistEvent("重测 " + result.Name + " " + result.State + "。");
            RenderClientLine();
        }
        catch (OperationCanceledException) when (_monitorStop.IsCancellationRequested) { }
        catch (Exception ex) { PersistEvent("检查失败 " + ex.GetType().Name + "。"); }
        finally
        {
            Busy = false;
            Interlocked.Exchange(ref _busyGate, 0);
        }
    }

    [RelayCommand]
    private async Task RecordOffAsync()
    {
        if (Demo) return;
        IntentStore.Write(true);
        EventLog.Append("用户在本程序里记录了关闭代理的意图。没有改 Windows 代理。");
        await DiagnoseAsync();
    }

    [RelayCommand]
    private async Task ClearIntentAsync()
    {
        if (Demo) return;
        IntentStore.Clear();
        EventLog.Append("用户清除了本程序里的关闭记录。没有改 Windows 代理。");
        await DiagnoseAsync();
    }

    private void Apply(DiagnosticReport report, bool replaceRemote)
    {
        _latestLocal = report.Demo ? null : report;
        Sampled = true;
        Status = report.Fault.Class.ToString();
        Advice = report.Fault.Advice;
        Summary = report.Demo
            ? "下面的卡片是固定演示数据。"
            : $"采样时间 {report.SampledAt:HH:mm:ss}。分类只说明本地监听和系统选择，不证明上游或应用路径。";
        Proxy = report.ProxySelection + (report.AutomaticProxySet ? "，自动配置已设置" : "，未发现自动配置脚本");
        Clients = report.RunningClients.Count == 0 ? "没有发现 StarSky 或 Clash 进程" : string.Join("、", report.RunningClients);
        Listeners = report.Listeners.Count == 0
            ? "没有发现代理回环监听"
            : string.Join("；", report.Listeners.Select(item => $"{item.Port} {item.ProcessName}"));
        if (!replaceRemote)
        {
            RenderClientLine();
            RefreshHome();
            return;
        }
        Probes = string.Join("\n", report.Probes.Select(item =>
            item.StatusCode is null
                ? $"{item.Target}  {item.PathLabel}  {item.Error ?? "无状态码"}"
                : $"{item.Target}  HTTP {item.StatusCode}  {item.ElapsedMs} ms  {item.PathLabel}"));
        Capabilities = string.Join("\n", report.Capabilities.Select(item => $"{item.State}  {item.Name}：{item.Detail}"));
        Events = FormatEvents(report.Events);
        RenderClientLine();
        RefreshHome();
    }

    private void ReplaceChecks(IReadOnlyList<CheckResult> checks)
    {
        Checks.Clear();
        foreach (var item in checks)
            Checks.Add(new CheckRow(item.Id, item.Name, item.State.ToString(), item.State + "  " + item.SampledAt.ToString("HH:mm:ss"), item.Method + " " + item.Detail, item.Purpose));
    }

    private void NoteLocal(DiagnosticReport report, TimeSpan elapsed)
    {
        var fault = report.Fault.Class;
        var failure = fault is FaultClass.ProxyDrift or FaultClass.CoreDown or FaultClass.FirstHopDown or FaultClass.Unknown;
        var state = fault switch
        {
            FaultClass.ProxyDrift or FaultClass.CoreDown or FaultClass.FirstHopDown => EvidenceState.Fault,
            FaultClass.Unknown => EvidenceState.Unknown,
            _ => EvidenceState.Partial
        };
        Record(MonitorEngine.LocalChannelId, new MonitorSample(state, fault.ToString(),
            failure ? fault.ToString() : null, elapsed), report.SampledAt);
    }

    private void NoteHttps(CheckResult result, TimeSpan elapsed) =>
        Record(MonitorEngine.UpstreamChannelId, new MonitorSample(result.State, result.Detail,
            result.State == EvidenceState.Verified ? null : "HTTPS " + result.State, elapsed), result.SampledAt);

    private void Record(string channel, MonitorSample sample, DateTimeOffset at)
    {
        var outcome = _monitorEngine.Record(channel, sample, at);
        RenderChannels();
        if (!outcome.Notify) return;
        var name = _monitorEngine.Read(channel, at).Name;
        var message = outcome.Transition == MonitorTransition.Recovered
            ? name + " 已收到新的采样。请核对具体应用。"
            : name + " 出现异常 " + sample.Failure + "。";
        Monitor = message;
        PersistEvent(message);
        AlertRequested?.Invoke(message);
    }

    private void PersistEvent(string message)
    {
        if (Demo) return;
        try
        {
            EventLog.Append(message);
            Events = FormatEvents(EventLog.Recent());
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or TimeoutException)
        {
            Events = "本机事件记录不可用 " + ex.GetType().Name + "。";
        }
    }

    private void RenderChannels()
    {
        var snapshot = _monitorEngine.Snapshot(DateTimeOffset.Now);
        string Line(MonitorChannelSnapshot sample) => sample.SampledAt is not { } at
            ? sample.Name + "  尚无采样"
            : $"{sample.Name}  {(sample.Expired ? "已过期" : sample.DisplayState.ToString())}  {at:HH:mm:ss}  "
              + $"{sample.Latency?.TotalMilliseconds:0} ms  有效 {sample.Ttl.TotalSeconds:0} 秒  "
              + (sample.Expired ? "等待新的采样。" : sample.Evidence)
              + $"  连续失败 {sample.ConsecutiveFailures}  状态变化 {sample.Flaps}";
        Channels = string.Join("\n", snapshot.Channels.Select(Line));
        RenderMonitorEvents();
        RenderClientLine();
        RefreshHome();
    }

    private void RenderMonitorEvents()
    {
        var window = _monitorEngine.Events;
        if (window.Count == 0)
        {
            MonitorEvents = "监测事件窗口还没有内容。";
            return;
        }
        var lines = new List<string>
        {
            $"共 {window.Count} 条，最多保留 {MonitorEngine.MaxEvents} 条。最新在上。"
        };
        for (var i = window.Count - 1; i >= 0 && lines.Count <= 20; i--)
            lines.Add($"{window[i].At:HH:mm:ss}  {window[i].Kind}  {window[i].Detail}");
        MonitorEvents = string.Join("\n", lines);
    }

    private void RenderClientLine()
    {
        if (Demo)
        {
            ClientLine = "演示数据不判断这台电脑的客户端。进程和端口来自固定样例。";
            ClientSteps = "演示数据不给出手动步骤。";
            return;
        }
        if (_latestLocal is not { } report ||
            DateTimeOffset.Now - report.SampledAt > MonitorEngine.LocalHeartbeat.Ttl)
        {
            ClientLine = "还没有采样。只读检查之后才会比较进程、监听和上游。";
            ClientSteps = "还没有采样。手动步骤只在读完进程、监听和这次上游之后才给出。";
            return;
        }
        var observation = report.Observation;
        var hopRunning = report.RunningClients.Any(item => item is "StarSky" or "magicspeed");
        var userOff = observation.UserTurnedProxyOff == true;
        // D3: one upstream source for both the topology line and the manual steps.
        var upstreamOk = CurrentUpstreamOk();
        string Describe(string name, bool running, bool? listening, bool? upstream) =>
            listening is null && !userOff
                ? name + " 监听证据不完整。"
                : name + " " + ClientLifecycle.Classify(running, listening == true, null, upstream, userOff).State;
        // StarSky has no first-hop upstream sample in this build; the Clash core gets the
        // same upstream value the manual steps use, so one page cannot say both.
        ClientLine = Describe("StarSky", hopRunning, observation.FirstHopOpen, null) + "\n"
            + Describe("Clash 核心", observation.CoreRunning == true, observation.MixedPortOpen, upstreamOk) + "\n"
            + "默认路径 HTTPS 单独显示。要恢复加速，请先在客户端界面确认状态，随后重新检查真实应用路径。";
        // ManualSteps is rendered from the Clash core state: it is the only client with a
        // documented local listener. Everything it says stays advice; nothing here acts.
        var coreState = ClientLifecycle.Classify(
            observation.CoreRunning == true,
            observation.MixedPortOpen == true,
            null,
            upstreamOk,
            userOff).State;
        ClientSteps = RenderSteps(coreState);
    }

    private bool? CurrentUpstreamOk()
    {
        var upstream = _monitorEngine.Read(MonitorEngine.UpstreamChannelId, DateTimeOffset.Now);
        if (upstream.SampledAt is null || upstream.Expired) return null;
        if (upstream.DisplayState == EvidenceState.Verified) return true;
        if (upstream.DisplayState == EvidenceState.Fault) return false;
        return null;
    }

    private static string RenderSteps(ClientLifecycleState state)
    {
        var steps = ClientLifecycle.ManualSteps(state);
        var lines = new List<string> { "状态 " + state + "。下面只由你自己核对。" };
        for (var i = 0; i < steps.Count; i++) lines.Add($"{i + 1}. {steps[i]}");
        return string.Join("\n", lines);
    }

    private static string FormatEvents(IEnumerable<string> lines)
    {
        var formatted = new List<string>();
        foreach (var line in lines)
        {
            var text = FormatEventLine(line);
            if (text.Length > 0) formatted.Add(text);
        }
        return formatted.Count == 0 ? "还没有写入本机会话记录。" : string.Join("\n", formatted);
    }

    private static string FormatEventLine(string line)
    {
        var text = line.Trim();
        if (text.Length == 0) return "";
        if (!text.StartsWith('{')) return text;
        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("message", out var messageValue) ||
                messageValue.ValueKind != JsonValueKind.String) return "";
            var message = messageValue.GetString();
            if (string.IsNullOrWhiteSpace(message)) return "";
            if (root.TryGetProperty("at", out var atValue)
                && atValue.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(atValue.GetString(), out var when))
                return when.ToLocalTime().ToString("HH:mm:ss") + "  " + message;
            return message;
        }
        catch (JsonException)
        {
            return "";
        }
    }

    // ------------------------------------------------------------------
    // Home refresh. Called after every read-only sample and from the
    // one-second monitor tick (RenderChannels). It recomputes display text
    // only; it never samples, writes or authorises anything.
    // ------------------------------------------------------------------
    private void RefreshHome()
    {
        DiagnoseLabel = Busy ? "正在检查…" : "立即诊断";

        var report = _latestLocal;
        var elapsed = report is null ? (TimeSpan?)null : DateTimeOffset.Now - report.SampledAt;
        HomeMeta = Demo
            ? "演示数据 · 不是这台电脑的实时结果"
            : report is null
                ? "尚未检测 · 只读采样每 20 秒"
                : $"最近检测 {report.SampledAt:HH:mm:ss} · {Age(elapsed ?? TimeSpan.Zero)} · 只读";

        var rows = BuildPathRows();
        RenderPathRows(rows);

        var known = rows.Count(row => !string.Equals(row.Tone, "Unknown", StringComparison.Ordinal));
        CoverageText = $"{known}/{rows.Count} 条路径有证据";
        CoveragePercent = rows.Count == 0 ? 0 : known * 100 / rows.Count;

        var channels = _monitorEngine.Snapshot(DateTimeOffset.Now).Channels;
        var channelFaults = channels.Count(channel =>
            channel.SampledAt is not null && !channel.Expired && channel.DisplayState == EvidenceState.Fault);
        AnomalyCount = rows.Count(row => row.Tone == "Fault") + channelFaults;
        AnomalyDetail = AnomalyCount == 0
            ? "路径段和监测通道都没有故障证据；Unknown 不计入正常。"
            : "按路径段与监测通道统计；Unknown 不计入正常，也不计入故障。";

        var events = _monitorEngine.Events;
        if (events.Count == 0)
        {
            LatestAlert = "本次会话还没有告警。";
            LatestAlertMeta = "监测事件窗口为空。";
        }
        else
        {
            var last = events[events.Count - 1];
            LatestAlert = last.Detail;
            LatestAlertMeta = $"{last.At:HH:mm:ss} · {EventKindLabel(last.Kind)}";
        }

        DescribeHeadline(report, elapsed);
    }

    private static string EventKindLabel(string kind) =>
        kind switch
        {
            MonitorEngine.EventSample => "采样",
            MonitorEngine.EventStart => "开始",
            MonitorEngine.EventPause => "暂停",
            MonitorEngine.EventStop => "停止",
            _ => kind
        };

    private void DescribeHeadline(DiagnosticReport? report, TimeSpan? elapsed)
    {
        if (Demo)
        {
            HomeHeadline = "演示数据";
            HomeTone = "Unknown";
            HomeBadge = "不是实时结果";
            HomeDetail = "演示模式使用固定样例，不读取这台电脑的网络设置。";
            return;
        }
        if (Busy)
        {
            HomeHeadline = "正在检查";
            HomeTone = "Idle";
            HomeBadge = "读取中";
            HomeDetail = "只读读取系统代理、进程、监听和探测；不会修改任何设置。";
            return;
        }
        if (report is null || !Sampled)
        {
            HomeHeadline = "尚未检查";
            HomeTone = "Idle";
            HomeBadge = "等待采样";
            HomeDetail = "还没有只读检查结果。点“立即诊断”读取这台电脑的当前状态，不会修改任何设置。";
            return;
        }
        if (Status == "读取失败")
        {
            HomeHeadline = "这次读取没有完成";
            HomeTone = "Fault";
            HomeBadge = "读取失败";
            HomeDetail = "这次读取没有完成。系统设置没有被修改。";
            return;
        }
        var stale = elapsed is { } age && age > MonitorEngine.LocalHeartbeat.Ttl;
        var (headline, tone, badge) = Status switch
        {
            nameof(FaultClass.Aligned) => ("本地路径一致", "Partial", "部分证据"),
            nameof(FaultClass.ProxyDrift) => ("代理配置不一致", "Fault", "异常"),
            nameof(FaultClass.CoreDown) => ("代理核心未就绪", "Fault", "异常"),
            nameof(FaultClass.FirstHopDown) => ("首跳没有就绪", "Fault", "异常"),
            nameof(FaultClass.UserOff) => ("代理已关闭", "Idle", "用户关闭"),
            nameof(FaultClass.ObservedOff) => ("代理处于关闭状态", "Unknown", "观察中"),
            _ => ("还无法判断", "Unknown", "证据不足")
        };
        HomeHeadline = headline;
        HomeTone = tone;
        HomeBadge = stale ? badge + " · 已过期" : badge;
        HomeDetail = Advice;
    }

    private IReadOnlyList<PathRow> BuildPathRows()
    {
        var rows = new List<PathRow>(5);
        var report = _latestLocal;
        if (Demo)
        {
            const string demo = "演示样例，不是这台电脑的读数。";
            rows.Add(new PathRow("系统代理", "127.0.0.1:7897", "Unknown", demo));
            rows.Add(new PathRow("本地核心", "在监听", "Unknown", demo));
            rows.Add(new PathRow("首跳", "在监听", "Unknown", demo));
            rows.Add(new PathRow("TUN", "Unknown", "Unknown", "这一版不读取 TUN/虚拟网卡状态。"));
            rows.Add(new PathRow("出口", "HTTPS 可达", "Unknown", demo));
            return rows;
        }
        if (report is null)
        {
            const string waiting = "还没有只读采样。";
            rows.Add(new PathRow("系统代理", "Unknown", "Unknown", waiting));
            rows.Add(new PathRow("本地核心", "Unknown", "Unknown", waiting));
            rows.Add(new PathRow("首跳", "Unknown", "Unknown", waiting));
            rows.Add(new PathRow("TUN", "Unknown", "Unknown", "这一版不读取 TUN/虚拟网卡状态。"));
            rows.Add(new PathRow("出口", "Unknown", "Unknown", "还没有上游 HTTPS 采样。"));
            return rows;
        }
        rows.Add(DescribeProxySelection(report));
        rows.Add(DescribeCore(report));
        rows.Add(DescribeFirstHop(report.Observation));
        rows.Add(new PathRow("TUN", "Unknown", "Unknown", "这一版不读取 TUN/虚拟网卡状态，未采集就不写成正常。"));
        rows.Add(DescribeEgress());
        return rows;
    }

    private static PathRow DescribeProxySelection(DiagnosticReport report)
    {
        var selection = report.ProxySelection;
        if (selection == "OFF")
            return new PathRow("系统代理", "OFF", "Idle",
                report.AutomaticProxySet
                    ? "开关关闭，但设置了自动配置脚本，需要人工确认。"
                    : "HKCU ProxyEnable=0，未设置自动配置脚本。");
        if (selection.StartsWith("127.0.0.1:", StringComparison.Ordinal))
            return new PathRow("系统代理", selection, "Partial", "指向本机回环端口。这只说明选择，不说明这条路径可用。");
        if (selection == "TARGET_OTHER")
            return new PathRow("系统代理", "TARGET_OTHER", "Unknown", "不是本机回环地址，本程序不继续判断上游。");
        return new PathRow("系统代理", "Unknown", "Unknown", "注册表读取完整度不足，不能当成已关闭。");
    }

    private static PathRow DescribeCore(DiagnosticReport report)
    {
        var observation = report.Observation;
        if (observation.CoreRunning is null || observation.MixedPortOpen is null)
            return new PathRow("本地核心", "Unknown", "Unknown", "进程或监听证据不完整，不能判断核心是否就绪。");
        if (observation.CoreRunning == true && observation.MixedPortOpen == true)
        {
            var core = report.Listeners.FirstOrDefault(listener =>
                listener.ProcessName is "verge-mihomo" or "mihomo");
            var detail = core is null
                ? "核心进程在运行，回环上有代理监听；监听正常不等于上游可用。"
                : $"127.0.0.1:{core.Port}（{core.ProcessName}）在监听；监听正常不等于上游可用。";
            return new PathRow("本地核心", "在监听", "Partial", detail);
        }
        return new PathRow("本地核心", "未就绪", "Fault", "核心进程或回环监听缺失。先看进程和端口，不要先改 Windows 代理。");
    }

    private static PathRow DescribeFirstHop(FaultObservation observation)
    {
        if (observation.FirstHopOpen == true)
            return new PathRow("首跳", "在监听", "Partial", "发现首跳进程在回环上监听。首跳正常不等于默认路径可用。");
        if (observation.FirstHopExpected == true)
            return new PathRow("首跳", "未监听", "Fault", "发现 StarSky 或 magicspeed，但首跳没有在监听。分开检查首跳，不要当成核心故障。");
        if (observation.FirstHopExpected == false)
            return new PathRow("首跳", "未部署", "Idle", "没有发现 StarSky 或 magicspeed 进程，这次不需要首跳。");
        return new PathRow("首跳", "Unknown", "Unknown", "首跳证据不完整。");
    }

    private PathRow DescribeEgress()
    {
        var upstream = _monitorEngine.Read(MonitorEngine.UpstreamChannelId, DateTimeOffset.Now);
        if (upstream.SampledAt is null)
            return new PathRow("出口", "Unknown", "Unknown", "还没有上游 HTTPS 采样。");
        if (upstream.Expired)
            return new PathRow("出口", "Unknown", "Unknown", $"上次 HTTPS 样本 {upstream.SampledAt:HH:mm:ss} 已过期，等待补采。");
        var at = upstream.SampledAt.Value.ToString("HH:mm:ss");
        // The home table is a summary; the exact probe evidence stays on the checks page.
        return upstream.DisplayState switch
        {
            EvidenceState.Verified => new PathRow("出口", "HTTPS 可达", "Verified", $"默认路径 HTTPS 探测通过（{at}）。逐项结果在检查页。"),
            EvidenceState.Fault => new PathRow("出口", "不可达", "Fault", $"默认路径 HTTPS 探测失败（{at}）。逐项结果在检查页。"),
            EvidenceState.Partial => new PathRow("出口", "部分可达", "Partial", $"部分目标未通过（{at}）。逐项结果在检查页。"),
            _ => new PathRow("出口", "Unknown", "Unknown", "上游 HTTPS 证据不足。逐项结果在检查页。")
        };
    }

    private void RenderPathRows(IReadOnlyList<PathRow> rows)
    {
        var unchanged = PathRows.Count == rows.Count;
        for (var index = 0; unchanged && index < rows.Count; index++)
            unchanged = PathRows[index] == rows[index];
        if (unchanged) return;
        PathRows.Clear();
        foreach (var row in rows) PathRows.Add(row);
    }

    private static string Age(TimeSpan elapsed) =>
        elapsed.TotalSeconds switch
        {
            < 10 => "刚刚",
            < 60 => $"{(int)elapsed.TotalSeconds} 秒前",
            < 3600 => $"{(int)elapsed.TotalMinutes} 分钟前",
            _ => $"{(int)elapsed.TotalHours} 小时前"
        };

    private static string FormatRun(RecoveryResult run)
    {
        var header = run.AuthorizationRefused
            ? "没有授权。没有启动脚本。" + Environment.NewLine + RecoveryConsent.RefusalText
            : "这次是" + RecoveryConsent.ModeLabel + "，不是真实生产写入。" + Environment.NewLine
              + RecoveryConsent.NotImplementedText;
        if (!run.ScriptStarted) return header + Environment.NewLine + run.Detail;
        return string.Join(Environment.NewLine,
        [
            header,
            run.CompleteSuccess ? "隔离事务证据齐全。" : "证据不齐全，不能记成恢复成功。",
            "授权目标：" + run.Target + "（授权方式：" + run.GrantedBy + "）",
            run.Isolation,
            "事务退出码 " + run.TransactionExit + "，预期 " + run.ExpectedTransactionExit + "。进程退出码 " + run.ProcessExit + "。",
            run.LiveUnchanged ? "开始和结束时，当前用户的 ProxyEnable 和 ProxyServer 相同。" : "开始和结束时，当前用户的代理指纹不同。",
            run.EvidenceScope,
            run.ProfileRestored ? "隔离配置文件已按快照哈希恢复。" : "隔离配置文件没有恢复到快照哈希。",
            run.JournalClear ? "事务日志已清除。" : "事务日志还在或没有读到这项证据。",
            run.WritesMatch ? "隔离写入符合这次场景。" : "隔离写入不符合这次场景。",
            "隔离写入：" + (string.IsNullOrWhiteSpace(run.Writes) ? "没有" : run.Writes.Trim()),
            (run.Cancelled ? "执行被取消。" : "") + (run.TimedOut ? "执行超时。" : ""),
            "脚本尾部：" + run.Detail,
            IsolatedRecovery.ManualGuidance
        ]);
    }
}

public sealed record CheckRow(string Id, string Name, string Evidence, string State, string Detail, string Purpose);

/// <summary>One segment of the home path table. Tone: Verified / Partial / Fault / Unknown / Idle.</summary>
public sealed record PathRow(string Label, string State, string Tone, string Detail);
