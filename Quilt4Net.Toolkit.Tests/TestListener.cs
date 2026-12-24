using System.Net;
using System.Net.Sockets;

namespace Quilt4Net.Toolkit.Tests;

/// <summary>
/// Local HTTP servers for tests. Asking the system for a free port and listening on it afterwards leaves a
/// gap in which another test, or an outgoing connection, can take the port. Here the listener itself claims
/// it, and the next port is tried when that fails.
/// </summary>
internal static class TestListener
{
    // Below what Linux (32768) and Windows (49152) hand out to outgoing connections.
    private const int FirstPort = 20000;
    private const int PortCount = 12000;
    private const int MaxAttempts = 100;

    private static int _last = Random.Shared.Next(PortCount);

    /// <summary>Starts a listener on a port of its own.</summary>
    internal static HttpListener Start(out string prefix)
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            prefix = $"http://127.0.0.1:{NextPort()}/";
            var listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            try
            {
                listener.Start();
                return listener;
            }
            catch (HttpListenerException)
            {
                listener.Close();
            }
        }

        throw new InvalidOperationException($"No port to listen on after {MaxAttempts} attempts.");
    }

    /// <summary>A port that nothing listens on, for a server that cannot be reached.</summary>
    internal static int UnusedPort()
    {
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var port = NextPort();
            try
            {
                using var probe = new TcpListener(IPAddress.Loopback, port);
                probe.Start();
                return port;
            }
            catch (SocketException)
            {
                // Taken, so try the next one.
            }
        }

        throw new InvalidOperationException($"No unused port after {MaxAttempts} attempts.");
    }

    private static int NextPort() => FirstPort + (int)((uint)Interlocked.Increment(ref _last) % PortCount);
}
