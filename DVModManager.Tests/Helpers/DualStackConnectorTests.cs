using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DVModManager.Helpers;
using Xunit;

namespace DVModManager.Tests.Helpers;

public class DualStackConnectorTests
{
    private static readonly IPAddress V6A = IPAddress.Parse("2001:db8::1");
    private static readonly IPAddress V6B = IPAddress.Parse("2001:db8::2");
    private static readonly IPAddress V4A = IPAddress.Parse("192.0.2.1");
    private static readonly IPAddress V4B = IPAddress.Parse("192.0.2.2");

    [Fact]
    public void Interleave_AlternatesTheFamilies_StartingWithTheFirstListed()
    {
        Assert.Equal([V6A, V4A, V6B, V4B], DualStackConnector.Interleave([V6A, V6B, V4A, V4B]));
        Assert.Equal([V4A, V6A, V4B], DualStackConnector.Interleave([V4A, V4B, V6A]));
        Assert.Empty(DualStackConnector.Interleave([]));
    }

    [Fact]
    public async Task ConnectFirst_FallsBackToIPv4_WhenTheIPv6AddressGoesNowhere()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var stopwatch = Stopwatch.StartNew();

        // 2001:db8::/32 is reserved for documentation: the attempt hangs or fails, but never connects
        using var socket = await DualStackConnector.ConnectFirstAsync(
            [V6A, IPAddress.Loopback], port, TimeSpan.FromMilliseconds(100), CancellationToken.None);

        Assert.True(socket.Connected);
        Assert.Equal(IPAddress.Loopback, ((IPEndPoint)socket.RemoteEndPoint!).Address);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task ConnectFirst_WhenNothingConnects_ThrowsTheLastError()
    {
        // Port 1 on loopback is closed, so both attempts are refused at once
        await Assert.ThrowsAnyAsync<SocketException>(() => DualStackConnector.ConnectFirstAsync(
            [IPAddress.Loopback, IPAddress.Loopback], 1, TimeSpan.FromMilliseconds(100), CancellationToken.None));
    }
}
