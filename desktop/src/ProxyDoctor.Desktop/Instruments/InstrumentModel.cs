using System;
using System.Collections.Generic;
using System.Linq;

namespace ProxyDoctor.Desktop.Instruments;

/// <summary>Terminal or transient state of one check group. Matches the shipped contract vocabulary.</summary>
public enum CheckOutcome
{
    Pending,
    Running,
    Pass,
    Warn,
    Fail,
    Skipped,
    Unsupported
}

/// <summary>
/// How a run ended. These three endings are NOT interchangeable and each gets its own headline,
/// tone and boundary text:
///   <see cref="Completed"/>          the run reached its end,
///   <see cref="Cancelled"/>          the person stopped it,
///   <see cref="InsufficientCoverage"/> it finished but measured too little to conclude anything.
/// </summary>
public enum RunOutcome
{
    Idle,
    Running,
    Completed,
    Cancelled,
    InsufficientCoverage
}

/// <summary>
/// What may be said about health, and nothing more.
/// <see cref="NoEvidence"/> is the state the old prototype got wrong: with zero conclusions it
/// showed a fully lit aperture, i.e. "perfect health from no evidence".
/// </summary>
public enum HealthState
{
    /// <summary>No health-bearing conclusion exists (zero measured, or only unsupported/skipped).</summary>
    NoEvidence,
    /// <summary>Within the scope actually measured, nothing anomalous was seen.</summary>
    WithinMeasuredScope,
    NeedsAttention,
    Faulted
}

/// <summary>
/// One check group as a *reduction of real evidence*: counts come from the evidence object the
/// runner returned, never from the view. Samples/Failures are request-level numbers.
/// </summary>
public sealed record AreaReading(
    string Id,
    string Title,
    CheckOutcome Outcome,
    int Samples,
    int Failures,
    TimeSpan Duration,
    string? ErrorClass,
    DateTimeOffset? MeasuredAt,
    string Summary,
    IReadOnlyList<string>? Notes = null)
{
    public IReadOnlyList<string> SafeNotes => Notes ?? Array.Empty<string>();
}

/// <summary>
/// One aggregated outage. <see cref="FailedRequests"/> is the request-level count rolled up into
/// this outage, so "2 outages, 7 failed requests" is representable and "7 incidents" is not claimed.
/// </summary>
public sealed record OutageGroup(string AreaId, string AreaTitle, string Cause, int FailedRequests, int Samples);

/// <summary>
/// The instrument's entire data surface. Seven concepts are kept in seven fields, because the
/// defect being fixed was exactly the collapse of them into two numbers:
///
///   1. <see cref="Concluded"/> / <see cref="Total"/>        diagnosis execution progress
///   2. <see cref="MeasuredCount"/> / <see cref="Total"/>    actual measured coverage
///   3. <see cref="PassRate"/>                              effective pass rate of *measured* checks
///   4. <see cref="Health"/> + <see cref="Aperture"/>       current health (nullable = neutral)
///   5. <see cref="Confidence"/>                            evidence trustworthiness
///   6. <see cref="FailedRequests"/>                        failed requests (request level)
///   7. <see cref="Incidents"/> / <see cref="Outages"/>     independent outage events (aggregated)
///
/// Nothing in here can be true of "the network" or "privacy" as a whole; those claims are not
/// derivable from any subset of these fields, which is why the boundary line is generated from the
/// same object rather than written by hand next to it.
/// </summary>
public sealed class InstrumentReading
{
    /// <summary>Coverage below this fraction can never be reported as a completed verdict.</summary>
    public const double MinimumConclusionCoverage = 0.6;

    public int Total { get; init; }
    public int Concluded { get; init; }
    public int MeasuredCount { get; init; }
    public int PassCount { get; init; }
    public int WarnCount { get; init; }
    public int FailCount { get; init; }
    public int UnsupportedCount { get; init; }
    public int SkippedCount { get; init; }
    public int PendingCount { get; init; }
    public int RunningCount { get; init; }

    /// <summary>已得结论 / 总项 — the contract progress formula. Skipped/Pending/Running never advance it.</summary>
    public double Progress { get; init; }

    /// <summary>实测项 / 总项 — areas that actually produced a measurement.</summary>
    public double Coverage { get; init; }

    /// <summary>
    /// Health aperture in [0,1], or <c>null</c> when there is no health-bearing conclusion.
    /// Null is rendered as an unlit neutral aperture: no evidence must not look like full health.
    /// </summary>
    public double? Aperture { get; init; }

