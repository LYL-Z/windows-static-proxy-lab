using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ProxyDoctor.Desktop.Instruments;

/// <summary>
/// Every string the instrument is allowed to say. Kept in one place so the wording can be reviewed
/// as wording — the whole point of this file is that no sentence claims more than the fields in
/// <see cref="InstrumentReading"/> support.
///
/// Hard rules encoded here:
///   * Unsupported / Skipped / Pending / Running are never described as passing;
///   * a finished run never produces "网络健康" or "隐私已完整保护";
///   * 正常结束 / 用户取消 / 覆盖不足 have three different headlines, tones and boundaries;
///   * the seven metrics have seven different labels, values and notes.
/// </summary>
public static class InstrumentText
{
    public static string OutcomeToken(CheckOutcome outcome) => outcome.ToString();

    public static string OutcomeLabel(CheckOutcome outcome) => outcome switch
    {
        CheckOutcome.Pending => "待检测",
        CheckOutcome.Running => "执行中",
        CheckOutcome.Pass => "通过",
        CheckOutcome.Warn => "警告",
        CheckOutcome.Fail => "失败",
        CheckOutcome.Skipped => "已跳过",
        CheckOutcome.Unsupported => "未支持",
        _ => "未知"
    };

    public static string RunLabel(RunOutcome outcome) => outcome switch
    {
        RunOutcome.Idle => "尚未开始",
        RunOutcome.Running => "诊断进行中",
        RunOutcome.Completed => "正常结束",
        RunOutcome.Cancelled => "用户取消",
        RunOutcome.InsufficientCoverage => "覆盖不足",
        _ => "未知"
    };

    /// <summary>
    /// Tone token used by the headline dot, the arc colour and the seam bleed.
    ///
    /// While a run is in flight this is the tone of the worst conclusion *so far* — that is the
    /// whole point of "弧色 = 最差结论": the rim tells you what has already been established, and
    /// the headline plus the boundary sentence tell you that the run is not finished. With nothing
    /// concluded yet there is no worst conclusion, so the tone is Neutral and the arc is unlit.
    /// </summary>
    public static string Tone(InstrumentReading reading)
    {
        if (reading.Outcome == RunOutcome.Idle) return "Neutral";
        if (reading.Outcome == RunOutcome.Cancelled) return "Cancelled";
        if (reading.Outcome == RunOutcome.InsufficientCoverage) return "Warn";
        return reading.Health switch
        {
            HealthState.Faulted => "Fault",
            HealthState.NeedsAttention => "Warn",
            HealthState.WithinMeasuredScope => "Pass",
            _ => "Neutral"
        };
    }

    /// <summary>
    /// Tone of the run ending itself (the badge), deliberately separate from <see cref="Tone"/>,
    /// which is about what was measured. "正常结束" is a statement about the run, so it must not be
    /// painted with the health colour (a red badge reading "正常结束" is a contradiction).
    /// </summary>
    public static string RunTone(InstrumentReading reading) => reading.Outcome switch
    {
        RunOutcome.Idle => "Idle",
        RunOutcome.Running => "Running",
        RunOutcome.Completed => "Pass",
        RunOutcome.Cancelled => "Cancelled",
        RunOutcome.InsufficientCoverage => "Warn",
        _ => "Neutral"
    };

    public static string Headline(InstrumentReading reading) => reading.Outcome switch
    {
        RunOutcome.Idle => "尚未检测",
        RunOutcome.Running => "正在检测",
        RunOutcome.Cancelled => "检测已取消",
        RunOutcome.InsufficientCoverage => "覆盖不足，无法下结论",
        _ => reading.Health switch
        {
            HealthState.Faulted => "已测项存在故障",
            HealthState.NeedsAttention => "已测项需要关注",
            HealthState.WithinMeasuredScope => "已测项未见异常",
            _ => "没有可用结论"
        }
    };

    public static string HealthLabel(InstrumentReading reading) => reading.Health switch
    {
        HealthState.Faulted => "存在故障",
        HealthState.NeedsAttention => "需要关注",
        HealthState.WithinMeasuredScope => "已测部分未见异常",
        _ => "证据不足（中性）"
    };

    public static string SubLine(InstrumentReading reading)
    {
        var conclusion = $"{reading.Concluded} / {reading.Total} 项有结论";
        return reading.Outcome switch
        {
            RunOutcome.Idle => $"0 / {reading.Total} 项有结论 · 孔径保持中性",
            RunOutcome.Running => reading.FocusTitle.Length == 0
                ? $"{conclusion} · 正在等待下一项返回"
                : $"{conclusion} · 正在执行 {reading.FocusTitle}",
            _ => $"{conclusion} · 实测 {reading.MeasuredCount} / {reading.Total} · 独立故障 {reading.Incidents} 起"
        };
    }

    /// <summary>
    /// The sentence that prevents the finished state from over-claiming. Generated from the same
    /// reading, so it cannot drift away from the numbers above it.
    /// </summary>
    public static string Boundary(InstrumentReading reading)
    {
        var uncovered = reading.Total - reading.MeasuredCount;
        return reading.Outcome switch
        {
            RunOutcome.Idle => "还没有检测：没有证据的时候，孔径显示为中性灰，不会亮。",
            RunOutcome.Running => "进度只随真实结论推进；正在执行的项目还没有结论，弧不会抢在完成数前面。",
            RunOutcome.Cancelled =>
                $"你取消了这次检测：已完成 {reading.Concluded} 项的结论保留，其余没有证据。取消不等于通过。",
            RunOutcome.InsufficientCoverage =>
                $"只覆盖了 {reading.MeasuredCount} / {reading.Total} 项（{Percent(reading.Coverage)}），"
                + "证据不足以判断任何一侧：既不能说是健康，也不能说是故障。",
            _ => reading.Health switch
            {
                HealthState.Faulted =>
                    $"以上是这次实测到的故障；未实测的 {uncovered} 项没有结论。"
                    + "这不等同于网络健康，也不等同于隐私已完整保护。",
                HealthState.NeedsAttention =>
                    "需要人看一眼的项目已列出；未实测的项没有结论，"
                    + "不能据此宣称网络健康或隐私已完整保护。",
                HealthState.WithinMeasuredScope =>
                    $"「未见异常」只覆盖这次实测的 {reading.MeasuredCount} 项；未实测的 {uncovered} 项没有结论。"
                    + "这不等同于网络健康，也不等同于隐私已完整保护。",
                _ => "这次运行没有产生任何能承载健康结论的证据；孔径保持中性。"
            }
        };
    }

