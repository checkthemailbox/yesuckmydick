using SummerSync.Core.World;

namespace SummerSync.Core.Tests.World;

public class MafiaDriveByTests
{
    private static RoadPoint[] Line(int count, float spacing)
    {
        var points = new RoadPoint[count];
        for (int i = 0; i < count; i++)
        {
            points[i] = new RoadPoint(0f, 0f, i * spacing);
        }

        return points;
    }

    [Fact]
    public void Only_road_routes_and_the_highway_are_used()
    {
        // The wire numbers stay stable, while spawning is limited to the roads and the highway.
        Assert.Equal("Highway", MafiaDriveBy.RouteNames[MafiaDriveBy.HighwayRouteId]);
        Assert.Equal(9, MafiaDriveBy.RouteNames.Length);
        Assert.Equal(new[] { 0, 1, 2, 3, 8 }, MafiaDriveBy.RoadRouteIds);
        Assert.Equal("HomeRoad", MafiaDriveBy.RouteNames[0]);
        Assert.Equal("DirtRoad", MafiaDriveBy.RouteNames[1]);
        Assert.Equal("Village", MafiaDriveBy.RouteNames[3]);
        Assert.Equal("BusRoute", MafiaDriveBy.RouteNames[8]);
        Assert.True(MafiaDriveBy.IsRoadRoute(MafiaDriveBy.HighwayRouteId));
        Assert.False(MafiaDriveBy.IsRoadRoute(4));
        Assert.False(MafiaDriveBy.IsRoadRoute(5));
        Assert.False(MafiaDriveBy.IsRoadRoute(7));
        Assert.False(MafiaDriveBy.IsRoadRoute(9));
        Assert.Equal(20f, MafiaDriveBy.MaxPassDistance, 3);
    }

    [Fact]
    public void Route_spawn_appears_behind_the_target_and_drives_past_it_off_center()
    {
        RoadPoint[] road = Line(10, 8f); // z = 0..72
        Assert.True(MafiaDriveBy.TryPickRouteSpawn(road, false, 0f, 30f, 22f, 40f, 20f, 48f, 0.5f, out MafiaRouteSpawn spawn));
        Assert.InRange(spawn.Distance, 22f, 40f);
        Assert.Equal(1, spawn.Direction);
        Assert.Equal(30f, spawn.Distance, 2);
        Assert.Equal(1.8f, spawn.LaneOffset, 3); // target is on the center line; roll 0.5 takes the right lane

        Assert.True(MafiaDriveBy.TrySampleRoute(road, false, spawn.StartIndex, spawn.Direction, spawn.LaneOffset, 16f, 0.0, 0.45f, out MafiaSpot start));
        Assert.Equal(1.8f, start.X, 3);
        Assert.Equal(0.45f, start.Y, 3);
        Assert.Equal(0f, start.Z, 3);
        Assert.Equal(0f, start.Yaw, 3);

        Assert.True(MafiaDriveBy.TrySampleRoute(road, false, spawn.StartIndex, spawn.Direction, spawn.LaneOffset, 16f, 1.0, 0.45f, out MafiaSpot later));
        Assert.Equal(1.8f, later.X, 3);
        Assert.Equal(16f, later.Z, 3);
        Assert.Equal(0f, later.Yaw, 3);
    }

    [Fact]
    public void Route_spawn_uses_the_lane_on_the_far_side_of_the_target()
    {
        RoadPoint[] road = Line(10, 8f);
        Assert.True(MafiaDriveBy.TryPickRouteSpawn(road, false, 2f, 30f, 22f, 40f, 20f, 48f, 0.5f, out MafiaRouteSpawn spawn));
        Assert.Equal(-1.8f, spawn.LaneOffset, 3);
        Assert.True(MafiaDriveBy.TryPickRouteSpawn(road, false, -2f, 30f, 22f, 40f, 20f, 48f, 0.5f, out MafiaRouteSpawn other));
        Assert.Equal(1.8f, other.LaneOffset, 3);
    }

    [Fact]
    public void Route_spawn_refuses_a_road_that_is_too_far_or_has_no_node_in_range()
    {
        RoadPoint[] road = Line(10, 8f);
        Assert.False(MafiaDriveBy.TryPickRouteSpawn(road, false, 30f, 30f, 22f, 40f, 20f, 48f, 0.5f, out _));
        Assert.False(MafiaDriveBy.TryPickRouteSpawn(road, false, 0f, 200f, 22f, 40f, 20f, 48f, 0.5f, out _));
        Assert.False(MafiaDriveBy.TryPickRouteSpawn(Array.Empty<RoadPoint>(), false, 0f, 0f, 22f, 40f, 20f, 48f, 0.5f, out _));
    }

    [Fact]
    public void Player_far_from_the_roadside_gets_no_spawn()
    {
        RoadPoint[] road = Line(10, 8f);
        // 21 m from the centre line is beyond the 20 m roadside limit.
        Assert.False(MafiaDriveBy.TryPickRouteSpawn(road, false, 21f, 30f, 22f, 40f, 20f, 48f, 0.5f, out _));
        // Just inside the limit still works.
        Assert.True(MafiaDriveBy.TryPickRouteSpawn(road, false, 19f, 30f, 22f, 40f, 20f, 48f, 0.5f, out _));
    }

