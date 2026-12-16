using System;
using System.Globalization;

namespace SummerSync.Core.World
{
    /// <summary>Which mod made an object that other players have to make too.</summary>
    public enum ModSpawnKind : byte
    {
        GrabAnythingDuplicate = 1,
        CheatBox = 2,
    }

    /// <summary>Where a mod-spawned object is, how it turns and who made it.</summary>
    public struct ModSpawnState
    {
        public byte Owner;
        public ModSpawnKind Kind;
        public ushort Sequence;
        public float X;
        public float Y;
        public float Z;
        public float QX;
        public float QY;
        public float QZ;
        public float QW;
    }

    /// <summary>
    /// Encodes a mod-spawn event into a <see cref="TallyReplication"/> entry ("spawn/&lt;hash&gt;/&lt;owner&gt;/&lt;sequence&gt;").
    /// The template is identified by the same deterministic scene-path hash as <see cref="GrabWire"/>; the pose uses
    /// the same compact millimetre and quaternion packing.
    /// </summary>
    public static class ModSpawnWire
    {
        public const string Prefix = "spawn/";

        public static string Key(ulong templateHash, byte owner, ushort sequence)
        {
            return Prefix
                + templateHash.ToString("x16", CultureInfo.InvariantCulture)
                + "/" + owner.ToString("x2", CultureInfo.InvariantCulture)
                + "/" + sequence.ToString("x4", CultureInfo.InvariantCulture);
        }

        public static bool TryParseKey(string key, out ulong templateHash, out byte owner, out ushort sequence)
        {
            templateHash = 0UL;
            owner = 0;
            sequence = 0;
            if (key == null || key.Length != 30 || !key.StartsWith(Prefix, StringComparison.Ordinal)
                || key[22] != '/' || key[25] != '/')
            {
                return false;
            }

            try
            {
                templateHash = ulong.Parse(key.Substring(6, 16), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                owner = byte.Parse(key.Substring(23, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                sequence = ushort.Parse(key.Substring(26, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return false;
            }

            return sequence >= 1;
        }

        public static int[] Pack(ModSpawnState state)
        {
            var grab = new GrabState
            {
                Owner = state.Owner,
                Flags = (GrabFlags)(byte)state.Kind,
                Generation = state.Sequence,
                X = state.X,
                Y = state.Y,
                Z = state.Z,
                QX = state.QX,
                QY = state.QY,
                QZ = state.QZ,
                QW = state.QW,
                VX = 0f,
                VY = 0f,
                VZ = 0f,
            };
            return GrabWire.Pack(grab);
        }

        public static bool TryUnpack(int[] values, out ModSpawnState state)
        {
            state = default(ModSpawnState);
            GrabState grab;
            if (!GrabWire.TryUnpack(values, out grab))
            {
                return false;
            }

            var kind = (ModSpawnKind)(byte)grab.Flags;
            if (kind != ModSpawnKind.GrabAnythingDuplicate && kind != ModSpawnKind.CheatBox)
            {
                return false;
            }

            state = new ModSpawnState
            {
                Owner = grab.Owner,
                Kind = kind,
                Sequence = (ushort)grab.Generation,
                X = grab.X,
                Y = grab.Y,
                Z = grab.Z,
                QX = grab.QX,
                QY = grab.QY,
                QZ = grab.QZ,
                QW = grab.QW,
            };
            return true;
        }
    }
}
