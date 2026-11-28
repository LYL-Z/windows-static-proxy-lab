namespace ProxyDoctor;

/// <summary>How a probe result was produced.</summary>
public enum ProbeDispatch
{
    /// <summary>This call started the request.</summary>
    Fresh,

    /// <summary>An identical request was already in flight; this call shared its result.</summary>
    SharedInFlight,

    /// <summary>The result came from cached evidence inside its TTL; its SampledAt is the original sample.</summary>
    CacheHit
}

/// <summary>
/// One probe request.  <see cref="Key"/> is the dedupe identity (via + target): two calls
/// with the same key are the same measurement, not two measurements.
/// </summary>
public sealed record ProbeRequest(
    string Target,
    string Via,
    TimeSpan Deadline,
    HttpCompletionOption Completion,
    Func<HttpResponseMessage, Task<string?>>? ReadBody = null)
{
    /// <summary>Dedupe identity.  The path (via) is part of it: proxied and direct probes never merge.</summary>
    public string Key => Via + "|" + Target;

    /// <summary>
    /// Idempotency key from the requirement: target + path + window.  Two samples in the
    /// same window are interchangeable evidence; a sample in the next window is not.
    /// </summary>
    public string IdempotencyKey(TimeSpan window, DateTimeOffset at) =>
        window <= TimeSpan.Zero
            ? Key
            : Key + "|" + (at.ToUnixTimeMilliseconds() / Math.Max(1, (long)window.TotalMilliseconds));
}

public sealed record ProbeResult(
    string Target,
    string Via,
    bool Received,
    int? StatusCode,
    long ElapsedMs,
    ProbeErrorKind? ErrorKind,
    string? ErrorTypeName,
    string? Body,
    string? BodyErrorType,
    int Attempts,
    bool FirstAttemptFailed,
    ProbeErrorKind? FirstFailureKind,
    ProbeDispatch Dispatch,
    DateTimeOffset SampledAt)
{
    /// <summary>The response the probe received, or the failure it hit.  Null only on success.</summary>
    public string? Failure => Received ? null : ErrorTypeName ?? "no response";

    /// <summary>True when a retry produced the evidence; <see cref="FirstFailureKind"/> says what the first attempt hit.</summary>
    public bool RecoveredByRetry => Attempts > 1 && Received;

    /// <summary>
    /// Evidence shape the UI already consumes.  Semantics are preserved exactly:
    /// <see cref="ProbeFact.Error"/> stays null whenever any response arrived (a 5xx is a
    /// response), and <see cref="ProbeFact.ElapsedMs"/> stays this probe's own elapsed time.
    /// </summary>
    public ProbeFact ToProbeFact(string pathLabel) => new(Target, StatusCode, ElapsedMs, Failure, pathLabel)
    {
        ErrorKind = Received ? null : ErrorKind?.ToString(),
        Attempts = Attempts,
        Shared = Dispatch != ProbeDispatch.Fresh,
        SampledAt = SampledAt
    };
}

/// <summary>
/// Runs probes so that the same target on the same path is not sampled twice at once,
/// and so that one target cannot be hammered:
///
///  * single flight: concurrent calls with the same key await one request instead of each
///    opening a connection through a chain where a single handshake costs 1.5-4.7 s,
///  * per-key start rate limit: two *different* windows for the same key are still spaced
///    by <see cref="MinIntervalPerKey"/>, so a caller loop cannot turn into a probe storm,
///  * global concurrency cap, so a burst cannot saturate the uplink and make every probe
///    slow (which would be measured as a regression that is really self-inflicted),
///  * a flight is cancelled only when its last waiter leaves; one caller cancelling never
///    cancels evidence another caller is waiting for.
/// </summary>
public sealed class ProbeScheduler : IDisposable
{
    public static readonly TimeSpan MinIntervalPerKey = TimeSpan.FromSeconds(1);
    public const int MaxConcurrent = 4;

