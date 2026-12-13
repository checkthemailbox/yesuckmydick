using System;
using System.Globalization;

namespace SummerSync.Core.World
{
    /// <summary>Flags carried with a GrabAnything-moved object's pose.</summary>
    [Flags]
    public enum GrabFlags : byte
    {
        None = 0,
        Held = 1,
        Locked = 2,
        Dynamic = 4,
        TrackedBody = 8,
    }

    /// <summary>Where a GrabAnything-moved object is, how it turns and moves, and who currently controls it.</summary>
    public struct GrabState
    {
        public byte Owner;
        public GrabFlags Flags;
        public int Generation;
        public float X;
        public float Y;
        public float Z;
        public float QX;
        public float QY;
        public float QZ;
        public float QW;
        public float VX;
        public float VY;
        public float VZ;
    }

    /// <summary>
    /// Encodes a GrabAnything-moved world object's state into a <see cref="TallyReplication"/> entry ("ga/&lt;16-hex-hash&gt;")
    /// so any player in the session — with or without GrabAnything installed — receives and applies its pose, lock state, and motion.
    /// </summary>
    public static class GrabWire
    {
        public const string Prefix = "ga/";
        public const int ValueCount = 8;

        private const float Quarter = 32767f;
        private const int Far = 100000000;
        private const float MaxSpeed = 320f;

        /// <summary>Deterministic 64-bit FNV-1a hash of a scene object path (UTF-8, zero-allocation).</summary>
        public static ulong HashPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return 0UL;
            }

            ulong hash = 14695981039346656037UL;
            for (int i = 0; i < path.Length; i++)
            {
                char c = path[i];
                if (c < 0x80)
                {
                    hash ^= (byte)c;
                    hash *= 1099511628211UL;
                }
                else if (c < 0x800)
                {
                    hash ^= (byte)(0xC0 | (c >> 6));
                    hash *= 1099511628211UL;
                    hash ^= (byte)(0x80 | (c & 0x3F));
                    hash *= 1099511628211UL;
                }
                else if (char.IsHighSurrogate(c) && i + 1 < path.Length && char.IsLowSurrogate(path[i + 1]))
                {
                    int cp = 0x10000 + (((c - 0xD800) << 10) | (path[++i] - 0xDC00));
                    hash ^= (byte)(0xF0 | (cp >> 18));
                    hash *= 1099511628211UL;
                    hash ^= (byte)(0x80 | ((cp >> 12) & 0x3F));
                    hash *= 1099511628211UL;
                    hash ^= (byte)(0x80 | ((cp >> 6) & 0x3F));
                    hash *= 1099511628211UL;
                    hash ^= (byte)(0x80 | (cp & 0x3F));
                    hash *= 1099511628211UL;
                }
                else
                {
                    hash ^= (byte)(0xE0 | (c >> 12));
                    hash *= 1099511628211UL;
                    hash ^= (byte)(0x80 | ((c >> 6) & 0x3F));
                    hash *= 1099511628211UL;
                    hash ^= (byte)(0x80 | (c & 0x3F));
                    hash *= 1099511628211UL;
                }
            }

