using System.Text.Json.Serialization;

namespace ProxyDoctor;

/// <summary>
/// Nearest-rank latency statistics in milliseconds.
///
/// The percentile rule is deliberately the one <c>proxy_v4/tools/diag-contract.ps1</c>
/// already uses (<c>Get-DiagPercentileMs</c>): sort ascending, take
/// <c>index = min(n-1, floor(n * q))</c>.  Two implementations of one rule is a
/// divergence risk, so the rule is stated here once and both sides render the
/// same numbers for the same samples (verified by the harness parity check).
/// Stdev is the sample stdev (n-1), matching the existing perf-report cell.
/// </summary>
public sealed record LatencyStats(
    [property: JsonPropertyName("n")] int N,
    [property: JsonPropertyName("p50")] double? P50,
    [property: JsonPropertyName("p95")] double? P95,
    [property: JsonPropertyName("min")] double? Min,
    [property: JsonPropertyName("max")] double? Max,
    [property: JsonPropertyName("stdev")] double? Stdev,
    [property: JsonPropertyName("jitter")] double? Jitter)
{
    public static LatencyStats Empty { get; } = new(0, null, null, null, null, null, null);

    public static LatencyStats FromSamples(IEnumerable<double> milliseconds)
    {
        ArgumentNullException.ThrowIfNull(milliseconds);
        var values = milliseconds.Where(value => !double.IsNaN(value) && !double.IsInfinity(value)).ToArray();
        if (values.Length == 0) return Empty;
        Array.Sort(values);

        var p50 = NearestRank(values, 0.5);
        var p95 = NearestRank(values, 0.95);
        double? stdev = null;
        if (values.Length > 1)
        {
            var mean = values.Sum() / values.Length;
            var sum = values.Sum(value => (value - mean) * (value - mean));
            stdev = Math.Round(Math.Sqrt(sum / (values.Length - 1)), 0, MidpointRounding.AwayFromZero);
        }
        // Jitter is the same spread perf-report.ps1 already prints as spreadPct:
        // (p95 - p50) / p50.  It is kept next to stdev instead of replacing it,
        // because a p50/p95 spread and a distribution stdev answer different questions.
        double? jitter = null;
        if (p50 is { } median && p95 is { } upper && median > 0)
            jitter = Math.Round(100.0 * (upper - median) / median, 0, MidpointRounding.AwayFromZero);

        return new LatencyStats(
            values.Length,
            p50,
            p95,
            Math.Round(values[0], 0, MidpointRounding.AwayFromZero),
            Math.Round(values[^1], 0, MidpointRounding.AwayFromZero),
            stdev,
            jitter);
    }

    public static double NearestRank(IReadOnlyList<double> sorted, double quantile)
    {
        if (sorted.Count == 0) throw new ArgumentException("No samples.", nameof(sorted));
        var index = Math.Min(sorted.Count - 1, (int)Math.Floor(sorted.Count * quantile));
        return Math.Round(sorted[index], 0, MidpointRounding.AwayFromZero);
    }
}

/// <summary>
/// What a <see cref="PerfSummary"/> covers.  Without this, two numbers from
/// different probe populations look comparable when they are not.
/// </summary>
public sealed record PerfScope(
    [property: JsonPropertyName("channel")] string Channel,
    [property: JsonPropertyName("via")] string Via,
    [property: JsonPropertyName("targets")] IReadOnlyList<string> Targets,
    [property: JsonPropertyName("retryPolicy")] string RetryPolicy,
    [property: JsonPropertyName("segments")] string Segments);

/// <summary>
/// The perf block every CAB probe surface reports.  The wire names are the
/// contract (<c>proxy_v4/tools/diag-contract.ps1</c>, <c>perfFields</c>); the
/// property set must not be renamed without bumping the contract version.
///
/// Fields whose value is <c>null</c> were <b>not measured</b> by this runtime:
/// the C# HttpClient probe cannot see DNS/connect/TLS segmentation, so it reports
/// those as null instead of estimating them.  A null is never a zero.
/// </summary>
public sealed record PerfSummary
{
    [JsonPropertyName("samples")] public int Samples { get; init; }
    [JsonPropertyName("success")] public int Success { get; init; }
    [JsonPropertyName("failure")] public int Failure { get; init; }

    /// <summary>Failures among first attempts, in percent.  Retries never enter this number.</summary>
    [JsonPropertyName("firstFailureRate")] public double? FirstFailureRate { get; init; }

    /// <summary>Successes among the retries that were actually attempted, in percent.  Null when nothing was retried.</summary>
    [JsonPropertyName("retrySuccessRate")] public double? RetrySuccessRate { get; init; }

    [JsonPropertyName("dns")] public LatencyStats Dns { get; init; } = LatencyStats.Empty;
    [JsonPropertyName("connect")] public LatencyStats Connect { get; init; } = LatencyStats.Empty;
    [JsonPropertyName("tls")] public LatencyStats Tls { get; init; } = LatencyStats.Empty;
    [JsonPropertyName("ttfb")] public LatencyStats Ttfb { get; init; } = LatencyStats.Empty;
    [JsonPropertyName("total")] public LatencyStats Total { get; init; } = LatencyStats.Empty;

    /// <summary>Median KB/s over the samples that carried a body big enough to be meaningful.</summary>
    [JsonPropertyName("throughputP50")] public double? ThroughputP50 { get; init; }

    /// <summary>Headline p95 of end-to-end latency in ms (same value as total.p95).</summary>
    [JsonPropertyName("p95")] public double? P95 => Total.P95;

    /// <summary>Headline spread of end-to-end latency (same value as total.jitter).</summary>
    [JsonPropertyName("jitter")] public double? Jitter => Total.Jitter;

    /// <summary>Failure counts per <see cref="ProbeErrorKind"/>.  Insertion order is first-seen order.</summary>
    [JsonPropertyName("errorKinds")] public IReadOnlyDictionary<string, int> ErrorKinds { get; init; } =
        new Dictionary<string, int>(StringComparer.Ordinal);

    [JsonPropertyName("measuredAt")] public DateTimeOffset MeasuredAt { get; init; }
    [JsonPropertyName("scope")] public PerfScope? Scope { get; init; }

    // Additive accounting so the two rates above can be audited instead of trusted.
    [JsonPropertyName("retriedSamples")] public int RetriedSamples { get; init; }
    [JsonPropertyName("retrySuccess")] public int RetrySuccess { get; init; }
    [JsonPropertyName("cacheHits")] public int CacheHits { get; init; }
    [JsonPropertyName("cacheExpired")] public int CacheExpired { get; init; }
}
