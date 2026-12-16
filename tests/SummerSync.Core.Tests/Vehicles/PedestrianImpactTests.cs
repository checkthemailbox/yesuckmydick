using SummerSync.Core.Vehicles;

namespace SummerSync.Core.Tests.Vehicles;

public class PedestrianImpactTests
{
    [Theory]
    [InlineData(0.16f, 2, 0, 0, true, 9, 9, true)]
    [InlineData(0.5f, 2, 2, 2, true, 9, 9, true)]
    [InlineData(0.15f, 2, 2, 2, true, 9, 9, false)]
    [InlineData(3f, 2, 2, 2, true, 9, 9, false)]
    [InlineData(0.5f, 1, 2, 2, true, 9, 9, false)]
    [InlineData(0.5f, 2, 2, 0, true, 9, 9, false)]
    [InlineData(0.5f, 2, 2, 2, false, 9, 9, false)]
    [InlineData(0.5f, 2, 2, 2, true, 9, 8, false)]
    [InlineData(0.5f, 2, 2, 2, true, 0, 0, false)]
    public void Only_a_steadily_moving_vehicle_driven_by_its_owner_can_strike(
        float distance, int steps, byte owner, byte driver, bool driving, ushort vehicle, ushort parent, bool expected)
    {
        Assert.Equal(expected, PedestrianImpact.CanStrike(distance, 0.02f, steps, owner, driver, driving, vehicle, parent));
    }
}