    /// <summary>Pass / (Pass+Warn+Fail), or null when the denominator is zero.</summary>
    public double? PassRate { get; init; }

    /// <summary>Σ evidence quality / total, in [0,1].</summary>
    public double Confidence { get; init; }

    public int FailedRequests { get; init; }
    public int Incidents { get; init; }
    public IReadOnlyList<OutageGroup> Outages { get; init; } = Array.Empty<OutageGroup>();

    public CheckOutcome Worst { get; init; } = CheckOutcome.Pending;
    public HealthState Health { get; init; } = HealthState.NoEvidence;
    public RunOutcome Outcome { get; init; } = RunOutcome.Idle;
    public string FocusTitle { get; init; } = "";
    public DateTimeOffset? MeasuredAt { get; init; }

    public static readonly InstrumentReading Empty = new();

    /// <summary>Severity ladder for the arc colour and the list marks, so one rule drives both.</summary>
    public static int Severity(CheckOutcome outcome) => outcome switch
    {
        CheckOutcome.Fail => 5,
        CheckOutcome.Warn => 4,
        // Unsupported is a conclusion but NOT a failure: it ranks below Warn, above Pass.
        CheckOutcome.Unsupported => 2,
        CheckOutcome.Pass => 1,
        _ => 0
    };

    /// <summary>Only a real conclusion advances progress.</summary>
    public static bool CountsAsConcluded(CheckOutcome outcome) => outcome
        is CheckOutcome.Pass or CheckOutcome.Warn or CheckOutcome.Fail or CheckOutcome.Unsupported;

    /// <summary>Only a measurement can carry health. Unsupported/Skipped/Pending/Running cannot.</summary>
    public static bool CountsAsMeasured(CheckOutcome outcome) =>
        outcome is CheckOutcome.Pass or CheckOutcome.Warn or CheckOutcome.Fail;

    /// <summary>
    /// Evidence quality of one area, in [0,1]:
    ///   quality = (0.4 + 0.6 * min(1, samples/2)) * freshness
    ///   freshness = 1 for age &lt;= 300 s, else exp(-(age-300)/600)
    /// An area with no health-bearing conclusion contributes 0, so a mostly-unsupported run can
    /// never report high trustworthiness.
    /// </summary>
    public static double AreaQuality(AreaReading area, DateTimeOffset now)
    {
        if (area is null || !CountsAsMeasured(area.Outcome)) return 0;
        var sampleWeight = 0.4 + 0.6 * Math.Min(1.0, Math.Max(0, area.Samples) / 2.0);
        double freshness = 1.0;
        if (area.MeasuredAt is { } at)
        {
            var age = (now - at).TotalSeconds;
            if (age > 300) freshness = Math.Exp(-(age - 300) / 600.0);
        }
        return Math.Clamp(sampleWeight * freshness, 0, 1);
    }

