using System;
using SummerSync.Core.World;
using Xunit;

namespace SummerSync.Core.Tests.World
{
    public class ModSpawnWireTests
    {
        [Fact]
        public void Key_round_trips_template_owner_and_sequence_within_tally_limits()
        {
            ulong hash = GrabWire.HashPath("ITEMS/bucket(itemx)");
            string key = ModSpawnWire.Key(hash, 7, 513);

            Assert.True(key.Length <= TallyWire.MaxNameBytes);
            Assert.True(ModSpawnWire.TryParseKey(key, out ulong parsedHash, out byte owner, out ushort sequence));
            Assert.Equal(hash, parsedHash);
            Assert.Equal((byte)7, owner);
            Assert.Equal((ushort)513, sequence);

            Assert.False(ModSpawnWire.TryParseKey("spawn/short", out _, out _, out _));
            Assert.False(ModSpawnWire.TryParseKey(ModSpawnWire.Key(hash, 7, 0), out _, out _, out _));
        }

        [Fact]
        public void State_round_trips_kind_owner_sequence_and_pose()
        {
            var original = new ModSpawnState
            {
                Owner = 4,
                Kind = ModSpawnKind.GrabAnythingDuplicate,
                Sequence = 321,
                X = 12.345f,
                Y = 1.25f,
                Z = -98.75f,
                QX = 0.5f,
                QY = -0.5f,
                QZ = 0.5f,
                QW = 0.5f,
            };

            int[] packed = ModSpawnWire.Pack(original);
            Assert.Equal(GrabWire.ValueCount, packed.Length);
            Assert.True(ModSpawnWire.TryUnpack(packed, out ModSpawnState unpacked));
            Assert.Equal(original.Owner, unpacked.Owner);
            Assert.Equal(original.Kind, unpacked.Kind);
            Assert.Equal(original.Sequence, unpacked.Sequence);
            Assert.InRange(Math.Abs(unpacked.X - original.X), 0f, 0.002f);
            Assert.InRange(Math.Abs(unpacked.Y - original.Y), 0f, 0.002f);
            Assert.InRange(Math.Abs(unpacked.Z - original.Z), 0f, 0.002f);
            Assert.InRange(Math.Abs(unpacked.QX - original.QX), 0f, 0.001f);
            Assert.InRange(Math.Abs(unpacked.QY - original.QY), 0f, 0.001f);
            Assert.InRange(Math.Abs(unpacked.QZ - original.QZ), 0f, 0.001f);
            Assert.InRange(Math.Abs(unpacked.QW - original.QW), 0f, 0.001f);
        }

        [Fact]
        public void Unknown_kinds_and_bad_payloads_are_rejected()
        {
            Assert.False(ModSpawnWire.TryUnpack(null, out _));
            Assert.False(ModSpawnWire.TryUnpack(new[] { 0, 0, 0, 0, 0, 32767 << 16, 0, 0 }, out _));

            var unknown = new ModSpawnState
            {
                Owner = 1,
                Kind = (ModSpawnKind)99,
                Sequence = 1,
                QW = 1f,
            };
            Assert.False(ModSpawnWire.TryUnpack(ModSpawnWire.Pack(unknown), out _));
        }
    }
}