    private readonly object _gate = new();
    private readonly Dictionary<string, Flight> _flights = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _nextStart = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _concurrency;
    private readonly TimeSpan _minInterval;
    private readonly ProbeRetryPolicy _retryPolicy;
    private long _shared;
    private long _fresh;

    public ProbeScheduler(int maxConcurrent = MaxConcurrent, TimeSpan? minIntervalPerKey = null, ProbeRetryPolicy? retryPolicy = null)
    {
        if (maxConcurrent < 1) throw new ArgumentOutOfRangeException(nameof(maxConcurrent));
        _concurrency = new SemaphoreSlim(maxConcurrent, maxConcurrent);
        _minInterval = minIntervalPerKey ?? MinIntervalPerKey;
        if (_minInterval < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(minIntervalPerKey));
        _retryPolicy = retryPolicy ?? ProbeRetryPolicy.Default;
        if (_retryPolicy.MaxAttempts < 1) throw new ArgumentOutOfRangeException(nameof(retryPolicy));
    }

    /// <summary>The process-wide scheduler used by every probe surface.</summary>
    public static ProbeScheduler Shared { get; } = new();

    /// <summary>The retry policy in force (exposed so a report can state what it measured).</summary>
    public ProbeRetryPolicy RetryPolicy => _retryPolicy;

    /// <summary>Per-probe counters and the perf window rendered in the shared contract shape.</summary>
    public ProbeMetrics Metrics { get; } = new();

    /// <summary>Timestamped evidence with a TTL; a hit is reported as <see cref="ProbeDispatch.CacheHit"/>.</summary>
    public ProbeEvidenceCache Evidence { get; } = new();

    /// <summary>
    /// Reuse window for evidence.  Zero switches the cache off (every call measures).
    /// The window is also the idempotency-key window, so a hit can never cross a window
    /// boundary and stale evidence cannot be dressed up as the current sample.
    /// </summary>
    public TimeSpan EvidenceTtl
    {
        get => Evidence.Ttl;
        set => Evidence.Ttl = value;
    }

    /// <summary>Requests that were started by this process.</summary>
    public long FreshRuns => Interlocked.Read(ref _fresh);

    /// <summary>Calls served by a request that was already in flight.</summary>
    public long SharedRuns => Interlocked.Read(ref _shared);

    /// <summary>Number of keys with a request currently in flight.</summary>
    public int InFlightCount
    {
        get { lock (_gate) return _flights.Count; }
    }

    public async Task<ProbeResult> RunAsync(ProbeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var now = DateTimeOffset.Now;
        var cacheWindow = EvidenceTtl;
        if (cacheWindow > TimeSpan.Zero)
        {
            var idempotencyKey = request.IdempotencyKey(cacheWindow, now);
            if (Evidence.TryGet(idempotencyKey, now, out var cached, out var expired))
            {
                Metrics.CountCacheHit();
                return cached with { Dispatch = ProbeDispatch.CacheHit };
            }
            if (expired) Metrics.CountCacheExpired();
        }

        Flight flight;
        var started = false;
        lock (_gate)
        {
            if (_flights.TryGetValue(request.Key, out var existing))
            {
                flight = existing;
                Interlocked.Increment(ref _shared);
            }
            else
            {
                flight = new Flight();
                // Task.Run defers the body to the thread pool, so no caller code runs under _gate.
                flight.Start(() => ExecuteAsync(request, flight.Token));
                _flights.Add(request.Key, flight);
                Interlocked.Increment(ref _fresh);
                started = true;
            }
            flight.Waiters++;
        }

        if (started)
        {
            _ = flight.Completion.ContinueWith(_ =>
            {
                lock (_gate)
                {
                    if (_flights.TryGetValue(request.Key, out var current) && ReferenceEquals(current, flight))
                        _flights.Remove(request.Key);
                }
            }, TaskScheduler.Default);
        }

        try
        {
            var result = await flight.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
            return started ? result : result with { Dispatch = ProbeDispatch.SharedInFlight };
        }
        finally
        {
            var lastWaiterLeft = false;
            lock (_gate)
            {
                flight.Waiters--;
                if (flight.Waiters <= 0 && !flight.Completion.IsCompleted) lastWaiterLeft = true;
            }
            if (lastWaiterLeft) flight.Cancel();
        }
    }

