using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;

namespace SummerSync.Core.Tests.Net;

/// <summary>These use real sockets on the loopback interface, so they run in real time.</summary>
public class UdpTransportTests
{
    [Theory]
    [InlineData("", "27842")]
    [InlineData("10.0.0.2", "0")]
    [InlineData("10.0.0.2:65536", "27842")]
    [InlineData("192.168.1.001", "80")]
    [InlineData("1.2.3.256", "65535")]
    [InlineData("127.1", "27842")]
    [InlineData("0.0.0.0", "27842")]
    [InlineData("255.255.255.255", "27842")]
    [InlineData("127.0.0.1:22:55", "27842")]
    [InlineData("bad_host", "27842")]
    [InlineData("0x7f000001", "27842")]
    [InlineData("bad..host", "27842")]
    [InlineData("-bad.host", "27842")]
    [InlineData("bad-.host", "27842")]
    [InlineData("bad host", "27842")]
    [InlineData("[::1]", "27842")]
    [InlineData("::1", "27842")]
    [InlineData("example.com:notaport", "27842")]
    public void Browser_rejects_ambiguous_or_unusable_endpoints(string address, string port)
    {
        Assert.False(ServerAddress.TryParse(address, port, out _));
    }

    [Theory]
    [InlineData("localhost", "27842", "localhost", 27842)]
    [InlineData("example.com", "27016", "example.com", 27016)]
    [InlineData("EXAMPLE.com:27017", "1", "example.com", 27017)]
    [InlineData("my-server.example.com.", "27842", "my-server.example.com", 27842)]
    [InlineData("LAN-PC", "27842", "lan-pc", 27842)]
    public void Browser_accepts_domain_endpoints(string address, string port, string host, int expectedPort)
    {
        Assert.True(ServerAddress.TryParse(address, port, out var endpoint));
        Assert.False(endpoint.IsLiteral);
        Assert.Equal(host, endpoint.Host);
        Assert.Equal(expectedPort, endpoint.Port);
        Assert.Equal(endpoint, ServerAddress.TryParse(endpoint.ToString(), null, out var saved) ? saved : null);
    }

    [Fact]
    public void Localhost_resolves_to_ipv4_without_external_dns()
    {
        Assert.True(ServerAddress.TryParse("localhost:27842", null, out var endpoint));
        Assert.True(ServerAddress.TryResolveIPv4(endpoint, out var address, out string error), error);
        Assert.Equal(AddressFamily.InterNetwork, address.AddressFamily);
        Assert.Equal(127, address.GetAddressBytes()[0]);

        Assert.True(ServerAddress.TryParse("127.0.0.1:27842", null, out var literal));
        Assert.True(ServerAddress.TryResolveIPv4(literal, out address, out _));
        Assert.Equal(IPAddress.Loopback, address);
    }

    [Fact]
    public void A_domain_join_uses_the_resolved_ipv4_for_a_real_udp_session()
    {
        using var listener = new UdpTransport(IPAddress.Loopback, 0);
        using var socket = new UdpTransport(IPAddress.Loopback, 0);
        Assert.True(ServerAddress.TryParse("localhost", listener.LocalPort.ToString(), out var endpoint));
        Assert.False(endpoint.IsLiteral);
        Assert.True(ServerAddress.TryResolveIPv4(endpoint, out var address, out string error), error);

        var host = new NetworkManager(new Logger()) { ModVersion = "lake0500", GameVersion = "test" };
        var guest = new NetworkManager(new Logger()) { ModVersion = "lake0500", GameVersion = "test" };
        try
        {
            host.StartHost(listener, "udp", "Host");
            guest.StartClient(socket, "udp", UdpTransport.PeerId(address, endpoint.Port), "Guest");
            var watch = Stopwatch.StartNew();
            Assert.True(WaitFor(() =>
            {
                host.Update(watch.Elapsed.TotalSeconds);
                guest.Update(watch.Elapsed.TotalSeconds);
                return guest.Session.State == SessionState.Connected && host.Session.Players.Count == 2;
            }));
        }
        finally
        {
            guest.Stop();
            host.Stop();
        }
    }

