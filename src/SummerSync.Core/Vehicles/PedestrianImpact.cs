namespace SummerSync.Core.Vehicles
{
    public static class PedestrianImpact
    {
        public const float MinimumSpeed = 8f;

        public static bool CanStrike(float distance, float seconds, int stableSteps, byte owner, byte driver, bool driving, ushort vehicle, ushort parent)
        {
            return driving && owner == driver && vehicle != 0 && parent == vehicle && stableSteps >= 2 && seconds > 0f && distance >= MinimumSpeed * seconds && distance <= 100f * seconds;
        }
    }
}
