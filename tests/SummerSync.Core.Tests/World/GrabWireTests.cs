using System;
using System.Text;
using SummerSync.Core.World;
using Xunit;

namespace SummerSync.Core.Tests.World
{
    public class GrabWireTests
    {
        [Fact]
        public void Key_round_trips_a_scene_path_hash_within_tally_limits()
        {
            ulong hash = GrabWire.HashPath("YARD/Building/LIVINGROOM/Sofa#0");
            Assert.NotEqual(0UL, hash);
            Assert.Equal(hash, GrabWire.HashPath("YARD/Building/LIVINGROOM/Sofa#0"));
            Assert.NotEqual(hash, GrabWire.HashPath("YARD/Building/LIVINGROOM/Sofa#1"));

            string key = GrabWire.Key(hash);
            Assert.True(key.Length <= TallyWire.MaxNameBytes);
            Assert.True(GrabWire.TryParseKey(key, out ulong parsed));
            Assert.Equal(hash, parsed);

            Assert.False(GrabWire.TryParseKey("body/test", out _));
            Assert.False(GrabWire.TryParseKey("ga/short", out _));
            Assert.False(GrabWire.TryParseKey("ga/zzzzzzzzzzzzzzzz", out _));
        }

        [Fact]
        public void HashPath_matches_utf8_fnv1a_for_ascii_and_unicode()
        {
            string[] samples = { "YARD/Building/Sofa#0", "KITCHEN/le\u00f1a/p\u00f6yt\u00e4#2", "Item/\uD83D\uDE97/roof" };
            for (int s = 0; s < samples.Length; s++)
            {
                byte[] bytes = Encoding.UTF8.GetBytes(samples[s]);
                ulong expected = 14695981039346656037UL;
                for (int i = 0; i < bytes.Length; i++)
                {
                    expected ^= bytes[i];
                    expected *= 1099511628211UL;
                }

                Assert.Equal(expected, GrabWire.HashPath(samples[s]));
            }
        }

        [Fact]
        public void State_round_trips_position_rotation_velocity_and_flags()
        {
            var original = new GrabState
            {
                Owner = 3,
                Flags = GrabFlags.Held | GrabFlags.Locked,
                Generation = 42,
                X = -15.234f,
                Y = 2.875f,
                Z = 104.5f,
                QX = 0.5f,
                QY = -0.5f,
                QZ = 0.5f,
                QW = 0.5f,
                VX = 12.34f,
                VY = -5.67f,
                VZ = 0.89f,
            };

            int[] packed = GrabWire.Pack(original);
            Assert.Equal(GrabWire.ValueCount, packed.Length);
            Assert.True(GrabWire.TryUnpack(packed, out GrabState unpacked));

            Assert.Equal(original.Owner, unpacked.Owner);
            Assert.Equal(original.Flags, unpacked.Flags);
            Assert.Equal(original.Generation, unpacked.Generation);
            Assert.InRange(Math.Abs(unpacked.X - original.X), 0f, 0.002f);
            Assert.InRange(Math.Abs(unpacked.Y - original.Y), 0f, 0.002f);
            Assert.InRange(Math.Abs(unpacked.Z - original.Z), 0f, 0.002f);
            Assert.InRange(Math.Abs(unpacked.QX - original.QX), 0f, 0.001f);
            Assert.InRange(Math.Abs(unpacked.QY - original.QY), 0f, 0.001f);
            Assert.InRange(Math.Abs(unpacked.QZ - original.QZ), 0f, 0.001f);
            Assert.InRange(Math.Abs(unpacked.QW - original.QW), 0f, 0.001f);
            Assert.InRange(Math.Abs(unpacked.VX - original.VX), 0f, 0.02f);
            Assert.InRange(Math.Abs(unpacked.VY - original.VY), 0f, 0.02f);
            Assert.InRange(Math.Abs(unpacked.VZ - original.VZ), 0f, 0.02f);
        }

        [Fact]
        public void Invalid_payloads_are_rejected()
        {
            Assert.False(GrabWire.TryUnpack(null, out _));
            Assert.False(GrabWire.TryUnpack(new int[3], out _));
            Assert.False(GrabWire.TryUnpack(new[] { 0, 0, 0, 0, 0, 32767 << 16, 0, 0 }, out _));
            Assert.False(GrabWire.TryUnpack(new[] { 1 << 16, 200000000, 0, 0, 0, 32767 << 16, 0, 0 }, out _));
            Assert.False(GrabWire.TryUnpack(new[] { 1 << 16, 0, 0, 0, 0, 0, 0, 0 }, out _));
        }
    }
}
