using System;
using System.Collections.Generic;

namespace SummerSync.Core.World
{
    /// <summary>One point of a road route of the game, in metres.</summary>
    public struct RoadPoint
    {
        public float X;
        public float Y;
        public float Z;

        public RoadPoint(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }
    }

    /// <summary>Where a mafia car starts on a route and how it drives past the target.</summary>
    public struct MafiaRouteSpawn
    {
        /// <summary>Index of the route's point where the car appears.</summary>
        public int StartIndex;

        /// <summary>+1 or -1 along the route's point order.</summary>
        public int Direction;

        /// <summary>Metres to the right of the travel direction; negative is left.</summary>
        public float LaneOffset;

        /// <summary>Horizontal metres from the start point to the target.</summary>
        public float Distance;

        /// <summary>Closest the route comes to the target after the start point.</summary>
        public float PassDistance;
    }

    /// <summary>A car pose on the road: metres and Unity yaw degrees (0 looks along +Z).</summary>
    public struct MafiaSpot
    {
        public float X;
        public float Y;
        public float Z;
        public float Yaw;
    }

    /// <summary>
    /// The rules of a mafia drive-by that does not depend on the game's traffic being near a player: where a
    /// temporary car is placed on a road (never on top of the target), how it drives past, and when its shots
    /// happen. Pure math, shared by the host and every client so all of them show the same car.
    /// </summary>
    public static class MafiaDriveBy
    {
        public const double Duration = 3.0;
        public const double ScanInterval = 0.5;
        public const double FirstPulse = 0.25;
        public const double PulseGap = 0.7;
        public const int MaxPulses = 4;
        public const double PulseWindow = 0.35;
        public const float MinSpawnDistance = 22f;
        public const float MaxSpawnDistance = 40f;
        public const float MaxPassDistance = 20f;
        public const float LaneOffset = 1.8f;
        public const float CarHeight = 0.45f;
        public const float DriveSpeed = 16f;
        public const float CooldownMin = 90f;
        public const float CooldownMax = 210f;
        public const float EncounterRange = 42f;
        public const float EffectsRange = 50f;
        public const int HighwayRouteId = 2;

        /// <summary>The game's routes, in the order their numbers travel between machines. Kept stable so route
        /// numbers sent by older builds keep their meaning; <see cref="RoadRouteIds"/> says which are roads.</summary>
        public static readonly string[] RouteNames =
        {
            "HomeRoad", "DirtRoad", "Highway", "Village", "Dancehall", "Trackfield", "RoadRace", "Dragrace", "BusRoute",
        };

        /// <summary>The route numbers a spawned mafia car may use: the roads and the highway.</summary>
        public static readonly int[] RoadRouteIds = { 0, 1, 2, 3, 8 };

        public static bool IsRoadRoute(int routeId)
        {
            for (int i = 0; i < RoadRouteIds.Length; i++)
            {
                if (RoadRouteIds[i] == routeId) return true;
            }

            return false;
        }

        public static float EncounterRangeSquared
        {
            get { return EncounterRange * EncounterRange; }
        }

        public static float EffectsRangeSquared
        {
            get { return EffectsRange * EffectsRange; }
        }

        /// <summary>Which of the up to four shots is due at that age of the event.</summary>
        public static int PulsesDue(double age)
        {
            if (age < FirstPulse) return 0;
            int due = 1 + (int)Math.Floor((age - FirstPulse) / PulseGap + 1e-9);
            if (due < 0) return 0;
            return due > MaxPulses ? MaxPulses : due;
        }

        /// <summary>The age at which that shot (1 to 4) is due.</summary>
        public static double PulseBoundary(int pulse)
        {
            return FirstPulse + (pulse - 1) * PulseGap;
        }

        public static bool IsOver(double age)
        {
            return age >= Duration;
        }

        /// <summary>When the next random encounter may start after one begins now.</summary>
        public static double NextScan(double now, float roll)
        {
            return now + Duration + CooldownMin + Clamp01(roll) * (CooldownMax - CooldownMin);
        }

