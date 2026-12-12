using SummerSync.Core.Net;
using SummerSync.Core.Players;

namespace SummerSync.Core.Tests.Net;

public class DisplayNameTests
{
    [Fact]
    public void Rename_reaches_existing_avatars_and_new_arrivals_without_rejoining()
    {
        var net = new SessionNet(new NetworkConditions { LossPercent = 5, DuplicatePercent = 5, LatencyMs = 30 });
        var first = net.AddClient("First");
        var viewer = net.AddClient("Viewer");
        var figures = new PlayerReplication(viewer.Session, null);
        net.Run(2);
        var avatar = figures.Find(first.Session.LocalPlayerId);
        Assert.Equal("First", avatar.Name);
        int joins = 0;
        viewer.Session.PlayerJoined += _ => joins++;
        Assert.True(net.Host.Session.RequestName("Garage"));
        Assert.True(first.Session.RequestName("One"));
        net.Run(.4);
        Assert.True(first.Session.RequestName(" O'Neil "));
        net.Run(2);
        Assert.Equal(0, joins);
        Assert.Same(avatar, figures.Find(first.Session.LocalPlayerId));
        Assert.Equal("O'Neil", avatar.Name);
        Assert.Equal("Garage", figures.Find(Protocol.HostPlayerId).Name);
        var late = net.AddClient("Late");
        net.Run(2);
        foreach (var node in new[] {net.Host, first, viewer, late})
            Assert.Equal("O'Neil", node.Session.Players.Single(p => p.Id == first.Session.LocalPlayerId).Name);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("A\nB")]
    [InlineData("<color=red>")]
    [InlineData("1234567890123456789012345")]
    [InlineData("漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢漢")]
    public void Rejects_invalid_names(string text) => Assert.Empty(Protocol.DisplayName(text));
}