    public void Dispose() => _concurrency.Dispose();

    private async Task<ProbeResult> ExecuteAsync(ProbeRequest request, CancellationToken cancellationToken)
    {
        await _concurrency.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RespectIntervalAsync(request.Key, cancellationToken).ConfigureAwait(false);

            var attempts = 0;
            ProbeResponse probe;
            while (true)
            {
                attempts++;
                probe = await ProbeHttp.SendAsync(request.Target, request.Deadline, request.Completion, cancellationToken)
                    .ConfigureAwait(false);
                if (probe.Received) break;
                if (attempts >= _retryPolicy.MaxAttempts) break;
                if (!ProbeRetryPolicy.IsRetryable(probe.ErrorKind)) break;
                await Task.Delay(_retryPolicy.DelayFor(attempts), cancellationToken).ConfigureAwait(false);
            }

            using (probe)
            {
                var result = await BuildAsync(request, probe, attempts, cancellationToken).ConfigureAwait(false);
                Metrics.Add(new ProbeSample(
                    result.Target,
                    result.Via,
                    result.Received,
                    result.StatusCode,
                    result.ElapsedMs,
                    result.ErrorKind,
                    result.Attempts,
                    result.FirstAttemptFailed,
                    result.FirstFailureKind,
                    HeadersOnly: request.Completion == HttpCompletionOption.ResponseHeadersRead,
                    result.SampledAt));
                var cacheWindow = EvidenceTtl;
                if (cacheWindow > TimeSpan.Zero && result.Received)
                    Evidence.Store(request.IdempotencyKey(cacheWindow, DateTimeOffset.Now), result, DateTimeOffset.Now);
                return result;
            }
        }
        finally
        {
            _concurrency.Release();
        }
    }

    private static async Task<ProbeResult> BuildAsync(ProbeRequest request, ProbeResponse probe, int attempts, CancellationToken cancellationToken)
    {
        string? body = null;
        string? bodyError = null;
        if (probe.Received && request.ReadBody is not null)
        {
            try
            {
                body = await request.ReadBody(probe.Message!).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                bodyError = ex.GetType().Name;
            }
        }

        return new ProbeResult(
            request.Target,
            request.Via,
            probe.Received,
            probe.StatusCode,
            probe.ElapsedMs,
            probe.ErrorKind,
            probe.ErrorTypeName,
            body,
            bodyError,
            Attempts: attempts,
            FirstAttemptFailed: attempts > 1,
            FirstFailureKind: attempts > 1 ? probe.ErrorKind : null,
            ProbeDispatch.Fresh,
            DateTimeOffset.Now);
    }

    private async Task RespectIntervalAsync(string key, CancellationToken cancellationToken)
    {
        if (_minInterval <= TimeSpan.Zero) return;
        TimeSpan wait;
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            var due = now;
            if (_nextStart.TryGetValue(key, out var reserved) && reserved > now) due = reserved;
            _nextStart[key] = due + _minInterval;
            wait = due - now;
        }
        if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
    }

    private sealed class Flight
    {
        private readonly CancellationTokenSource _cancel = new();
        private Task<ProbeResult> _task = null!;

        public int Waiters;
        public CancellationToken Token => _cancel.Token;
        public Task<ProbeResult> Completion => _task;

        public void Start(Func<Task<ProbeResult>> run) => _task = Task.Run(run);

        public void Cancel()
        {
            try { _cancel.Cancel(); } catch (ObjectDisposedException) { }
        }
    }
}