    public static InstrumentReading From(
        IReadOnlyList<AreaReading> areas,
        RunOutcome outcome,
        DateTimeOffset now)
    {
        areas ??= Array.Empty<AreaReading>();
        var total = areas.Count;
        var concluded = areas.Count(area => CountsAsConcluded(area.Outcome));
        var measured = areas.Count(area => CountsAsMeasured(area.Outcome));
        var passes = areas.Count(area => area.Outcome == CheckOutcome.Pass);
        var warns = areas.Count(area => area.Outcome == CheckOutcome.Warn);
        var fails = areas.Count(area => area.Outcome == CheckOutcome.Fail);
        var unsupported = areas.Count(area => area.Outcome == CheckOutcome.Unsupported);
        var skipped = areas.Count(area => area.Outcome == CheckOutcome.Skipped);
        var pending = areas.Count(area => area.Outcome == CheckOutcome.Pending);
        var runningAreas = areas.Where(area => area.Outcome == CheckOutcome.Running).ToList();

        // ---- 3. health denominator: measured only. Unsupported is NOT in numerator or denominator.
        var healthDenominator = passes + warns + fails;
        // A run that did not measure enough of the ten groups is not allowed to state a health
        // level at all: with 4 measured groups a full aperture would read as "healthy" while 6
        // groups were never looked at. Refusing the verdict is the honest output. The same holds
        // for a cancelled run - it has conclusions, but not a complete one.
        var mayStateHealth = outcome is not (RunOutcome.Idle or RunOutcome.InsufficientCoverage
            or RunOutcome.Cancelled);
        double? aperture = healthDenominator == 0 || !mayStateHealth
            ? null
            : Math.Clamp(1.0 - (fails + 0.5 * warns) / healthDenominator, 0.0, 1.0);
        double? passRate = healthDenominator == 0 ? null : passes / (double)healthDenominator;

        // ---- 6/7. failed requests vs aggregated outages.
        var failedRequests = areas.Sum(area => Math.Max(0, area.Failures));
        var outages = BuildOutages(areas);

        // ---- worst conclusion
        var worst = CheckOutcome.Pending;
        foreach (var area in areas)
        {
            if (!CountsAsConcluded(area.Outcome)) continue;
            if (Severity(area.Outcome) > Severity(worst)) worst = area.Outcome;
        }

        // ---- 5. confidence
        var confidence = total == 0 ? 0 : Math.Clamp(areas.Sum(area => AreaQuality(area, now)) / total, 0, 1);

        var health = aperture is null
            ? HealthState.NoEvidence
            : fails > 0
                ? HealthState.Faulted
                : warns > 0
                    ? HealthState.NeedsAttention
                    : HealthState.WithinMeasuredScope;

        var focus = runningAreas.FirstOrDefault();
        var lastMeasured = areas.Where(area => CountsAsMeasured(area.Outcome) && area.MeasuredAt is not null)
            .Select(area => area.MeasuredAt!.Value)
            .DefaultIfEmpty(DateTimeOffset.MinValue)
            .Max();

        return new InstrumentReading
        {
            Total = total,
            Concluded = concluded,
            MeasuredCount = measured,
            PassCount = passes,
            WarnCount = warns,
            FailCount = fails,
            UnsupportedCount = unsupported,
            SkippedCount = skipped,
            PendingCount = pending,
            RunningCount = runningAreas.Count,
            Progress = total == 0 ? 0 : concluded / (double)total,
            Coverage = total == 0 ? 0 : measured / (double)total,
            Aperture = aperture,
            PassRate = passRate,
            Confidence = confidence,
            FailedRequests = failedRequests,
            Incidents = outages.Count,
            Outages = outages,
            Worst = worst,
            Health = health,
            Outcome = outcome,
            FocusTitle = focus?.Title ?? "",
            MeasuredAt = lastMeasured == DateTimeOffset.MinValue ? null : lastMeasured
        };
    }

    /// <summary>
    /// Outage aggregation: one outage = one (检查项, 错误分类) pair with at least one failed
    /// request. Three failing requests to three targets through one broken path are ONE outage with
    /// three failed requests, not three incidents. Two different error classes in the same area are
    /// two outages, because they need two different fixes.
    /// </summary>
    private static List<OutageGroup> BuildOutages(IReadOnlyList<AreaReading> areas)
    {
        var groups = new Dictionary<string, OutageGroup>(StringComparer.Ordinal);
        foreach (var area in areas)
        {
            var failed = area.Failures > 0 || area.Outcome == CheckOutcome.Fail;
            if (!failed) continue;
            var cause = string.IsNullOrWhiteSpace(area.ErrorClass)
                ? area.Outcome == CheckOutcome.Fail ? "未分类失败" : "请求失败"
                : area.ErrorClass!;
            var key = area.Id + "\u0000" + cause;
            if (groups.TryGetValue(key, out var existing))
            {
                groups[key] = existing with
                {
                    FailedRequests = existing.FailedRequests + Math.Max(0, area.Failures),
                    Samples = existing.Samples + Math.Max(0, area.Samples)
                };
            }
            else
            {
                groups[key] = new OutageGroup(area.Id, area.Title, cause, Math.Max(0, area.Failures), Math.Max(0, area.Samples));
            }
        }
        return groups.Values
            .OrderByDescending(group => group.FailedRequests)
            .ThenBy(group => group.AreaTitle, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Which ending a run had. Cancellation is decided by the caller (it is an event, not a
    /// property of the data); coverage shortage is decided from the data.
    /// </summary>
    public static RunOutcome DecideOutcome(bool running, bool cancelRequested, int concluded, int measured, int total)
    {
        if (running) return RunOutcome.Running;
        if (cancelRequested) return RunOutcome.Cancelled;
        if (concluded == 0 && measured == 0) return RunOutcome.InsufficientCoverage;
        if (total > 0 && measured / (double)total < MinimumConclusionCoverage) return RunOutcome.InsufficientCoverage;
        return RunOutcome.Completed;
    }
}

/// <summary>One of the seven independent read-outs shown under the instrument.</summary>
public sealed record InstrumentMetric(string Key, string Label, string Value, string Note, string Tone);
