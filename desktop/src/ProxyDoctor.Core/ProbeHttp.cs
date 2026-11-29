using System.Diagnostics;

namespace ProxyDoctor;

/// <summary>
/// Per-probe deadlines.  They replace "whatever HttpClient.Timeout was set to when the
/// client happened to be constructed", so every probe has one explicit upper bound and
/// the bound belongs to the call site, not to a shared connection pool.
///
/// The values keep the deadlines the probes already had before the client was pooled
/// (12 s for the HTTPS probe, 8 s for the status and DoH endpoints); they are not
/// loosened, because a longer deadline makes a stall look like a slow success.
/// </summary>
public sealed record ProbeDeadlines
{
    public TimeSpan Https { get; init; } = TimeSpan.FromSeconds(12);
    public TimeSpan Status { get; init; } = TimeSpan.FromSeconds(8);
    public TimeSpan Doh { get; init; } = TimeSpan.FromSeconds(8);

    public static ProbeDeadlines Default { get; } = new();
}

/// <summary>
/// The outcome of one HTTP probe: either a response, or an exception classified by
/// <see cref="ProbeErrorKind"/>, plus whether the probe's own deadline fired.
/// The caller owns and must dispose the response.
/// </summary>
public sealed class ProbeResponse : IDisposable
{
    private ProbeResponse(HttpResponseMessage? message, Exception? error, ProbeErrorKind? kind, bool timedOut, long elapsedMs)
    {
        Message = message;
        Error = error;
        ErrorKind = kind;
        TimedOut = timedOut;
        ElapsedMs = elapsedMs;
    }

    public HttpResponseMessage? Message { get; }
    public Exception? Error { get; }
    public ProbeErrorKind? ErrorKind { get; }
    public bool TimedOut { get; }
    public long ElapsedMs { get; }

    /// <summary>True when an HTTP response arrived (the status code still has to be judged by the caller).</summary>
    public bool Received => Message is not null;

    public int? StatusCode => Message is null ? null : (int)Message.StatusCode;

    /// <summary>The exception type name, i.e. exactly what the evidence text reported before.</summary>
    public string? ErrorTypeName => Error?.GetType().Name;

    public static ProbeResponse FromResponse(HttpResponseMessage message, long elapsedMs) =>
        new(message, null, null, false, elapsedMs);

    public static ProbeResponse FromError(Exception error, ProbeErrorKind kind, bool timedOut, long elapsedMs) =>
        new(null, error, kind, timedOut, elapsedMs);

    public void Dispose() => Message?.Dispose();
}

public static class ProbeHttp
{
    /// <summary>
    /// Sends one GET under <paramref name="deadline"/> and classifies the failure if it fails.
    ///
    /// Cancellation and timeout are deliberately different outcomes: a caller cancellation
    /// (monitor stopped, window closed) rethrows <see cref="OperationCanceledException"/>
    /// so it is never recorded as a probe failure, while the probe's own deadline produces
    /// a <see cref="ProbeErrorKind.Timeout"/> failure result.
    /// </summary>
    public static async Task<ProbeResponse> SendAsync(
        string url,
        TimeSpan deadline,
        HttpCompletionOption completion,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        if (deadline <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(deadline), "A probe needs a positive deadline.");

        var client = ProbeTransport.Shared.Client;
        var watch = Stopwatch.StartNew();
        using var limit = new CancellationTokenSource(deadline);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            var message = await client.GetAsync(url, completion, linked.Token).ConfigureAwait(false);
            return ProbeResponse.FromResponse(message, watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
        {
            var timedOut = limit.IsCancellationRequested;
            return ProbeResponse.FromError(ex, ProbeClassifier.Classify(ex, timedOut), timedOut, watch.ElapsedMilliseconds);
        }
    }
}
