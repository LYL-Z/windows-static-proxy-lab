namespace ProxyDoctor;

public sealed record ChannelSample(
    string Id,
    string Name,
    DateTimeOffset SampledAt,
    TimeSpan Interval,
    TimeSpan Ttl,
    EvidenceState State,
    string Evidence,
    string? Failure)
{
    public bool Expired(DateTimeOffset now) => now - SampledAt > Ttl;

    public EvidenceState Display(DateTimeOffset now, bool monitorFaulted)
    {
        if (monitorFaulted) return EvidenceState.Fault;
        if (Expired(now)) return EvidenceState.Unknown;
        return State;
    }
}

public static class SampleGate
{
    public static bool Accept(int seenEpoch, int currentEpoch, bool paused, bool demo) =>
        seenEpoch == currentEpoch && !paused && !demo;
}

public sealed class FaultStreak
{
    public int Consecutive { get; private set; }
    public int Flaps { get; private set; }
    public string? Last { get; private set; }
    private bool _seen;

    public string Observe(string? failure)
    {
        if (_seen && Last != failure) Flaps++;
        _seen = true;
        if (failure is null)
        {
            Consecutive = 0;
            Last = null;
            return "recovered";
        }
        if (Last == failure)
        {
            Consecutive++;
            return "repeat";
        }
        Consecutive = 1;
        Last = failure;
        return "new";
    }
}

public static class ClientLayers
{
    public static string Decide(bool processPresent, bool portPresent, bool? upstreamOk, bool userOff)
    {
        if (userOff)
            return "已记录用户关闭。不启动客户端，也不打开系统代理。";
        if (processPresent && portPresent && upstreamOk == false)
            return "进程和本地端口都在，这次上游请求失败。不会重启 StarSky 或 Clash。重启进程不等于加速已经恢复。";
        if (!processPresent)
            return "客户端进程不在。没有可调用的官方自动重连接口。不会把启动进程写成加速已恢复。";
        if (!portPresent)
            return "进程还在，但没有确认本地监听。缺少监听不能从一次不完整的 netstat 推断出来。";
        if (upstreamOk is null)
            return "进程和端口在，上游还没有本次采样。本地监听正常不等于上游可用。";
        return "进程、端口和这次上游请求都有结果。这仍不能证明某个应用已经恢复。";
    }
}

/// <summary>What the alert aggregator decided for one recorded sample.</summary>
public sealed record MonitorAlertDecision(
    bool Notify,
    int FailuresInWindow,
    int Suppressed,
    string Reason);

/// <summary>
/// Aggregates fault alerts so a burst of failures cannot turn into a notification storm.
///
/// Before this, every <see cref="MonitorTransition.NewFailure"/> notified: a path that
/// fails on every 90 s tick produces a notification every 90 s for as long as it lasts,
/// and a flapping path produces one per flap.  That is noise, and noise is how a real
/// alert gets missed.
///
/// Policy: the first failure in a window notifies; a *different* failure (a changed kind,
/// which is new information) notifies too; repeats of a failure that was already reported
/// are counted and suppressed; and a hard cap bounds how many notifications one window can
/// emit, so an alternating failure cannot flap the tray either.  Recovery notifies once and
/// reports how many were suppressed.  Suppression never hides the failures --
/// <see cref="MonitorAlertDecision"/> carries the window counts and the channel snapshot
/// still shows the real state.
/// </summary>
public sealed class MonitorAlertAggregator
{
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromMinutes(5);
    public const int DefaultMaxNotificationsPerWindow = 3;

    private readonly object _gate = new();
    private readonly Dictionary<string, Window> _windows = new(StringComparer.Ordinal);
    private readonly TimeSpan _window;
    private readonly int _maxNotifications;

    public MonitorAlertAggregator() : this(DefaultWindow, DefaultMaxNotificationsPerWindow) { }

    public MonitorAlertAggregator(TimeSpan window, int maxNotificationsPerWindow = DefaultMaxNotificationsPerWindow)
    {
        if (window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window));
        if (maxNotificationsPerWindow < 1) throw new ArgumentOutOfRangeException(nameof(maxNotificationsPerWindow));
        _window = window;
        _maxNotifications = maxNotificationsPerWindow;
    }

    public MonitorAlertDecision Observe(string channelId, MonitorTransition transition, string? failure, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelId);
        lock (_gate)
        {
            if (!_windows.TryGetValue(channelId, out var window)) _windows[channelId] = window = new Window(at);
            if (at - window.StartedAt > _window) window.Reset(at);

            switch (transition)
            {
                case MonitorTransition.NewFailure:
                case MonitorTransition.RepeatFailure:
                    window.Failures++;
                    var different = failure is not null &&
                                    !string.Equals(failure, window.LastNotifiedFailure, StringComparison.Ordinal);
                    var capReached = window.Notifications >= _maxNotifications;
                    if ((!window.Notified || different) && !capReached)
                    {
                        window.Notified = true;
                        window.Notifications++;
                        window.LastNotifiedFailure = failure;
                        return new MonitorAlertDecision(true, window.Failures, window.Suppressed,
                            window.Notifications == 1 ? "first failure in this window" : "a different failure appeared in this window");
                    }
                    window.Suppressed++;
                    return new MonitorAlertDecision(false, window.Failures, window.Suppressed,
                        capReached ? "notification cap reached in this window" : "failure already reported in this window");

                case MonitorTransition.Recovered:
                    var failures = window.Failures;
                    var suppressed = window.Suppressed;
                    var wasNotified = window.Notified;
                    window.Reset(at);
                    return wasNotified
                        ? new MonitorAlertDecision(true, failures, suppressed, "recovered after a reported failure")
                        : new MonitorAlertDecision(false, failures, suppressed, "recovered without a reported failure");

                default:
                    return new MonitorAlertDecision(false, window.Failures, window.Suppressed, "no transition");
            }
        }
    }

    private sealed class Window(DateTimeOffset startedAt)
    {
        public DateTimeOffset StartedAt { get; private set; } = startedAt;
        public int Failures { get; set; }
        public int Suppressed { get; set; }
        public int Notifications { get; set; }
        public bool Notified { get; set; }
        public string? LastNotifiedFailure { get; set; }

        public void Reset(DateTimeOffset at)
        {
            StartedAt = at;
            Failures = 0;
            Suppressed = 0;
            Notifications = 0;
            Notified = false;
            LastNotifiedFailure = null;
        }
    }
}
