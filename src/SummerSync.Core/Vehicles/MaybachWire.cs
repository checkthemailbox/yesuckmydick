using System;

namespace SummerSync.Core.Vehicles
{
    public struct MaybachState
    {
        public bool Spawned;
        public int PaintIndex;
        public int TeleportSeq;
        public float X;
        public float Y;
        public float Z;
        public float YawDegrees;
    }

    /// <summary>
    /// TallyReplication codec for the custom Maybach S680 spawn/paint/teleport state:
    /// key "car/maybach/1" -> [spawned, paintIndex, teleportSeq, x_mm, y_mm, z_mm, yaw_centideg].
    /// </summary>
    public static class MaybachWire
    {
        public const string TallyKey = "car/maybach/1";
        private const float PosScale = 100f;
        private const float YawScale = 10f;

        public static readonly string[] PaintNames =
        {
            "Royal Burgundy / Champagne Gold",
            "Sapphire Blue / Champagne Gold",
            "Emerald Green / Champagne Gold",
            "Obsidian Black / Gold",
            "Crimson Red / Pearl Cream",
            "Obsidian / Silver",
        };

        public static int ClampPaint(int index)
        {
            if (index < 0) return 0;
            if (index >= PaintNames.Length) return PaintNames.Length - 1;
            return index;
        }

        public static int[] Encode(MaybachState state)
        {
            return new[]
            {
                state.Spawned ? 1 : 0,
                ClampPaint(state.PaintIndex),
                state.TeleportSeq,
                (int)Math.Round(state.X * PosScale),
                (int)Math.Round(state.Y * PosScale),
                (int)Math.Round(state.Z * PosScale),
                (int)Math.Round(state.YawDegrees * YawScale),
            };
        }

        public static bool TryDecode(int[] values, out MaybachState state)
        {
            state = default(MaybachState);
            if (values == null || values.Length < 7)
            {
                return false;
            }

            state.Spawned = values[0] != 0;
            state.PaintIndex = ClampPaint(values[1]);
            state.TeleportSeq = values[2];
            state.X = values[3] / PosScale;
            state.Y = values[4] / PosScale;
            state.Z = values[5] / PosScale;
            state.YawDegrees = values[6] / YawScale;
            return true;
        }
    }
}
