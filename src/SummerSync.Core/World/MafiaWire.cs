using System;

namespace SummerSync.Core.World
{
    /// <summary>One mafia drive-by, as the host's message carries it.</summary>
    public struct MafiaStart
    {
        /// <summary>One of <see cref="MafiaWire.KindClear"/>, <see cref="MafiaWire.KindTraffic"/> or
        /// <see cref="MafiaWire.KindRoute"/>.</summary>
        public int Kind;

        /// <summary>The start time in the session's clock, in milliseconds.</summary>
        public int StartMs;

        /// <summary>The start time in seconds.</summary>
        public double StartSeconds;

        public int Target;

        /// <summary>Index of the game's traffic car for <see cref="MafiaWire.KindTraffic"/>.</summary>
        public int TrafficCar;

        /// <summary>Route and start point for <see cref="MafiaWire.KindRoute"/>.</summary>
        public int RouteId;
        public int StartIndex;
        public int Direction;
        public float LaneOffset;

        /// <summary>Metres a second along the car's nose.</summary>
        public float Speed;
    }

    /// <summary>
    /// The numbers under the tally "host/mafia". Three numbers are the original message: a traffic car's index
    /// (or -1 to clear). Eight numbers are a car the host spawns on one of the game's road routes: route number,
    /// start point, direction, lane offset and speed. Older games read only the three-number shape and ignore
    /// the eight.
    /// </summary>
    public static class MafiaWire
    {
        public const string Key = "host/mafia";
        public const int KindClear = -1;
        public const int KindTraffic = 0;
        public const int KindRoute = -2;
        public const int TrafficLength = 3;
        public const int SpawnLength = 8;
        public const int MaxTrafficCar = TrafficWire.MaxCars - 1;
        public const int MaxLaneOffsetCm = 500;
        public const int MinSpeedCmS = 100;
        public const int MaxSpeedCmS = 5000;

        public static int[] PackClear()
        {
            return new[] { KindClear, 0, 0 };
        }

        public static int[] PackTraffic(int car, int target, double now)
        {
            return new[] { car, target, PackTime(now) };
        }

        public static int[] PackRoute(int routeId, int startIndex, int direction, float laneOffset, float speed, int target, double now)
        {
            return new[]
            {
                KindRoute, target, PackTime(now), routeId, startIndex, direction, PackCm(laneOffset), PackCm(speed),
            };
        }

        public static bool TryUnpack(int[] values, out MafiaStart start)
        {
            start = default(MafiaStart);
            if (values == null) return false;

            if (values.Length == TrafficLength)
            {
                if (values[0] == KindClear)
                {
                    start.Kind = KindClear;
                    return true;
                }

                if (values[0] < 0 || values[0] > MaxTrafficCar) return false;
                if (values[1] < 0 || values[1] > 255) return false;
                if (values[2] < 0) return false;
                start.Kind = KindTraffic;
                start.TrafficCar = values[0];
                start.Target = values[1];
                start.StartMs = values[2];
                start.StartSeconds = start.StartMs / 1000.0;
                return true;
            }

            if (values.Length != SpawnLength) return false;
            if (values[0] != KindRoute) return false;
            if (values[1] < 0 || values[1] > 255) return false;
            if (values[2] < 0) return false;

            int routeId = values[3];
            int startIndex = values[4];
            int direction = values[5];
            int laneOffsetCm = values[6];
            int speedCm = values[7];
            if (routeId < 0 || routeId >= MafiaDriveBy.RouteNames.Length) return false;
            if (startIndex < 0) return false;
            if (direction != 1 && direction != -1) return false;
            if (laneOffsetCm < -MaxLaneOffsetCm || laneOffsetCm > MaxLaneOffsetCm) return false;
            if (speedCm < MinSpeedCmS || speedCm > MaxSpeedCmS) return false;
            start.Kind = KindRoute;
            start.Target = values[1];
            start.StartMs = values[2];
            start.StartSeconds = start.StartMs / 1000.0;
            start.RouteId = routeId;
            start.StartIndex = startIndex;
            start.Direction = direction;
            start.LaneOffset = laneOffsetCm / 100f;
            start.Speed = speedCm / 100f;
            return true;
        }

        private static int PackTime(double now)
        {
            double milliseconds = Math.Round(now * 1000.0);
            if (double.IsNaN(milliseconds) || milliseconds < 0.0) return 0;
            if (milliseconds > int.MaxValue) return int.MaxValue;
            return (int)milliseconds;
        }

        private static int PackCm(float value)
        {
            double cm = Math.Round((double)value * 100.0);
            if (double.IsNaN(cm)) return 0;
            if (cm < int.MinValue) return int.MinValue;
            if (cm > int.MaxValue) return int.MaxValue;
            return (int)cm;
        }
    }
}