    [Fact]
    public void Browser_joins_the_port_in_a_pasted_address_and_can_reuse_a_saved_entry()
    {
        using var listener = new UdpTransport(IPAddress.Loopback, 0);
        using var socket = new UdpTransport(IPAddress.Loopback, 0);
        Assert.True(ServerAddress.TryParse("127.0.0.1", listener.LocalPort.ToString(), out var separate));
        Assert.True(ServerAddress.TryParse($" 127.0.0.1:{listener.LocalPort} ", "1", out var pasted));
        Assert.True(ServerAddress.TryParse(pasted.ToString(), null, out var saved));
        Assert.Equal(separate, saved);
        var host = new NetworkManager(new Logger()) { ModVersion = "lake0300", GameVersion = "test" };
        var guest = new NetworkManager(new Logger()) { ModVersion = "lake0300", GameVersion = "test" };
        try
        {
            host.StartHost(listener, "udp", "Host");
            guest.StartClient(socket, "udp", UdpTransport.PeerId(saved.Literal, saved.Port), "Guest");
            var watch = Stopwatch.StartNew();
            Assert.True(WaitFor(() =>
            {
                host.Update(watch.Elapsed.TotalSeconds);
                guest.Update(watch.Elapsed.TotalSeconds);
                return guest.Session.State == SessionState.Connected && host.Session.Players.Count == 2;
            }));
        }
        finally
        {
            guest.Stop();
            host.Stop();
        }
    }

    private static bool WaitFor(Func<bool> condition, int timeoutMs = 3000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(1);
        }

        return condition();
    }

    [Fact]
    public void Peer_ids_encode_address_and_port()
    {
        ulong id = UdpTransport.PeerId(IPAddress.Parse("192.168.1.20"), 27016);

        IPEndPoint endpoint = UdpTransport.EndPointOf(id);
        Assert.Equal("192.168.1.20", endpoint.Address.ToString());
        Assert.Equal(27016, endpoint.Port);
        Assert.NotEqual(id, UdpTransport.PeerId(IPAddress.Parse("192.168.1.20"), 27017));
        Assert.Throws<ArgumentException>(() => UdpTransport.PeerId(IPAddress.IPv6Loopback, 1));
    }

    [Fact]
    public void Two_sockets_exchange_datagrams_on_loopback()
    {
        using var a = new UdpTransport(IPAddress.Loopback, 0);
        using var b = new UdpTransport(IPAddress.Loopback, 0);
        var buffer = new byte[a.MaxDatagramSize];
        int count = 0;
        ulong from = 0;

        a.Send(UdpTransport.PeerId(IPAddress.Loopback, b.LocalPort), [1, 2, 3], 3);

        Assert.True(WaitFor(() => b.Receive(buffer, out count, out from)));
        Assert.Equal(3, count);
        Assert.Equal(new byte[] { 1, 2, 3 }, buffer.Take(3));
        Assert.Equal(UdpTransport.PeerId(IPAddress.Loopback, a.LocalPort), from);
        Assert.False(b.Receive(buffer, out _, out _));
    }

    [Fact]
    public void Sending_to_a_closed_port_does_not_break_the_socket()
    {
        using var a = new UdpTransport(IPAddress.Loopback, 0);
        using var b = new UdpTransport(IPAddress.Loopback, 0);
        var buffer = new byte[a.MaxDatagramSize];
        int closedPort;
        using (var temporary = new UdpTransport(IPAddress.Loopback, 0))
        {
            closedPort = temporary.LocalPort;
        }

        // Windows reports this as a "connection reset" on a later receive.
        a.Send(UdpTransport.PeerId(IPAddress.Loopback, closedPort), [9], 1);
        Thread.Sleep(50);
        b.Send(UdpTransport.PeerId(IPAddress.Loopback, a.LocalPort), [7], 1);

        int count = 0;
        Assert.True(WaitFor(() => a.Receive(buffer, out count, out _)));
        Assert.Equal((1, (byte)7), (count, buffer[0]));
    }

    [Fact]
    public void A_whole_session_runs_over_real_sockets()
    {
        using var hostSocket = new UdpTransport(IPAddress.Loopback, 0);
        using var clientSocket = new UdpTransport(IPAddress.Loopback, 0);
        SessionConfig Config() => new() { ModVersion = "0.1.0", GameVersion = "test" };
        var host = new NetSession(hostSocket, Config(), new Logger());
        var client = new NetSession(clientSocket, Config(), new Logger());
        var received = new List<byte>();
        host.MessageReceived += (_, data, _) => received.Add(data[1]);
        var watch = Stopwatch.StartNew();
        void Step()
        {
            host.Update(watch.Elapsed.TotalSeconds);
            client.Update(watch.Elapsed.TotalSeconds);
        }

        host.StartHost("Host");
        client.Connect(UdpTransport.PeerId(IPAddress.Loopback, hostSocket.LocalPort), "Client");

        Assert.True(WaitFor(() => { Step(); return client.State == SessionState.Connected && client.Players.Count == 2; }));
        client.Send(Protocol.HostPlayerId, [Protocol.FirstUserMessage, 42], 0, 2, reliable: true);
        Assert.True(WaitFor(() => { Step(); return received.Count == 1; }));

        Assert.Equal(42, received[0]);
        Assert.Equal(2, host.Players.Count);
        Assert.True(WaitFor(() => { Step(); return client.IsClockSynced; }));
        Assert.InRange(client.SessionTime - host.SessionTime, -0.05, 0.05);
    }
}