        /// <summary>
        /// Picks where a car starts on a route so that it appears 22–40 m from the target, drives along the
        /// route toward the target, passes within <paramref name="maxPass"/> of it inside
        /// <paramref name="maxTravel"/> metres, and uses the lane away from the target. Returns false when the
        /// route never comes that close.
        /// </summary>
        public static bool TryPickRouteSpawn(IList<RoadPoint> nodes, bool closed, float targetX, float targetZ, float minDistance, float maxDistance, float maxPass, float maxTravel, float roll, out MafiaRouteSpawn spawn)
        {
            spawn = default(MafiaRouteSpawn);
            if (nodes == null || nodes.Count < 2) return false;
            if (minDistance < 1f) minDistance = 1f;
            if (maxDistance < minDistance) maxDistance = minDistance;
            if (maxPass < 0f) maxPass = 0f;
            if (maxTravel < 0f) maxTravel = 0f;

            float r = Clamp01(roll);
            float desired = minDistance + (maxDistance - minDistance) * r;
            int count = nodes.Count;
            bool found = false;
            float bestScore = float.MaxValue;
            MafiaRouteSpawn best = default(MafiaRouteSpawn);

            for (int start = 0; start < count; start++)
            {
                float startDistance = HorizontalDistance(nodes[start].X, nodes[start].Z, targetX, targetZ);
                if (startDistance < minDistance || startDistance > maxDistance) continue;

                for (int direction = -1; direction <= 1; direction += 2)
                {
                    float travelled = 0f;
                    float passDistance = startDistance;
                    float passTravel = 0f;
                    int beforePass = start;
                    int passIndex = start;
                    int current = start;
                    int limit = closed ? count - 1 : 64;
                    if (limit > 64) limit = 64;

                    for (int step = 0; step < limit; step++)
                    {
                        int next = current + direction;
                        if (closed)
                        {
                            if (next < 0) next += count;
                            else if (next >= count) next -= count;
                        }
                        else if (next < 0 || next >= count)
                        {
                            break;
                        }

                        if (next == start) break;
                        float segment = HorizontalDistance(nodes[current].X, nodes[current].Z, nodes[next].X, nodes[next].Z);
                        if (travelled + segment > maxTravel + 0.001f) break;
                        travelled += segment;
                        float distance = HorizontalDistance(nodes[next].X, nodes[next].Z, targetX, targetZ);
                        if (distance < passDistance)
                        {
                            passDistance = distance;
                            passTravel = travelled;
                            beforePass = current;
                            passIndex = next;
                        }

                        current = next;
                    }

                    // The route must bring the car to a point closer to the target after it appears.
                    if (passIndex == start) continue;
                    if (passDistance > maxPass) continue;
                    if (startDistance - passDistance < 3f) continue;

                    float fx = nodes[passIndex].X - nodes[beforePass].X;
                    float fz = nodes[passIndex].Z - nodes[beforePass].Z;
                    float side = 0f;
                    float lengthSquared = fx * fx + fz * fz;
                    if (lengthSquared > 1e-6f)
                    {
                        float inverse = 1f / (float)Math.Sqrt(lengthSquared);
                        fx *= inverse;
                        fz *= inverse;
                        side = (targetX - nodes[passIndex].X) * fz + (targetZ - nodes[passIndex].Z) * -fx;
                    }

                    // Drive in the lane on the far side of the target, never straight through it.
                    float laneSign;
                    if (side > 0.35f) laneSign = -1f;
                    else if (side < -0.35f) laneSign = 1f;
                    else laneSign = r >= 0.5f ? 1f : -1f;

                    float score = passDistance + Math.Abs(startDistance - desired) * 0.6f + passTravel * 0.1f;
                    if (!found || score < bestScore)
                    {
                        found = true;
                        bestScore = score;
                        best.StartIndex = start;
                        best.Direction = direction;
                        best.LaneOffset = laneSign * LaneOffset;
                        best.Distance = startDistance;
                        best.PassDistance = passDistance;
                    }
                }
            }

            if (!found) return false;
            spawn = best;
            return true;
        }