            return hash;
        }

        public static string Key(ulong hash)
        {
            return Prefix + hash.ToString("x16", CultureInfo.InvariantCulture);
        }

        public static string KeyForPath(string path)
        {
            return Key(HashPath(path));
        }

        public static bool TryParseKey(string key, out ulong hash)
        {
            hash = 0UL;
            if (key == null || key.Length != Prefix.Length + 16 || !key.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return false;
            }

            ulong parsed = 0UL;
            for (int i = Prefix.Length; i < key.Length; i++)
            {
                char c = key[i];
                int nibble;
                if (c >= '0' && c <= '9')
                {
                    nibble = c - '0';
                }
                else if (c >= 'a' && c <= 'f')
                {
                    nibble = c - 'a' + 10;
                }
                else if (c >= 'A' && c <= 'F')
                {
                    nibble = c - 'A' + 10;
                }
                else
                {
                    return false;
                }

                parsed = (parsed << 4) | (uint)nibble;
            }

            hash = parsed;
            return true;
        }

        public static int[] Pack(GrabState state)
        {
            int gen = state.Generation < 1 ? 1 : state.Generation > 32767 ? 32767 : state.Generation;
            int header = (gen << 16) | (((int)state.Flags & 0xFF) << 8) | state.Owner;

            float qx = state.QX;
            float qy = state.QY;
            float qz = state.QZ;
            float qw = state.QW;
            double length = Math.Sqrt((qx * qx) + (qy * qy) + (qz * qz) + (qw * qw));
            if (length < 1e-6)
            {
                qx = 0f;
                qy = 0f;
                qz = 0f;
                qw = 1f;
                length = 1.0;
            }

            double sign = qw < 0f ? -1.0 : 1.0;
            return new[]
            {
                header,
                Millimetres(state.X),
                Millimetres(state.Y),
                Millimetres(state.Z),
                Pair(sign * qx / length, sign * qy / length),
                Pair(sign * qz / length, sign * qw / length),
                PairCentimetres(state.VX, state.VY),
                PairCentimetres(state.VZ, 0f),
            };
        }

        public static bool TryUnpack(int[] values, out GrabState state)
        {
            state = default(GrabState);
            if (values == null || values.Length != ValueCount)
            {
                return false;
            }

            int header = values[0];
            int generation = (header >> 16) & 0x7FFF;
            if (generation < 1)
            {
                return false;
            }

            if (Math.Abs(values[1]) > Far || Math.Abs(values[2]) > Far || Math.Abs(values[3]) > Far)
            {
                return false;
            }

            double qx = First(values[4]);
            double qy = Second(values[4]);
            double qz = First(values[5]);
            double qw = Second(values[5]);
            double length = Math.Sqrt((qx * qx) + (qy * qy) + (qz * qz) + (qw * qw));
            if (length < 0.5)
            {
                return false;
            }

            state = new GrabState
            {
                Owner = (byte)(header & 0xFF),
                Flags = (GrabFlags)((header >> 8) & 0xFF),
                Generation = generation,
                X = values[1] / 1000f,
                Y = values[2] / 1000f,
                Z = values[3] / 1000f,
                QX = (float)(qx / length),
                QY = (float)(qy / length),
                QZ = (float)(qz / length),
                QW = (float)(qw / length),
                VX = FirstCentimetres(values[6]),
                VY = SecondCentimetres(values[6]),
                VZ = FirstCentimetres(values[7]),
            };
            return true;
        }

        private static int Millimetres(float metres)
        {
            double mm = Math.Round(metres * 1000.0);
            if (mm > Far) return Far;
            if (mm < -Far) return -Far;
            return (int)mm;
        }

        private static int Pair(double low, double high)
        {
            int a = Part(low);
            int b = Part(high);
            return unchecked((a & 0xFFFF) | (b << 16));
        }

        private static int Part(double value)
        {
            double clamped = value < -1.0 ? -1.0 : value > 1.0 ? 1.0 : value;
            return (int)Math.Round(clamped * Quarter);
        }

        private static double First(int packed)
        {
            return (short)(packed & 0xFFFF) / (double)Quarter;
        }

        private static double Second(int packed)
        {
            return (short)((packed >> 16) & 0xFFFF) / (double)Quarter;
        }

        private static int PairCentimetres(float a, float b)
        {
            int lo = Centimetres(a);
            int hi = Centimetres(b);
            return unchecked((lo & 0xFFFF) | (hi << 16));
        }

        private static int Centimetres(float metresPerSecond)
        {
            float clamped = metresPerSecond < -MaxSpeed ? -MaxSpeed : metresPerSecond > MaxSpeed ? MaxSpeed : metresPerSecond;
            return (int)Math.Round(clamped * 100.0);
        }

        private static float FirstCentimetres(int packed)
        {
            return (short)(packed & 0xFFFF) / 100f;
        }

        private static float SecondCentimetres(int packed)
        {
            return (short)((packed >> 16) & 0xFFFF) / 100f;
        }
    }
}
