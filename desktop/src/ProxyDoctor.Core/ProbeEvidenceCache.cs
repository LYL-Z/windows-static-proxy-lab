namespace ProxyDoctor;

/// <summary>
/// Evidence cache with an explicit timestamp and TTL.
///
/// The rule this type exists to enforce: cached evidence never pretends to be new.
/// An entry keeps the time it was measured (<see cref="ProbeResult.SampledAt"/>), the
/// result handed out says <see cref="ProbeDispatch.CacheHit"/>, and an entry past its
/// TTL is never returned -- <see cref="TryGet"/> reports it as expired so the caller
/// must measure again instead of reporting the old value as a fresh sample.
///
/// Only evidence that actually received a response is stored.  A failure is never
/// cached: reusing a failure would extend an outage past its real end and hide a
/// recovery, which is the opposite of what a monitor is for.
///
/// The key is <see cref="ProbeRequest.IdempotencyKey"/> (target + path + window), so
/// "the same sample" means the same target on the same path inside the same window.
/// </summary>
public sealed class ProbeEvidenceCache
{
    /// <summary>
    /// Default reuse window.  Short on purpose: the monitor ticks are 20 s and 90 s apart,
    /// so this only collapses bursts of the same measurement (a user check next to a tick,
    /// the protocol channel next to the upstream channel) and never stretches a sample
    /// past one tick interval.
    /// </summary>
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private long _hits;
    private long _expired;

    public TimeSpan Ttl { get; set; } = DefaultTtl;

    public long Hits => Interlocked.Read(ref _hits);

    public long Expired => Interlocked.Read(ref _expired);

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>
    /// Returns true only for evidence that is still inside its TTL.  <paramref name="expired"/>
    /// says an entry existed but was too old, which is different from "never measured".
    /// </summary>
    public bool TryGet(string key, DateTimeOffset now, out ProbeResult evidence, out bool expired)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        evidence = null!;
        expired = false;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry)) return false;
            if (entry.ExpiresAt <= now)
            {
                _entries.Remove(key);
                expired = true;
                Interlocked.Increment(ref _expired);
                return false;
            }
            Interlocked.Increment(ref _hits);
            evidence = entry.Result;
            return true;
        }
    }

    /// <summary>
    /// Stores a received response under its window key.  Returns false (and stores nothing)
    /// for a failure or for a TTL of zero, i.e. when caching is switched off.
    /// </summary>
    public bool Store(string key, ProbeResult result, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(result);
        if (Ttl <= TimeSpan.Zero || !result.Received) return false;

        // Also drop entries of this key that have already expired, so the dictionary does
        // not grow without bound while a target keeps being sampled.
        lock (_gate)
        {
            _entries[key] = new Entry(result, now + Ttl);
            if (_entries.Count > 256)
            {
                foreach (var stale in _entries.Where(pair => pair.Value.ExpiresAt <= now).Select(pair => pair.Key).ToArray())
                    _entries.Remove(stale);
            }
        }
        return true;
    }

    public void Clear()
    {
        lock (_gate) _entries.Clear();
    }

    private sealed record Entry(ProbeResult Result, DateTimeOffset ExpiresAt);
}
