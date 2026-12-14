using SummerSync.Core.Net;
using SummerSync.Core.Tests.Net;
using SummerSync.Core.World;

namespace SummerSync.Core.Tests.World;

public class RadioDialTests
{
    private static readonly int[] Durations = { 30000, 180000, 300000 };

    [Fact]
    public void Muted_time_crosses_track_and_playlist_boundaries_without_updates()
    {
        using var dial = new RadioDial(Durations, null);
        dial.Select(2, 0, 120.25);
        Assert.NotEqual(0, dial.Playing(2, 151.25, true, out float after, out _));
        Assert.Equal(1f, after);
        Assert.Equal(0, dial.Playing(2, 638.25, true, out float looped, out _));
        Assert.Equal(8f, looped);
    }

    [Fact]
    public void Passenger_changes_one_car_and_late_joiner_catches_up_without_song_transfers()
    {
        var net = new SessionNet(new NetworkConditions { LatencyMs = 55, JitterMs = 10, LossPercent = 5 });
        RadioDial Connect(SessionNet.Node node)
        {
            var tally = new TallyReplication(node.Session, node.Logger);
            node.BeforeUpdate = tally.Update;
            return new RadioDial(Durations, tally);
        }
        using var host = Connect(net.Host);
        var guestNode = net.AddClient("Guest", 90);
        using var guest = Connect(guestNode);
        using var passenger = Connect(net.AddClient("Passenger", -2));
        net.Run(3);
        host.Select(6, 2, net.Host.Session.SessionTime);
        net.Run(1);
        guest.Select(9, 1, guestNode.Session.SessionTime);
        net.Run(2);
        var lateNode = net.AddClient("Late", 47);
        using var late = Connect(lateNode);
        net.Run(4);
        foreach (var dial in new[] { host, guest, passenger, late })
        {
            Assert.Equal(1, dial.Playing(9, lateNode.Session.SessionTime, true, out float position, out _));
            Assert.InRange(position, 5.8f, 6.2f);
            Assert.Equal(2, dial.Playing(6, lateNode.Session.SessionTime, true, out float other, out _));
            Assert.InRange(other, 6.8f, 7.2f);
        }
        Assert.Equal(-1, host.Playing(6, net.Now, false, out _, out _));
        guest.Force(0, guestNode.Session.SessionTime);
        net.Run(2);
        Assert.Equal(0, host.Playing(6, net.Now, false, out float forcedAt, out bool forced));
        Assert.True(forced);
        Assert.InRange(forcedAt, 1.8f, 2.2f);
        Assert.Equal(0, passenger.Playing(9, net.Now, true, out _, out _));
        net.Run(29);
        Assert.Equal(-1, host.Playing(6, net.Now, false, out _, out forced));
        Assert.False(forced);
        Assert.Equal(1, passenger.Playing(9, net.Now, true, out float resumed, out _));
        Assert.InRange(resumed, 36.8f, 37.3f);
        Assert.DoesNotContain(net.Host.Messages, m => m.Data[0] == SongWire.MessagePart);
    }

    [Fact]
    public void A_replacement_broadcast_expires_at_its_own_end_for_late_joiners()
    {
        var net = new SessionNet();
        var tally = new TallyReplication(net.Host.Session, net.Host.Logger);
        net.Host.BeforeUpdate = tally.Update;
        using var host = new RadioDial(Durations, tally);
        host.Force(2, 0);
        net.Run(3);
        host.Force(0, 3.125);
        var node = net.AddClient("Late");
        var client = new TallyReplication(node.Session, node.Logger);
        node.BeforeUpdate = client.Update;
        using var late = new RadioDial(Durations, client);
        net.Run(2);
        Assert.Equal(0, late.Playing(4, 5.125, false, out float offset, out bool forced));
        Assert.True(forced);
        Assert.Equal(2f, offset);
        Assert.Equal(-1, late.Playing(4, 33.125, false, out _, out forced));
        Assert.False(forced);
        Assert.Equal(-1, late.Playing(4, 543.125, false, out _, out _));
    }
}