    public const string FormulaLine =
        "弧长 = 已得结论 / 10　孔径亮度 = 1 − (失败 + 0.5 × 警告) / 有结论项　弧色 = 最差结论（未支持不计入健康）";

    /// <summary>The seven read-outs, each with its own label, value, note and tone.</summary>
    public static IReadOnlyList<InstrumentMetric> Metrics(InstrumentReading reading)
    {
        var progress = Percent(reading.Progress);
        var coverage = Percent(reading.Coverage);
        var healthDenominator = reading.PassCount + reading.WarnCount + reading.FailCount;

        var passRateValue = reading.PassRate is { } rate
            ? $"{reading.PassCount} / {healthDenominator} · {Percent(rate)}"
            : "—";
        var passRateTone = reading.PassRate is null
            ? "Neutral"
            : reading.FailCount > 0 ? "Fault" : reading.WarnCount > 0 ? "Warn" : "Pass";

        var confidenceTone = reading.Confidence >= 0.75 ? "Pass" : reading.Confidence >= 0.45 ? "Warn" : "Neutral";
        var confidenceLabel = reading.Confidence >= 0.75 ? "较高" : reading.Confidence >= 0.45 ? "中等" : "偏低";

        return new[]
        {
            new InstrumentMetric("execution-progress", "诊断执行进度",
                $"{reading.Concluded} / {reading.Total} · {progress}",
                "只数已得结论的项；跳过、待检、执行中都不计入", "Brand"),
            new InstrumentMetric("measured-coverage", "实际检测覆盖率",
                $"{reading.MeasuredCount} / {reading.Total} · {coverage}",
                "真正测到的项才算覆盖；未支持项没有测量", "Info"),
            new InstrumentMetric("effective-pass-rate", "有效检查通过率",
                passRateValue,
                healthDenominator == 0
                    ? "分母为 0：没有任何一项拿到能承载健康结论的证据"
                    : $"分母只有有结论的 {healthDenominator} 项；未支持、跳过、待检都不在分母里",
                passRateTone),
            new InstrumentMetric("health-state", "当前健康状态",
                HealthLabel(reading),
                "已测部分的加权结果，不是整机健康结论", reading.Aperture is null ? "Neutral" : passRateTone),
            new InstrumentMetric("evidence-confidence", "证据可信程度",
                $"{confidenceLabel} · {Percent(reading.Confidence)}",
                "样本越少、越旧，可信度越低；没有结论的项不计分", confidenceTone),
            new InstrumentMetric("failed-requests", "失败请求数",
                reading.FailedRequests.ToString(CultureInfo.InvariantCulture),
                "各检查证据里 Failures 的求和，是请求级计数", reading.FailedRequests > 0 ? "Fault" : "Neutral"),
            new InstrumentMetric("outage-events", "独立故障事件数",
                reading.Incidents.ToString(CultureInfo.InvariantCulture),
                "按 outage 聚合：同一检查项 + 同一错误分类算一起", reading.Incidents > 0 ? "Fault" : "Neutral")
        };
    }

    /// <summary>Outage list text: what the aggregated incident count is made of.</summary>
    public static string OutageText(InstrumentReading reading)
    {
        if (reading.Outages.Count == 0)
            return reading.FailedRequests > 0
                ? "没有可归属的 outage；失败请求没有错误分类。"
                : "没有失败请求，也没有 outage。";
        var lines = new List<string>
        {
            $"{reading.Outages.Count} 起独立故障，共 {reading.FailedRequests} 次失败请求："
        };
        foreach (var outage in reading.Outages)
        {
            lines.Add($"· {outage.AreaTitle} · {outage.Cause} · 失败请求 {outage.FailedRequests} · 样本 {outage.Samples}");
        }
        return string.Join(Environment.NewLine, lines);
    }

    public static string Percent(double value) =>
        (Math.Clamp(value, 0, 1) * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

    /// <summary>A metric value can be a percentage or a count; both are shown with the same rhythm.</summary>
    public static string ShortDate(DateTimeOffset? at) =>
        at is { } when ? when.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "—";

    public static string Details(AreaReading area)
    {
        var lines = new List<string>
        {
            $"样本 {area.Samples} · 失败请求 {area.Failures} · 耗时 {Duration(area.Duration)}",
            $"测量时间 {ShortDate(area.MeasuredAt)}" + (string.IsNullOrWhiteSpace(area.ErrorClass) ? "" : $" · 错误分类 {area.ErrorClass}")
        };
        lines.AddRange(area.SafeNotes);
        return string.Join(Environment.NewLine, lines.Where(line => !string.IsNullOrWhiteSpace(line)));
    }

    public static string Duration(TimeSpan value)
    {
        if (value < TimeSpan.Zero) value = TimeSpan.Zero;
        return value.TotalSeconds >= 10
            ? value.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
            : value.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms";
    }
}