        /// <summary>
        /// Where a route-spawned car is at that age of the event: along the route from the start point in the
        /// chosen direction, shifted into the lane, at <paramref name="height"/> above the route's points.
        /// </summary>
        public static bool TrySampleRoute(IList<RoadPoint> nodes, bool closed, int startIndex, int direction, float laneOffset, float speed, double age, float height, out MafiaSpot spot)
        {
            spot = default(MafiaSpot);
            if (nodes == null || nodes.Count < 2) return false;
            if (startIndex < 0 || startIndex >= nodes.Count) return false;
            if (direction != 1 && direction != -1) return false;
            if (speed < 0f) speed = 0f;

            double t = age > 0.0 ? age : 0.0;
            float remaining = (float)(speed * t);
            int count = nodes.Count;
            int current = startIndex;
            int limit = closed ? count : count - 1;
            if (limit < 1) limit = 1;

            RoadPoint last = nodes[startIndex];
            float lastForwardX = 0f;
            float lastForwardZ = 1f;
            bool any = false;

            for (int step = 0; step < limit; step++)
            {
                int next = current + direction;
                if (closed)
                {
                    if (next < 0) next += count;
                    else if (next >= count) next -= count;
                }
                else if (next < 0 || next >= count)
                {
                    break;
                }

                if (closed && next == startIndex) break;
                RoadPoint from = nodes[current];
                RoadPoint to = nodes[next];
                float dx = to.X - from.X;
                float dz = to.Z - from.Z;
                float length = (float)Math.Sqrt(dx * dx + dz * dz);
                if (length < 1e-4f)
                {
                    current = next;
                    continue;
                }

                float fx = dx / length;
                float fz = dz / length;
                lastForwardX = fx;
                lastForwardZ = fz;
                any = true;

                if (remaining <= length)
                {
                    float fraction = remaining / length;
                    float x = from.X + dx * fraction;
                    float y = from.Y + (to.Y - from.Y) * fraction + height;
                    float z = from.Z + dz * fraction;
                    spot = MakeSpot(x, y, z, fx, fz, laneOffset);
                    return true;
                }

                remaining -= length;
                last = to;
                current = next;
                if (closed && current == startIndex) break;
            }

            if (!any)
            {
                RoadPoint startPoint = nodes[startIndex];
                spot = MakeSpot(startPoint.X, startPoint.Y + height, startPoint.Z, 0f, 1f, laneOffset);
                return true;
            }

            spot = MakeSpot(last.X, last.Y + height, last.Z, lastForwardX, lastForwardZ, laneOffset);
            return true;
        }

        public static float HorizontalDistance(float ax, float az, float bx, float bz)
        {
            float dx = bx - ax;
            float dz = bz - az;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

        public static float NormalizeYaw(float degrees)
        {
            if (float.IsNaN(degrees) || float.IsInfinity(degrees)) return 0f;
            float yaw = degrees % 360f;
            if (yaw < 0f) yaw += 360f;
            if (yaw >= 360f) yaw -= 360f;
            return yaw;
        }

        private static MafiaSpot MakeSpot(float x, float y, float z, float forwardX, float forwardZ, float laneOffset)
        {
            // Right of a flat forward vector (fx, 0, fz) is (fz, 0, -fx).
            MafiaSpot spot;
            spot.X = x + forwardZ * laneOffset;
            spot.Y = y;
            spot.Z = z - forwardX * laneOffset;
            float yaw = (float)(Math.Atan2(forwardX, forwardZ) * 57.29577951308232);
            spot.Yaw = NormalizeYaw(yaw);
            return spot;
        }

        private static float Clamp01(float value)
        {
            if (float.IsNaN(value) || value < 0f) return 0f;
            return value > 1f ? 1f : value;
        }
    }
}
