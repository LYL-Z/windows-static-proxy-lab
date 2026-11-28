using System.Net.Sockets;
using System.Security.Authentication;

namespace ProxyDoctor;

/// <summary>
/// Why a probe did not produce a usable response.  The split exists so the report
/// can say "TLS handshake failed" instead of "request failed": a handshake failure
/// on a proxied path points at the tunnel/TLS layer, a timeout points at a stall,
/// and a closed connection points at a reset.  It is a classification of the
/// observed exception only; it never invents a cause that was not thrown.
/// </summary>
public enum ProbeErrorKind
{
    /// <summary>The request failed for a reason this classifier cannot name.</summary>
    Unknown,

    /// <summary>TLS handshake did not complete (or the certificate path failed).</summary>
    TlsHandshake,

    /// <summary>The connection was refused, reset or closed before a response arrived.</summary>
    ConnectionClosed,

    /// <summary>The probe's own deadline elapsed (or the client reported a timeout).</summary>
    Timeout,

    /// <summary>The HTTP proxy refused, rejected or could not establish the tunnel.</summary>
    ProxyTunnel,

    /// <summary>A connection and TLS happened, but the peer answered with an unusable response.</summary>
    RemoteAnomaly,

    /// <summary>The target name did not resolve.</summary>
    NameResolution
}

public static class ProbeClassifier
{
    /// <summary>
    /// Classifies the exception a probe caught.  <paramref name="timedOut"/> says the
    /// probe's own deadline token fired, which wins over the generic cancel mapping.
    /// </summary>
    public static ProbeErrorKind Classify(Exception? error, bool timedOut = false)
    {
        if (timedOut) return ProbeErrorKind.Timeout;
        if (error is null) return ProbeErrorKind.Unknown;

        Exception? current = error;
        for (var depth = 0; current is not null && depth < 8; depth++)
        {
            switch (current)
            {
                case HttpRequestException http:
                    switch (http.HttpRequestError)
                    {
                        case HttpRequestError.ProxyTunnelError:
                        case HttpRequestError.UserAuthenticationError:
                            return ProbeErrorKind.ProxyTunnel;
                        case HttpRequestError.SecureConnectionError:
                            return ProbeErrorKind.TlsHandshake;
                        case HttpRequestError.ConnectionError:
                            return ProbeErrorKind.ConnectionClosed;
                        case HttpRequestError.NameResolutionError:
                            return ProbeErrorKind.NameResolution;
                        case HttpRequestError.HttpProtocolError:
                        case HttpRequestError.InvalidResponse:
                        case HttpRequestError.ResponseEnded:
                        case HttpRequestError.VersionNegotiationError:
                        case HttpRequestError.ExtendedConnectNotSupported:
                        case HttpRequestError.ConfigurationLimitExceeded:
                            return ProbeErrorKind.RemoteAnomaly;
                    }
                    break;
                case TaskCanceledException:
                case OperationCanceledException:
                    // HttpClient.Timeout surfaces as TaskCanceledException whose
                    // inner exception is a TimeoutException.
                    if (current.InnerException is TimeoutException) return ProbeErrorKind.Timeout;
                    break;
                case AuthenticationException:
                    return ProbeErrorKind.TlsHandshake;
                case SocketException socket:
                    switch (socket.SocketErrorCode)
                    {
                        case SocketError.TimedOut:
                            return ProbeErrorKind.Timeout;
                        case SocketError.ConnectionReset:
                        case SocketError.ConnectionAborted:
                        case SocketError.ConnectionRefused:
                        case SocketError.Shutdown:
                        case SocketError.NetworkReset:
                            return ProbeErrorKind.ConnectionClosed;
                        case SocketError.HostNotFound:
                        case SocketError.NoData:
                        case SocketError.TryAgain:
                            return ProbeErrorKind.NameResolution;
                    }
                    break;
                case TimeoutException:
                    return ProbeErrorKind.Timeout;
                case IOException:
                    return ProbeErrorKind.ConnectionClosed;
            }
            current = current.InnerException;
        }
        return ProbeErrorKind.Unknown;
    }

    /// <summary>One short English label per kind, used in evidence text and JSON.</summary>
    public static string Label(ProbeErrorKind kind) => kind switch
    {
        ProbeErrorKind.TlsHandshake => "TLS handshake failed",
        ProbeErrorKind.ConnectionClosed => "connection closed",
        ProbeErrorKind.Timeout => "timeout",
        ProbeErrorKind.ProxyTunnel => "proxy tunnel anomaly",
        ProbeErrorKind.RemoteAnomaly => "remote anomaly",
        ProbeErrorKind.NameResolution => "name resolution failed",
        _ => "unclassified failure"
    };
}
