using System;
using System.Collections.Generic;
using System.Linq;

namespace Cab.Direction.Model
{
    /// <summary>
    /// Mirrors the shipped contract in desktop/src/ProxyDoctor.Desktop/Diagnosis/IDiagnosisRunner.cs.
    /// The prototype must not invent a different state vocabulary.
    /// </summary>
    public enum Status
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
    /// The real evidence fields the diagnosis window already renders:
    /// target / path / samples / success / failure / stage ms / error class / measured-at.
    /// </summary>
    public sealed class Evidence
    {
        public string Target { get; init; } = "";
        public string Path { get; init; } = "";
        public int Samples { get; init; }
        public int Successes { get; init; }
        public int Failures { get; init; }
        public int StageMs { get; init; }
        public string ErrorClass { get; init; } = "";
        public string MeasuredAt { get; init; } = "";
    }

    public sealed class CheckItem
    {
        public string Id { get; init; } = "";
        public string Title { get; init; } = "";
        public Status Status { get; init; }
        public int DurationMs { get; init; }
        public string Summary { get; init; } = "";
        public Evidence Evidence { get; init; } = new Evidence();
    }

    /// <summary>
    /// Everything the visualiser is allowed to read. No field here is invented by the view:
    /// each one is either a contract field or a pure reduction of contract fields.
    /// </summary>
    public sealed class HealthModel
    {
        public int Total { get; init; }
        public int Resolved { get; init; }
        public double Progress { get; init; }
        public Status Worst { get; init; }
        public double Aperture { get; init; }
        public int Incidents { get; init; }
        public int RunningIndex { get; init; }
        public string FocusTitle { get; init; } = "";
        public string FocusDetail { get; init; } = "";
        public IReadOnlyList<CheckItem> Items { get; init; } = Array.Empty<CheckItem>();

        /// <summary>
        /// Severity ladder used by both the arc colour and the list dots, so one rule drives both.
        /// Unsupported is NOT a failure (contract), so it ranks below Warn.
        /// </summary>
        public static int Severity(Status s) => s switch
        {
            Status.Fail => 5,
            Status.Warn => 4,
            Status.Unsupported => 2,
            Status.Pass => 1,
            _ => 0
        };

        /// <summary>
        /// Progress is the contract formula: only concluded items count.
        /// Skipped / Pending / Running never advance it.
        /// </summary>
        public static bool CountsTowardProgress(Status s) =>
            s is Status.Pass or Status.Warn or Status.Fail or Status.Unsupported;

        public static HealthModel FromItems(IReadOnlyList<CheckItem> items)
        {
            int total = items.Count;
            int resolved = items.Count(i => CountsTowardProgress(i.Status));
            int fails = items.Count(i => i.Status == Status.Fail);
            int warns = items.Count(i => i.Status == Status.Warn);
            int incidents = items.Where(i => i.Evidence is not null).Sum(i => i.Evidence.Failures);

            Status worst = Status.Pending;
            foreach (CheckItem item in items)
            {
                if (CountsTowardProgress(item.Status) && Severity(item.Status) > Severity(worst))
                {
                    worst = item.Status;
                }
            }

            CheckItem? running = items.FirstOrDefault(i => i.Status == Status.Running);
            CheckItem focus = running ?? items.LastOrDefault(i => CountsTowardProgress(i.Status)) ?? items.First();
            double concludedRate = resolved == 0 ? 0 : (fails + warns) / (double)resolved;

            return new HealthModel
            {
                Total = total,
                Resolved = resolved,
                Progress = total == 0 ? 0 : resolved / (double)total,
                Worst = worst,
                // Aperture closes as concluded items go bad; it is a rate, never a fake "score".
                Aperture = Math.Clamp(1.0 - concludedRate, 0.0, 1.0),
                Incidents = incidents,
                RunningIndex = running is null ? -1 : items.ToList().IndexOf(running),
                FocusTitle = focus.Title,
                FocusDetail = running is not null
                    ? "正在执行 · 样本 " + running.Evidence.Samples + " · 已用 " + running.DurationMs + " ms"
                    : "共 " + total + " 项 · 已得结论 " + resolved + " 项",
                Items = items
            };
        }
    }
}
