using SummerSync.Core.World;

namespace SummerSync.Core.Tests.World;

public class MafiaWireTests
{
    [Fact]
    public void Clear_and_traffic_messages_keep_the_original_three_number_shape()
    {
        Assert.Equal(TallyWire.MaxValues, MafiaWire.SpawnLength);
        Assert.True(MafiaWire.Key.Length <= TallyWire.MaxNameBytes);

        Assert.True(MafiaWire.TryUnpack(MafiaWire.PackClear(), out MafiaStart clear));
        Assert.Equal(MafiaWire.KindClear, clear.Kind);

        int[] packed = MafiaWire.PackTraffic(5, 2, 123.456);
        Assert.Equal(new[] { 5, 2, 123456 }, packed);
        Assert.True(MafiaWire.TryUnpack(packed, out MafiaStart traffic));
        Assert.Equal(MafiaWire.KindTraffic, traffic.Kind);
        Assert.Equal(5, traffic.TrafficCar);
        Assert.Equal(2, traffic.Target);
        Assert.Equal(123.456, traffic.StartSeconds, 6);
    }

    [Fact]
    public void Traffic_messages_with_out_of_range_numbers_are_rejected()
    {
        Assert.False(MafiaWire.TryUnpack(new[] { 32, 0, 0 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -2, 0, 0 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { 1, 300, 0 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { 1, 0, -1 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { 1, 0 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { 1, 0, 0, 0 }, out _));
        Assert.False(MafiaWire.TryUnpack(null, out _));
    }

    [Fact]
    public void Route_message_round_trips_and_validates_its_fields()
    {
        int[] packed = MafiaWire.PackRoute(MafiaDriveBy.HighwayRouteId, 123, -1, -1.8f, 16f, 7, 100.5);
        Assert.Equal(8, packed.Length);
        Assert.Equal(new[] { -2, 7, 100500, 2, 123, -1, -180, 1600 }, packed);

        Assert.True(MafiaWire.TryUnpack(packed, out MafiaStart start));
        Assert.Equal(MafiaWire.KindRoute, start.Kind);
        Assert.Equal(MafiaDriveBy.HighwayRouteId, start.RouteId);
        Assert.Equal(123, start.StartIndex);
        Assert.Equal(-1, start.Direction);
        Assert.Equal(-1.8f, start.LaneOffset, 4);
        Assert.Equal(16f, start.Speed, 4);
        Assert.Equal(7, start.Target);
        Assert.Equal(100.5, start.StartSeconds, 6);

        Assert.False(MafiaWire.TryUnpack(new[] { -2, 7, 100500, 9, 123, 1, 0, 1600 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -2, 7, 100500, 2, -1, 1, 0, 1600 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -2, 7, 100500, 2, 123, 0, 0, 1600 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -2, 7, 100500, 2, 123, 2, 0, 1600 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -2, 7, 100500, 2, 123, 1, 501, 1600 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -2, 7, 100500, 2, 123, 1, 0, 99 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -2, 7, 100500, 2, 123, 1, 0, 5001 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -2, 300, 100500, 2, 123, 1, 0, 1600 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -2, 7, -1, 2, 123, 1, 0, 1600 }, out _));
    }

    [Fact]
    public void Off_road_spawn_messages_are_not_accepted()
    {
        Assert.False(MafiaWire.TryUnpack(new[] { -3, 3, 1000, 1234, -567, 98765, 12345, 1600 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -4, 3, 1000, 0, 0, 1, 0, 1600 }, out _));
        Assert.False(MafiaWire.TryUnpack(new[] { -2, 3, 1000, 0, 0, 1, 0 }, out _));
    }
}
