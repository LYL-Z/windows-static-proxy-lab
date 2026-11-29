namespace ProxyDoctor;

/// <summary>
/// Retry policy for one probe.  Bounded on purpose: a diagnostic probe that keeps
/// retrying turns a 4 s failure into a 30 s freeze, and the point of retrying is to
/// separate "the chain dropped this handshake" from "the path does not work", not to
/// keep trying until something passes.
///
/// Only transient transport kinds are retried.  A remote anomaly means the server
/// answered (a retry cannot change a 500 or a malformed body) and a name that did not
/// resolve will not resolve 250 ms later, so retrying those would only widen the window
/// in which the report says nothing.
/// </summary>
public sealed record ProbeRetryPolicy
{
    /// <summary>Total attempts per probe, i.e. 2 = one retry.</summary>
    public int MaxAttempts { get; init; } = 2;

    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Up to this fraction of the delay is added as jitter, so retries do not sync up.</summary>
    public double JitterFraction { get; init; } = 0.25;

    public static ProbeRetryPolicy Default { get; } = new();

    public static bool IsRetryable(ProbeErrorKind? kind) =>
        kind is ProbeErrorKind.TlsHandshake
            or ProbeErrorKind.ConnectionClosed
            or ProbeErrorKind.Timeout
            or ProbeErrorKind.ProxyTunnel;

    /// <summary>Exponential backoff after attempt number <paramref name="failedAttempt"/> (1-based).</summary>
    public TimeSpan DelayFor(int failedAttempt)
    {
        if (failedAttempt < 1) throw new ArgumentOutOfRangeException(nameof(failedAttempt));
        var exponent = Math.Min(failedAttempt - 1, 16);
        var baseMs = BaseDelay.TotalMilliseconds * Math.Pow(2, exponent);
        var capped = Math.Min(baseMs, MaxDelay.TotalMilliseconds);
        var jitter = 1.0 + JitterFraction * Random.Shared.NextDouble();
        return TimeSpan.FromMilliseconds(capped * jitter);
    }

    public string Describe() =>
        $"maxAttempts={MaxAttempts} base={BaseDelay.TotalMilliseconds:0}ms max={MaxDelay.TotalMilliseconds:0}ms retryable=TlsHandshake,ConnectionClosed,Timeout,ProxyTunnel";
}

/// <summary>
/// One probe that actually hit the network (a cache hit and a shared waiter are not
/// samples: they did not measure anything).
/// </summary>
public sealed record ProbeSample(
    string Target,
    string Via,
    bool Received,
    int? StatusCode,
    long ElapsedMs,
    ProbeErrorKind? ErrorKind,
    int Attempts,
    bool FirstAttemptFailed,
    ProbeErrorKind? FirstFailureKind,
    bool HeadersOnly,
    DateTimeOffset SampledAt)
{
    /// <summary>The same success rule the PowerShell contract uses: a response with a 2xx/3xx status.</summary>
    public bool Success => Received && StatusCode is >= 200 and < 400;
}

/// <summary>
/// In-memory perf window for the C# probe chain, rendered into the shared contract shape.
///
/// Two rates are kept apart on purpose: <c>firstFailureRate</c> counts first attempts
/// only, <c>retrySuccessRate</c> counts retries that were actually run.  Mixing them
/// would let a retry policy that halves the failure rate look like a path that got
/// better, when all that improved is how often CAB tries again.
///
/// Fields this runtime cannot measure are left empty, not estimated: HttpClient exposes
/// no DNS/connect/TLS segmentation and the headers-only probes do not read a body, so
/// dns/connect/tls are n=0 and throughputP50 is null.
/// </summary>
public sealed class ProbeMetrics
{
    public const int Capacity = 256;

    private readonly object _gate = new();
    private readonly Queue<ProbeSample> _window = new();
    private long _cacheHits;
    private long _cacheExpired;

    public int Count
    {
        get { lock (_gate) return _window.Count; }
    }

    public long CacheHits => Interlocked.Read(ref _cacheHits);

    public long CacheExpired => Interlocked.Read(ref _cacheExpired);

    public void Add(ProbeSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        lock (_gate)
        {
            _window.Enqueue(sample);
            while (_window.Count > Capacity) _window.Dequeue();
        }
    }

    public void CountCacheHit() => Interlocked.Increment(ref _cacheHits);

    public void CountCacheExpired() => Interlocked.Increment(ref _cacheExpired);

    public void Clear()
    {
        lock (_gate) _window.Clear();
    }

    public PerfSummary Snapshot(string channel, string via, IReadOnlyList<string> targets, string retryPolicy, TimeSpan? window = null)
    {
        ProbeSample[] samples;
        lock (_gate) samples = _window.ToArray();
        if (window is { } span && span > TimeSpan.Zero)
        {
            var cutoff = DateTimeOffset.Now - span;
            samples = samples.Where(sample => sample.SampledAt >= cutoff).ToArray();
        }

        var success = samples.Count(sample => sample.Success);
        var firstFailures = samples.Count(sample => sample.FirstAttemptFailed);
        var retried = samples.Count(sample => sample.Attempts > 1);
        var retrySuccess = samples.Count(sample => sample.Attempts > 1 && sample.Success);

        var kinds = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sample in samples)
        {
            if (sample.Success) continue;
            var key = (sample.ErrorKind ?? ProbeErrorKind.Unknown).ToString();
            kinds[key] = kinds.TryGetValue(key, out var count) ? count + 1 : 1;
        }

        var all = samples.Select(sample => (double)sample.ElapsedMs);
        var headersOnly = samples.Where(sample => sample.HeadersOnly).Select(sample => (double)sample.ElapsedMs);

        return new PerfSummary
        {
            Samples = samples.Length,
            Success = success,
            Failure = samples.Length - success,
            FirstFailureRate = Rate(firstFailures, samples.Length),
            RetrySuccessRate = retried == 0 ? null : Rate(retrySuccess, retried),
            Dns = LatencyStats.Empty,
            Connect = LatencyStats.Empty,
            Tls = LatencyStats.Empty,
            Ttfb = LatencyStats.FromSamples(headersOnly),
            Total = LatencyStats.FromSamples(all),
            ThroughputP50 = null,
            ErrorKinds = kinds,
            MeasuredAt = DateTimeOffset.Now,
            Scope = new PerfScope(
                channel,
                via,
                targets,
                retryPolicy,
                "csharp-probe:no-dns/connect/tls-segmentation; ttfb=headers-only samples; throughput=not measured"),
            RetriedSamples = retried,
            RetrySuccess = retrySuccess,
            CacheHits = (int)CacheHits,
            CacheExpired = (int)CacheExpired
        };
    }

    private static double Rate(int part, int whole) =>
        whole <= 0 ? 0 : Math.Round(100.0 * part / whole, 0, MidpointRounding.AwayFromZero);
}
