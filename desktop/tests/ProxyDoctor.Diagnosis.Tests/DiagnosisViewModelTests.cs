using System.Diagnostics;
using System.Globalization;
using ProxyDoctor.Desktop.Diagnosis;
using Xunit;

namespace ProxyDoctor.Diagnosis.Tests;

/// <summary>
/// 只看 <see cref="DiagnosisViewModel"/> 的状态机：进度只随完成项推进、
/// 取消后未开始的项是 Skipped、失败项计入汇总。执行器是脚本化的，不发起任何网络访问。
/// </summary>
public sealed class DiagnosisViewModelTests
{
    private static readonly IReadOnlyList<DiagnosisArea> Areas = DiagnosisAreaCatalog.All;

    [Fact]
    public async Task Progress_only_advances_when_an_item_completes()
    {
        var gates = Gates();
        var runner = new ScriptedRunner(Areas.ToDictionary(
            area => area.Id,
            area => (Func<CancellationToken, Task<DiagnosisItemResult>>)(_ => gates[area.Id].Task)));
        var model = new DiagnosisViewModel(runner, new RecordingHost(), animationsEnabled: false);

        var run = model.RunAllAsync();
        await WaitUntilAsync(() => model.Items[0].Status == DiagnosisStatus.Running);

        // 第一项正在执行：还一项都没有结论，进度必须是 0。
        Assert.Equal(0, model.CompletedCount);
        Assert.Equal(0d, model.ProgressValue);
        Assert.Equal("已完成 0 / 10 项（0%）", model.ProgressText);

        gates[Areas[0].Id].SetResult(Passed);
        await WaitUntilAsync(() => model.Items[1].Status == DiagnosisStatus.Running);

        // 只有第一项完成：1 / 10，不是 2 / 10，也不是“按时间推进”。
        Assert.Equal(1, model.CompletedCount);
        Assert.Equal(10d, model.ProgressValue);
        Assert.Equal(DiagnosisStatus.Pass, model.Items[0].Status);
        Assert.Equal(DiagnosisStatus.Running, model.Items[1].Status);

        foreach (var area in Areas.Skip(1)) gates[area.Id].SetResult(Passed);
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(10, model.CompletedCount);
        Assert.Equal(100d, model.ProgressValue);
        Assert.Equal("10 通过 / 0 警告 / 0 失败 / 0 未支持", model.SummaryCounts);
        Assert.False(model.IsRunning);
        Assert.True(model.HasRun);
        Assert.Contains("经系统检测，当前加速功能正常", model.Headline);
    }

    [Fact]
    public async Task Cancel_keeps_completed_items_and_marks_unstarted_as_skipped()
    {
        var gates = Gates();
        var runner = new ScriptedRunner(Areas.ToDictionary(
            area => area.Id,
            area => (Func<CancellationToken, Task<DiagnosisItemResult>>)(token => gates[area.Id].Task.WaitAsync(token))));
        var model = new DiagnosisViewModel(runner, new RecordingHost(), animationsEnabled: false);

        var run = model.RunAllAsync();
        await WaitUntilAsync(() => model.Items[0].Status == DiagnosisStatus.Running);
        gates[Areas[0].Id].SetResult(Passed);
        await WaitUntilAsync(() => model.Items[1].Status == DiagnosisStatus.Running);

        model.RequestCancel();
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(DiagnosisStatus.Pass, model.Items[0].Status);
        Assert.Equal(DiagnosisStatus.Skipped, model.Items[1].Status);
        for (var index = 2; index < model.Items.Count; index++)
            Assert.Equal(DiagnosisStatus.Skipped, model.Items[index].Status);

        // 跳过不计入进度：取消之后进度停在 1 / 10，而不是跳到 100%。
        Assert.Equal(1, model.CompletedCount);
        Assert.Equal(10d, model.ProgressValue);
        Assert.Equal(1, model.PassCount);
        Assert.Equal(9, model.SkippedCount);
        Assert.False(model.IsRunning);
        Assert.Equal("检测已取消：已得到的 1 项结论保留，未执行的项记为跳过。", model.Headline);
        Assert.Equal("1 通过 / 0 警告 / 0 失败 / 0 未支持 / 9 跳过", model.SummaryCounts);
    }

