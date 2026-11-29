using System.Net;

namespace ProxyDoctor;

/// <summary>
/// One HTTP client for the whole process, instead of one per probe.
///
/// Why: every <c>new HttpClient(...)</c> owns a fresh connection pool, so each probe
/// paid a new TCP connect and a new TLS handshake through a chain where one handshake
/// costs 1.5-4.7 s on this machine (docs/perf/BASELINE.md §3).  A shared handler
/// keeps the connection for the next probe of the same origin.
///
/// Two properties are load-bearing:
///
/// 1. <see cref="RefreshForProxyState"/> compares the proxy selection stamp and
///    retires the whole pool when it changes.  Pooled connections are bound to the
///    old proxy endpoint; after the user or a client switches the proxy they are
///    dead sockets, and reusing them would turn a working path into a false failure.
/// 2. <see cref="PooledConnectionLifetime"/> bounds staleness even when no state
///    change is observed, so a half-closed connection cannot live forever in the pool.
///
/// The proxy source stays <see cref="HttpClient.DefaultProxy"/>, i.e. exactly what the
/// per-probe clients used before: this class does not change which proxy is used, only
/// when the pool beneath it is discarded.
///
/// A retired client is disposed after <see cref="StaleClientGrace"/> so a request that
/// is still in flight on it is never cancelled by the discard itself.
/// </summary>
public sealed class ProbeTransport : IDisposable
{
    /// <summary>Upper bound on how long a pooled connection may be reused, even without a state change.</summary>
    public static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(2);

    /// <summary>Idle connections older than this are closed instead of kept.</summary>
    public static readonly TimeSpan PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A client retired by a proxy-state change is disposed only after this grace period.</summary>
    public static readonly TimeSpan StaleClientGrace = TimeSpan.FromMinutes(1);

    private readonly Func<string> _proxyStamp;
    private readonly object _gate = new();
    private readonly List<Retired> _retired = [];
    private HttpClient _client;
    private string _stamp;
    private int _generation;
    private long _discards;
    private bool _disposed;

    public ProbeTransport(Func<string> proxyStamp)
    {
        _proxyStamp = proxyStamp ?? throw new ArgumentNullException(nameof(proxyStamp));
        _stamp = proxyStamp();
        _client = CreateClient();
    }

    /// <summary>The process-wide probe transport.  Monitors and on-demand checks share it.</summary>
    public static ProbeTransport Shared { get; } = new(NetworkReader.LiveProxyStamp);

    /// <summary>The client to send on.  Always read it immediately before a request: a state change swaps it.</summary>
    public HttpClient Client
    {
        get { lock (_gate) return _disposed ? throw new ObjectDisposedException(nameof(ProbeTransport)) : _client; }
    }

    /// <summary>Increments every time the pool is discarded, so evidence can say which pool served a request.</summary>
    public int Generation
    {
        get { lock (_gate) return _generation; }
    }

    /// <summary>Number of pool discards since start (state changes plus explicit calls).</summary>
    public long Discards => Interlocked.Read(ref _discards);

    /// <summary>
    /// Reads the current proxy selection and discards the pool when it differs from the
    /// one the live client was created under.  Returns true when a discard happened.
    /// Call once per probe round, before the round's first request.
    /// </summary>
    public bool RefreshForProxyState() => Refresh(_proxyStamp(), "proxy selection changed");

    /// <summary>
    /// Discards the pool unconditionally.  Callers use it after an action that is known
    /// to invalidate established connections (for example a client restart) even when the
    /// proxy selection string did not change.
    /// </summary>
    public bool DiscardPool(string reason) => Refresh(stamp: null, reason);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _client.Dispose();
            foreach (var retired in _retired) retired.Client.Dispose();
            _retired.Clear();
        }
    }

    private bool Refresh(string? stamp, string reason)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (stamp is not null && string.Equals(stamp, _stamp, StringComparison.Ordinal))
            {
                DisposeGraceExpired(DateTimeOffset.Now);
                return false;
            }

            _retired.Add(new Retired(_client, DateTimeOffset.Now, reason));
            _client = CreateClient();
            if (stamp is not null) _stamp = stamp;
            _generation++;
            Interlocked.Increment(ref _discards);
            DisposeGraceExpired(DateTimeOffset.Now);
            return true;
        }
    }

    private void DisposeGraceExpired(DateTimeOffset now)
    {
        for (var i = _retired.Count - 1; i >= 0; i--)
        {
            if (now - _retired[i].RetiredAt < StaleClientGrace) continue;
            _retired[i].Client.Dispose();
            _retired.RemoveAt(i);
        }
    }

    private static HttpClient CreateClient() => new(CreateHandler(), disposeHandler: true)
    {
        // Backstop only: probe-level deadlines are applied per request, so this value
        // must never be the thing that decides whether a probe timed out.
        Timeout = TimeSpan.FromSeconds(30)
    };

    private static SocketsHttpHandler CreateHandler() => new()
    {
        // Same proxy source as the per-probe clients this replaces.
        UseProxy = true,
        Proxy = HttpClient.DefaultProxy,
        // A shared cookie jar would let one probe's Set-Cookie change the next probe's
        // request.  The old per-probe clients had an empty jar every time; keep that.
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.None,
        PooledConnectionLifetime = PooledConnectionLifetime,
        PooledConnectionIdleTimeout = PooledConnectionIdleTimeout,
        MaxConnectionsPerServer = 4,
        // The TCP connect phase (to the local proxy endpoint) is bounded on its own, so a
        // dead proxy port fails as a connect error instead of burning the whole probe deadline.
        ConnectTimeout = TimeSpan.FromSeconds(5)
    };

    private sealed record Retired(HttpClient Client, DateTimeOffset RetiredAt, string Reason);
}
