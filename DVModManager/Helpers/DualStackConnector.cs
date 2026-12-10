using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace DVModManager.Helpers;

/// <summary>
/// Opens a TCP connection by racing a host's IPv6 and IPv4 addresses ("Happy Eyeballs", RFC 8305).
/// .NET tries the addresses one after the other, so on a machine with an IPv6 address but no
/// working IPv6 route the first attempt hangs until the OS gives up (about two minutes on Linux)
/// and the request times out before IPv4 is ever tried.
/// </summary>
public static class DualStackConnector
{
    /// <summary>How long an attempt gets before the next address is tried alongside it.</summary>
    public static readonly TimeSpan FallbackDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>For <see cref="SocketsHttpHandler.ConnectCallback"/>.</summary>
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endPoint = context.DnsEndPoint;
        var addresses = await Dns.GetHostAddressesAsync(endPoint.Host, ct).ConfigureAwait(false);
        var socket = await ConnectFirstAsync(addresses, endPoint.Port, FallbackDelay, ct).ConfigureAwait(false);
        return new NetworkStream(socket, ownsSocket: true);
    }

    /// <summary>
    /// Starts with the first address and adds the next one after <paramref name="fallbackDelay"/>,
    /// or at once when an attempt fails. The first connection wins; the others are dropped.
    /// </summary>
    internal static async Task<Socket> ConnectFirstAsync(IReadOnlyList<IPAddress> addresses, int port,
        TimeSpan fallbackDelay, CancellationToken ct)
    {
        var ordered = Interleave(addresses);
        if (ordered.Count == 0) throw new SocketException((int)SocketError.HostNotFound);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var attempts = new List<Task<Socket>>();
        var next = 0;
        Exception? lastError = null;
        try
        {
            attempts.Add(TryConnectAsync(ordered[next++], port, cts.Token));
            while (attempts.Count > 0)
            {
                var waitFor = new List<Task>(attempts);
                if (next < ordered.Count) waitFor.Add(Task.Delay(fallbackDelay, cts.Token));
                var done = await Task.WhenAny(waitFor).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                if (done is not Task<Socket> attempt)
                {
                    attempts.Add(TryConnectAsync(ordered[next++], port, cts.Token));
                    continue;
                }

                attempts.Remove(attempt);
                if (attempt.IsCompletedSuccessfully) return attempt.Result;

                lastError = attempt.Exception?.InnerException ?? lastError;
                if (next < ordered.Count) attempts.Add(TryConnectAsync(ordered[next++], port, cts.Token));
            }
        }
        finally
        {
            cts.Cancel();
            // An attempt still running may connect before it sees the cancellation
            foreach (var loser in attempts)
                _ = loser.ContinueWith(t => t.Result.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        }
        throw lastError ?? new SocketException((int)SocketError.HostUnreachable);
    }

    /// <summary>Alternates the address families, starting with the family DNS listed first.</summary>
    internal static List<IPAddress> Interleave(IReadOnlyList<IPAddress> addresses)
    {
        if (addresses.Count == 0) return [];
        var first = addresses.Where(a => a.AddressFamily == addresses[0].AddressFamily).ToList();
        var second = addresses.Where(a => a.AddressFamily != addresses[0].AddressFamily).ToList();
        var result = new List<IPAddress>(addresses.Count);
        for (var i = 0; i < Math.Max(first.Count, second.Count); i++)
        {
            if (i < first.Count) result.Add(first[i]);
            if (i < second.Count) result.Add(second[i]);
        }
        return result;
    }

    private static async Task<Socket> TryConnectAsync(IPAddress address, int port, CancellationToken ct)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), ct).ConfigureAwait(false);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