    [Fact]
    public async Task Failed_item_is_counted_in_the_summary()
    {
        var failing = "dns-doh";
        var runner = new ScriptedRunner(Areas.ToDictionary(
            area => area.Id,
            area => (Func<CancellationToken, Task<DiagnosisItemResult>>)(_ => Task.FromResult(
                area.Id == failing
                    ? new DiagnosisItemResult(DiagnosisStatus.Fail, "解析超时")
                    : Passed))));
        var host = new RecordingHost();
        var model = new DiagnosisViewModel(runner, host, animationsEnabled: false);

        await model.RunAllAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, model.FailCount);
        Assert.Equal(9, model.PassCount);
        Assert.Equal(0, model.UnsupportedCount);
        Assert.Equal(10, model.CompletedCount);
        Assert.Equal("9 通过 / 0 警告 / 1 失败 / 0 未支持", model.SummaryCounts);
        Assert.Equal("有 1 项检查失败。", model.Headline);
        Assert.Equal("解析超时", model.Items.First(item => item.Id == failing).Summary);

        // 汇总区给的可执行后续操作里必须有“重跑失败项”，它只会重跑失败项。
        Assert.Contains(model.FollowUps, action => action.Id == "retest-failed");
        Assert.Single(host.Summaries);
        Assert.Equal(1, host.Summaries[0].Fail);
        Assert.Equal(9, host.Summaries[0].Pass);
    }

    [Fact]
    public async Task Redacted_report_masks_public_ips_but_keeps_loopback_and_clock_times()
    {
        var measuredAt = new DateTimeOffset(2026, 11, 28, 6, 52, 10, TimeSpan.Zero);
        var runner = new ScriptedRunner(Areas.ToDictionary(
            area => area.Id,
            area => (Func<CancellationToken, Task<DiagnosisItemResult>>)(_ => Task.FromResult(
                area.Id == "reachability"
                    ? new DiagnosisItemResult(DiagnosisStatus.Pass, "境外目标正常", new DiagnosisEvidence(
                        "203.0.113.7:443",
                        "tcp://203.0.113.7:443 (via 127.0.0.1:7890)",
                        4,
                        4,
                        0,
                        TimeSpan.FromMilliseconds(480),
                        null,
                        measuredAt))
                    : Passed))));
        var model = new DiagnosisViewModel(runner, new RecordingHost(), animationsEnabled: false);

        await model.RunAllAsync().WaitAsync(TimeSpan.FromSeconds(10));

        var plain = model.BuildReport(redact: false);
        var redacted = model.BuildReport(redact: true);
        Assert.Contains("203.0.113.7", plain);
        Assert.DoesNotContain("203.0.113.7", redacted);
        Assert.Contains("203.0.x.x", redacted);
        Assert.Contains("127.0.0.1", redacted);
        Assert.DoesNotContain("<ipv6>", redacted);
        Assert.Contains(measuredAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), redacted);
    }

    private static readonly DiagnosisItemResult Passed = new(DiagnosisStatus.Pass, "样例通过");

    private static Dictionary<string, TaskCompletionSource<DiagnosisItemResult>> Gates() =>
        Areas.ToDictionary(
            area => area.Id,
            _ => new TaskCompletionSource<DiagnosisItemResult>(TaskCreationOptions.RunContinuationsAsynchronously));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(10))
                throw new TimeoutException("等待窗口状态变化超时。");
            await Task.Delay(5);
        }
    }

    private sealed class ScriptedRunner : IDiagnosisRunner
    {
        private readonly IReadOnlyDictionary<string, Func<CancellationToken, Task<DiagnosisItemResult>>> _scripts;

        public ScriptedRunner(IReadOnlyDictionary<string, Func<CancellationToken, Task<DiagnosisItemResult>>> scripts) =>
            _scripts = scripts;

        public Task<DiagnosisItemResult> RunItemAsync(DiagnosisArea area, CancellationToken cancellationToken) =>
            _scripts.TryGetValue(area.Id, out var script)
                ? script(cancellationToken)
                : Task.FromResult(Passed);
    }

    private sealed class RecordingHost : IDiagnosisHost
    {
        public List<DiagnosisSummary> Summaries { get; } = new();

        public List<string> Copies { get; } = new();

        public IReadOnlyList<DiagnosisFollowUpAction> FollowUps { get; set; } = Array.Empty<DiagnosisFollowUpAction>();

        public void CopyText(string text) => Copies.Add(text);

        public IReadOnlyList<DiagnosisFollowUpAction> CreateFollowUps(DiagnosisSummary summary)
        {
            Summaries.Add(summary);
            return FollowUps;
        }
    }
}