    [Fact]
    public void Route_spawn_wraps_on_a_closed_loop_and_never_needs_the_whole_loop()
    {
        // A square loop with 10 m sides, counter-clockwise starting at the origin.
        var loop = new[]
        {
            new RoadPoint(0f, 0f, 0f), new RoadPoint(10f, 0f, 0f), new RoadPoint(10f, 0f, 10f), new RoadPoint(0f, 0f, 10f),
        };
        Assert.True(MafiaDriveBy.TryPickRouteSpawn(loop, true, 0f, 0f, 8f, 20f, 20f, 48f, 0.5f, out MafiaRouteSpawn spawn));
        Assert.InRange(spawn.Distance, 8f, 20f);

        // From the third corner (10, 0, 10) heading forwards along the loop: 10 m reaches the fourth corner (0, 0, 10).
        Assert.True(MafiaDriveBy.TrySampleRoute(loop, true, 2, 1, 0f, 10f, 0.0, 0f, out MafiaSpot corner));
        Assert.Equal(10f, corner.X, 3);
        Assert.Equal(10f, corner.Z, 3);
        Assert.Equal(270f, corner.Yaw, 3); // -X is 270 degrees

        Assert.True(MafiaDriveBy.TrySampleRoute(loop, true, 2, 1, 0f, 10f, 1.0, 0f, out MafiaSpot middle));
        Assert.Equal(0f, middle.X, 3);
        Assert.Equal(10f, middle.Z, 3);
        Assert.Equal(270f, middle.Yaw, 3);

        Assert.True(MafiaDriveBy.TrySampleRoute(loop, true, 2, 1, 0f, 10f, 2.0, 0f, out MafiaSpot wrapped));
        Assert.Equal(0f, wrapped.X, 3);
        Assert.Equal(0f, wrapped.Z, 3);
        Assert.Equal(180f, wrapped.Yaw, 3); // from (0,10) toward (0,0): -Z is 180 degrees

        Assert.True(MafiaDriveBy.TrySampleRoute(loop, true, 2, 1, 0f, 10f, 2.5, 0f, out MafiaSpot afterWrap));
        Assert.Equal(5f, afterWrap.X, 3);
        Assert.Equal(0f, afterWrap.Z, 3);
        Assert.Equal(90f, afterWrap.Yaw, 3); // from (0,0) toward (10,0): +X is 90 degrees
    }

    [Fact]
    public void Open_route_clamps_at_its_last_point()
    {
        RoadPoint[] road = Line(3, 8f); // z = 0, 8, 16
        Assert.True(MafiaDriveBy.TrySampleRoute(road, false, 0, 1, 0f, 16f, 10.0, 0f, out MafiaSpot end));
        Assert.Equal(0f, end.X, 3);
        Assert.Equal(16f, end.Z, 3);
        Assert.Equal(0f, end.Yaw, 3);
    }

    [Fact]
    public void Pulses_follow_the_three_second_schedule_and_stop_at_four()
    {
        Assert.Equal(0, MafiaDriveBy.PulsesDue(-1.0));
        Assert.Equal(0, MafiaDriveBy.PulsesDue(0.0));
        Assert.Equal(0, MafiaDriveBy.PulsesDue(0.249));
        Assert.Equal(1, MafiaDriveBy.PulsesDue(0.25));
        Assert.Equal(1, MafiaDriveBy.PulsesDue(0.949));
        Assert.Equal(2, MafiaDriveBy.PulsesDue(0.95));
        Assert.Equal(3, MafiaDriveBy.PulsesDue(1.65));
        Assert.Equal(4, MafiaDriveBy.PulsesDue(2.35));
        Assert.Equal(4, MafiaDriveBy.PulsesDue(2.99));
        Assert.Equal(4, MafiaDriveBy.PulsesDue(100.0));

        Assert.Equal(0.25, MafiaDriveBy.PulseBoundary(1), 9);
        Assert.Equal(0.95, MafiaDriveBy.PulseBoundary(2), 9);
        Assert.Equal(1.65, MafiaDriveBy.PulseBoundary(3), 9);
        Assert.Equal(2.35, MafiaDriveBy.PulseBoundary(4), 9);
        Assert.False(MafiaDriveBy.IsOver(2.999));
        Assert.True(MafiaDriveBy.IsOver(3.0));
    }

    [Fact]
    public void Cooldown_rolls_between_ninety_and_two_hundred_ten_seconds_after_the_event()
    {
        Assert.Equal(193.0, MafiaDriveBy.NextScan(100.0, 0f), 6);
        Assert.Equal(313.0, MafiaDriveBy.NextScan(100.0, 1f), 6);
        Assert.Equal(193.0, MafiaDriveBy.NextScan(100.0, -5f), 6);
        Assert.Equal(313.0, MafiaDriveBy.NextScan(100.0, 5f), 6);
    }

    [Fact]
    public void Yaw_wraps_between_zero_and_three_sixty()
    {
        Assert.Equal(270f, MafiaDriveBy.NormalizeYaw(-90f), 3);
        Assert.Equal(90f, MafiaDriveBy.NormalizeYaw(450f), 3);
        Assert.Equal(0f, MafiaDriveBy.NormalizeYaw(360f), 3);
    }
}
