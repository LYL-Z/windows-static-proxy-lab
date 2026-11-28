using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ProxyDoctor.Desktop.Diagnosis;

/// <summary>
/// “故障诊断”窗口的状态机。它按 <see cref="DiagnosisAreaCatalog"/> 预先列出全部检查组，
/// 逐项等待 <see cref="IDiagnosisRunner"/> 的真实结果，进度只来自“已得到结论的项数 / 总项数”。
/// 这里没有任何定时器：一项没有返回，进度就不会动。
/// </summary>
public sealed partial class DiagnosisViewModel : ObservableObject
{
    private readonly IDiagnosisRunner _runner;
    private readonly IDiagnosisHost _host;
    private CancellationTokenSource? _cancellation;
    private Stopwatch? _clock;
    private bool _lastRunCancelled;

    public DiagnosisViewModel(IDiagnosisRunner runner, IDiagnosisHost host, bool animationsEnabled = true)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        AnimationsEnabled = animationsEnabled;
        foreach (var area in DiagnosisAreaCatalog.All)
            Items.Add(new DiagnosisItemViewModel(area, RetestItemAsync, CopyText));
    }

    public ObservableCollection<DiagnosisItemViewModel> Items { get; } = new();

    /// <summary>汇总区里的后续操作。窗口只负责把它们画成按钮。</summary>
    public ObservableCollection<DiagnosisFollowUpAction> FollowUps { get; } = new();

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _hasRun;

    [ObservableProperty]
    private bool _animationsEnabled = true;

    [ObservableProperty]
    private bool _redact;

    [ObservableProperty]
    private bool _reportVisible;

    [ObservableProperty]
    private double _progressValue;

    [ObservableProperty]
    private string _progressText = "还没有开始。进度只随已完成项推进。";

    [ObservableProperty]
    private string _phaseText = "尚未开始";

    [ObservableProperty]
    private string _summaryCounts = "";

    [ObservableProperty]
    private string _headline = "已列出 10 个检查组。点“开始检测”逐项执行。";

    [ObservableProperty]
    private string _headlineTone = "TextPrimary";

    [ObservableProperty]
    private string _advice = "检测只读：不读取凭据，也不修改系统代理。";

    [ObservableProperty]
    private string _reportText = "";

    [ObservableProperty]
    private string _notice = "";

    public int PassCount => Items.Count(item => item.Status == DiagnosisStatus.Pass);
    public int WarnCount => Items.Count(item => item.Status == DiagnosisStatus.Warn);
    public int FailCount => Items.Count(item => item.Status == DiagnosisStatus.Fail);
    public int UnsupportedCount => Items.Count(item => item.Status == DiagnosisStatus.Unsupported);
    public int SkippedCount => Items.Count(item => item.Status == DiagnosisStatus.Skipped);

    /// <summary>
    /// 进度分子：只有真正拿到结论的项。Skipped 是“没执行”，所以不计入，
    /// 取消之后进度条不会跳到 100%。
    /// </summary>
    public int CompletedCount => PassCount + WarnCount + FailCount + UnsupportedCount;

    public bool ShowStart => !IsRunning && !HasRun;
    public bool ShowCancel => IsRunning;
    public bool ShowRerun => !IsRunning && HasRun;
    public bool ShowSummary => !IsRunning && HasRun;
    public bool ShowExport => HasRun;

    partial void OnIsRunningChanged(bool value) => NotifyRunSurface();

    partial void OnHasRunChanged(bool value) => NotifyRunSurface();

    partial void OnRedactChanged(bool value)
    {
        if (ReportVisible) ReportText = BuildReport(value);
    }

    private void NotifyRunSurface()
    {
        OnPropertyChanged(nameof(ShowStart));
        OnPropertyChanged(nameof(ShowCancel));
        OnPropertyChanged(nameof(ShowRerun));
        OnPropertyChanged(nameof(ShowSummary));
        OnPropertyChanged(nameof(ShowExport));
    }

    /// <summary>执行全部检查组，并把旧结果清空，避免旧结论残留成“这次”的结果。</summary>
    public Task RunAllAsync() => RunAsync(Items.ToList(), resetAll: true);

    /// <summary>只重跑一项；其余项的状态、耗时与证据保持不变。</summary>
    public Task RetestItemAsync(DiagnosisItemViewModel item)
    {
        if (item is null) throw new ArgumentNullException(nameof(item));
        if (item.Status == DiagnosisStatus.Running) return Task.CompletedTask;
        return RunAsync(new[] { item }, resetAll: false);
    }

    /// <summary>只重跑失败项。警告与通过项保持原结果。</summary>
    public Task RetestFailedAsync() =>
        RunAsync(Items.Where(item => item.Status == DiagnosisStatus.Fail).ToList(), resetAll: false);

    /// <summary>请求取消。关闭窗口时也走这里；已经拿到的结果不会被清掉。</summary>
    public void RequestCancel()
    {
        var cancellation = _cancellation;
        if (cancellation is null) return;
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 与 finally 里的释放竞争时忽略：这一轮已经结束了。
        }
    }

    /// <summary>生成 Markdown 报告。redact 为 true 时把 IP 地址脱敏（对应 PowerShell 的 -Redact 开关）。</summary>
    public string BuildReport(bool redact)
    {
        var summary = Summarize(_lastRunCancelled);
        var builder = new StringBuilder();
        builder.AppendLine("# 故障诊断报告");
        builder.AppendLine();
        builder.AppendLine("- 生成时间：" + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        builder.AppendLine("- 检查组：" + Items.Count + " 项，得到结论 " + CompletedCount + " 项，跳过 " + summary.Skipped + " 项");
        builder.AppendLine("- 汇总：" + DiagnosisText.Counts(summary));
        builder.AppendLine("- 结论：" + Headline);
        builder.AppendLine("- 边界：只读诊断；不读取凭据，不修改系统代理。"
            + (redact ? " 本报告中的 IP 地址已脱敏。" : " 本报告中的 IP 地址未脱敏。"));
        builder.AppendLine();
        builder.AppendLine("| # | 检查组 | 状态 | 耗时 | 摘要 |");
        builder.AppendLine("| --- | --- | --- | --- | --- |");
        for (var index = 0; index < Items.Count; index++)
        {
            var item = Items[index];
            builder.AppendLine("| " + (index + 1) + " | " + Cell(item.Title) + " | " + item.StatusText + " | " + item.ElapsedText
                + " | " + Cell(item.Summary) + " |");
        }
        builder.AppendLine();
        for (var index = 0; index < Items.Count; index++)
        {
            var item = Items[index];
            if (item.EvidenceRows.Count == 0 && string.IsNullOrWhiteSpace(item.ErrorClass)) continue;
            builder.AppendLine("## " + (index + 1) + ". " + item.Title + " — " + item.StatusText);
            builder.AppendLine();
            builder.AppendLine("- 摘要：" + Cell(item.Summary));
            builder.AppendLine("- 耗时：" + item.ElapsedText);
            builder.AppendLine();
            builder.AppendLine("| 字段 | 值 |");
            builder.AppendLine("| --- | --- |");
            foreach (var row in item.EvidenceRows)
                builder.AppendLine("| " + Cell(row.Field) + " | " + Cell(row.Value) + " |");
            builder.AppendLine();
        }
        builder.AppendLine("---");
        builder.AppendLine();
        builder.AppendLine("报告由“故障诊断”窗口生成；它只是状态与证据的文本副本，不会改动任何设置。");
        var text = builder.ToString();
        return redact ? DiagnosisRedactor.Redact(text) : text;
    }

    [RelayCommand]
    private Task Start() => RunAllAsync();

    [RelayCommand]
    private void Cancel() => RequestCancel();

    [RelayCommand]
    private Task Retest(DiagnosisItemViewModel item) => RetestItemAsync(item);

    [RelayCommand]
    private Task RetestFailed() => RetestFailedAsync();

    [RelayCommand]
    private void ExportReport()
    {
        ReportText = BuildReport(Redact);
        ReportVisible = true;
        Notice = "";
    }

    [RelayCommand]
    private void HideReport() => ReportVisible = false;

    [RelayCommand]
    private void CopyReport()
    {
        try
        {
            _host.CopyText(BuildReport(Redact));
            Notice = "报告已交给剪贴板。";
        }
        catch (Exception ex)
        {
            Notice = "复制失败：" + ex.GetType().Name + "。";
        }
    }

    private void CopyText(string text) => _host.CopyText(text);

    private async Task RunAsync(IReadOnlyList<DiagnosisItemViewModel> targets, bool resetAll)
    {
        if (targets.Count == 0 || IsRunning) return;
        var previous = resetAll
            ? null
            : targets.ToDictionary(item => item, item => item.Capture());
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        _clock = Stopwatch.StartNew();
        Notice = "";
        ReportVisible = false;
        ReportText = "";
        FollowUps.Clear();
        HasRun = false;
        IsRunning = true;
        var cancelled = false;
        try
        {
            if (resetAll)
                foreach (var item in Items) item.Reset();
            RefreshProgress();
            for (var index = 0; index < targets.Count; index++)
            {
                if (token.IsCancellationRequested)
                {
                    SkipFrom(targets, index, "已取消：运行被取消，这一项没有执行。");
                    cancelled = true;
                    break;
                }
                var item = targets[index];
                PhaseText = "正在检测：" + item.Title + "（" + (index + 1) + " / " + targets.Count + "）";
                await RunItemAsync(item, token);
                RefreshProgress();
                if (token.IsCancellationRequested)
                {
                    SkipFrom(targets, index + 1, "已取消：运行被取消，这一项没有执行。");
                    cancelled = true;
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            cancelled = token.IsCancellationRequested;
            foreach (var item in targets)
                if (item.IsRunning) item.Fail(ex, TimeSpan.Zero);
            Notice = "这一次运行中止：" + ex.GetType().Name + "。";
        }
        finally
        {
            cancelled = cancelled || token.IsCancellationRequested;
            if (cancelled && previous is not null)
            {
                // 单项重测被取消时，把这一项恢复成重测之前的结论：
                // 旧结果本来就有证据，不该因为一次没跑完的重测而消失。
                foreach (var pair in previous)
                    if (pair.Key.Status is DiagnosisStatus.Skipped or DiagnosisStatus.Running)
                        pair.Key.Restore(pair.Value);
            }
            _clock?.Stop();
            var clock = _clock;
            _clock = null;
            _cancellation?.Dispose();
            _cancellation = null;
            _lastRunCancelled = cancelled;
            IsRunning = false;
            HasRun = true;
            PhaseText = cancelled
                ? previous is null
                    ? "已取消：已完成的项保留，未开始的项记为跳过。"
                    : "已取消：这一项保持上一次的结论。"
                : clock is null ? "检测结束。" : "检测结束，总耗时 " + DiagnosisFormat.Duration(clock.Elapsed) + "。";
            CompleteRun(cancelled);
            RefreshProgress();
        }
    }

    private async Task RunItemAsync(DiagnosisItemViewModel item, CancellationToken token)
    {
        item.Begin();
        // 单独重测一个已完成的项时，CompletedCount 会先减一；进度条必须立刻跟着回落。
        RefreshProgress();
        var watch = Stopwatch.StartNew();
        try
        {
            // 每一项都放到线程池执行：即使某个执行器内部是同步探测，窗口也仍然可以拖动和关闭。
            var result = await Task.Run(() => _runner.RunItemAsync(item.Area, token), token);
            watch.Stop();
            item.Apply(result, watch.Elapsed);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            watch.Stop();
            item.Skip("已取消：这一项在返回结果之前被取消，没有证据。");
        }
        catch (NotImplementedException ex)
        {
            watch.Stop();
            item.Apply(
                new DiagnosisItemResult(DiagnosisStatus.Unsupported, "执行器尚未接线：" + ex.Message),
                watch.Elapsed);
        }
        catch (Exception ex)
        {
            watch.Stop();
            item.Fail(ex, watch.Elapsed);
        }
    }

    private static void SkipFrom(IReadOnlyList<DiagnosisItemViewModel> targets, int startIndex, string reason)
    {
        for (var index = startIndex; index < targets.Count; index++)
        {
            var item = targets[index];
            if (item.Status is DiagnosisStatus.Pending or DiagnosisStatus.Running) item.Skip(reason);
        }
    }

    private void CompleteRun(bool cancelled)
    {
        var summary = Summarize(cancelled);
        Headline = DiagnosisText.Headline(summary);
        HeadlineTone = DiagnosisText.Tone(summary);
        Advice = DiagnosisText.Advice(summary);
        FollowUps.Clear();
        if (cancelled) return;
        try
        {
            foreach (var action in _host.CreateFollowUps(summary))
            {
                if (action is null || string.IsNullOrWhiteSpace(action.Title)) continue;
                FollowUps.Add(action);
            }
        }
        catch (Exception ex)
        {
            Advice = Advice + "（宿主的后续操作没有生成：" + ex.GetType().Name + "。）";
        }
        if (summary.Fail > 0)
            FollowUps.Add(new DiagnosisFollowUpAction(
                "retest-failed",
                "重跑失败项",
                "只重新执行失败的检查组，其他结果保留。",
                RetestFailedCommand));
    }

    private void RefreshProgress()
    {
        var total = Items.Count;
        var completed = CompletedCount;
        ProgressValue = total == 0 ? 0 : completed * 100.0 / total;
        var percent = ProgressValue.ToString("0", CultureInfo.InvariantCulture);
        ProgressText = !HasRun && !IsRunning
            ? "还没有开始。进度只随已完成项推进。"
            : completed == total
                ? "已完成 " + completed + " / " + total + " 项（" + percent + "%）"
                : HasRun
                    ? "已完成 " + completed + " / " + total + " 项（" + percent + "%）；" + SkippedCount + " 项跳过不计入进度"
                    : "已完成 " + completed + " / " + total + " 项（" + percent + "%）";
        SummaryCounts = DiagnosisText.Counts(Summarize(_lastRunCancelled));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(PassCount));
        OnPropertyChanged(nameof(WarnCount));
        OnPropertyChanged(nameof(FailCount));
        OnPropertyChanged(nameof(UnsupportedCount));
        OnPropertyChanged(nameof(SkippedCount));
    }

    private DiagnosisSummary Summarize(bool cancelled) =>
        new(PassCount, WarnCount, FailCount, UnsupportedCount, SkippedCount, cancelled);

    private static string Cell(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "—";
        return value.Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|");
    }
}

/// <summary>状态文案、汇总结论与建议。都是纯文本映射，方便单元测试。</summary>
internal static class DiagnosisText
{
    public static string StatusLabel(DiagnosisStatus status) => status switch
    {
        DiagnosisStatus.Pending => "待检测",
        DiagnosisStatus.Running => "检测中",
        DiagnosisStatus.Pass => "通过",
        DiagnosisStatus.Warn => "警告",
        DiagnosisStatus.Fail => "失败",
        DiagnosisStatus.Skipped => "已跳过",
        DiagnosisStatus.Unsupported => "未支持",
        _ => status.ToString()
    };

    public static string Counts(DiagnosisSummary summary)
    {
        var text = summary.Pass + " 通过 / " + summary.Warn + " 警告 / " + summary.Fail + " 失败 / "
            + summary.Unsupported + " 未支持";
        return summary.Skipped > 0 ? text + " / " + summary.Skipped + " 跳过" : text;
    }

    public static string Headline(DiagnosisSummary summary)
    {
        if (summary.Cancelled)
            return "检测已取消：已得到的 " + summary.Resolved + " 项结论保留，未执行的项记为跳过。";
        if (summary.Fail > 0) return "有 " + summary.Fail + " 项检查失败。";
        if (summary.Warn > 0) return "有 " + summary.Warn + " 项需要关注的警告。";
        if (summary.Pass > 0 && summary.Unsupported == 0 && summary.Skipped == 0)
            return "经系统检测，当前加速功能正常！";
        if (summary.Pass > 0)
        {
            var limits = new List<string>(2);
            if (summary.Unsupported > 0) limits.Add(summary.Unsupported + " 项在本机未支持");
            if (summary.Skipped > 0) limits.Add(summary.Skipped + " 项被跳过");
            return "已执行的 " + summary.Pass + " 项全部通过；" + string.Join("，", limits) + "，不能据此宣称整体正常。";
        }
        if (summary.Unsupported > 0) return "本机没有可执行的检查项：" + summary.Unsupported + " 项未支持。";
        return "没有检查组给出结论。";
    }

    public static string Tone(DiagnosisSummary summary)
    {
        if (summary.Cancelled) return "TextPrimary";
        if (summary.Fail > 0) return "Danger";
        if (summary.Warn > 0) return "Warning";
        if (summary.Pass > 0 && summary.Unsupported == 0 && summary.Skipped == 0) return "Success";
        return "TextPrimary";
    }

    public static string Advice(DiagnosisSummary summary)
    {
        if (summary.Cancelled) return "已完成的结果保留；点“重新检测”会重新执行全部检查组。";
        if (summary.Fail > 0)
            return "先点“重跑失败项”确认不是瞬时抖动；仍然失败时，再打开恢复中心查看隔离恢复器的证据。";
        if (summary.Warn > 0)
            return "展开警告项可以查看目标、路径、样本数和阶段耗时；警告不等于失败，但需要人看一眼。";
        if (summary.Unsupported > 0)
            return "未支持项没有执行，也没有被显示成通过；补上执行器之后它们才会给出结论。";
        if (summary.Skipped > 0) return "有 " + summary.Skipped + " 项被跳过（没有执行）；点“重新检测”可以再跑一遍。";
        return "需要长期观察时可以到监测页看分段延迟；这个窗口只做一次逐项检测。";
    }
}

/// <summary>
/// 报告里的 IP 脱敏（对应命令行风格的 -Redact 开关）。保留 IPv4 的前两段便于比对，
/// 环回地址与时钟时间原样保留，其余 IPv6 整体替换成 &lt;ipv6&gt;。
/// </summary>
internal static class DiagnosisRedactor
{
    private static readonly Regex Ipv4Pattern = new(
        @"(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.])",
        RegexOptions.CultureInvariant);

    private static readonly Regex Ipv6Pattern = new(
        @"(?<![0-9A-Fa-f:])(?:[0-9A-Fa-f]{0,4}:){2,7}[0-9A-Fa-f]{0,4}(?![0-9A-Fa-f:])",
        RegexOptions.CultureInvariant);

    private static readonly Regex ClockPattern = new(
        @"^\d{1,2}:\d{2}:\d{2}$",
        RegexOptions.CultureInvariant);

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return Ipv6Pattern.Replace(Ipv4Pattern.Replace(text, MaskIpv4), MaskIpv6);
    }

    private static string MaskIpv4(Match match)
    {
        var value = match.Value;
        if (value is "127.0.0.1" or "0.0.0.0") return value;
        var parts = value.Split('.');
        if (parts.Length != 4) return value;
        return parts[0] + "." + parts[1] + ".x.x";
    }

    private static string MaskIpv6(Match match)
    {
        var value = match.Value;
        if (value is "::1" or "::") return value;
        if (ClockPattern.IsMatch(value)) return value;
        return "<ipv6>";
    }
}
