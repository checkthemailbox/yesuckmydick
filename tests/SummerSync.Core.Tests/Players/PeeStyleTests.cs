using SummerSync.Core.Outfits;
using SummerSync.Core.Players;

namespace SummerSync.Core.Tests.Players;

public class PeeStyleTests
{
    [Fact]
    public void Round_trip_preserves_all_fields_including_64bit_image_id()
    {
        foreach (PeeShape shape in new[] { PeeShape.Default, PeeShape.Circle, PeeShape.Square, PeeShape.CustomImage })
        {
            var style = new PeeStyle
            {
                Length = 3.45f,
                Thickness = 0.75f,
                R = 12,
                G = 199,
                B = 250,
                Rainbow = shape == PeeShape.Circle,
                Shape = shape,
                ImageId = 0xF123456789ABCDEFul,
                ImageSize = 12345,
            };

            PeeStyle decoded = PeeStyle.FromValues(style.ToValues());

            Assert.Equal(style, decoded);
            Assert.Equal(style.Length, decoded.Length, 2);
            Assert.Equal(style.Thickness, decoded.Thickness, 2);
            Assert.Equal(style.R, decoded.R);
            Assert.Equal(style.G, decoded.G);
            Assert.Equal(style.B, decoded.B);
            Assert.Equal(style.Rainbow, decoded.Rainbow);
            Assert.Equal(style.Shape, decoded.Shape);
            Assert.Equal(style.ImageId, decoded.ImageId);
            Assert.Equal(style.ImageSize, decoded.ImageSize);
        }
    }

    [Fact]
    public void Clamps_out_of_range_values_and_sanitizes_invalid_fields()
    {
        PeeStyle decoded = PeeStyle.FromValues(new[]
        {
            99999,
            -50,
            (10 << 16) | (20 << 8) | 30,
            99 | 0x100,
            unchecked((int)0xDEADBEEFu),
            0x12345678,
            ShirtCodec.MaxBytes + 1,
        });

        Assert.Equal(PeeStyle.MaxScale, decoded.Length);
        Assert.Equal(PeeStyle.MinScale, decoded.Thickness);
        Assert.Equal(10, decoded.R);
        Assert.Equal(20, decoded.G);
        Assert.Equal(30, decoded.B);
        Assert.True(decoded.Rainbow);
        Assert.Equal(PeeShape.Default, decoded.Shape);
        Assert.Equal(0ul, decoded.ImageId);
        Assert.Equal(0, decoded.ImageSize);
    }

    [Fact]
    public void Null_or_short_arrays_return_default_style()
    {
        Assert.Equal(PeeStyle.DefaultStyle, PeeStyle.FromValues(null!));
        Assert.Equal(PeeStyle.DefaultStyle, PeeStyle.FromValues(new[] { 100, 100, 0 }));
    }

    [Fact]
    public void Hue_to_rgb_covers_primaries_and_wraps_negative_and_above_one()
    {
        PeeStyle.HueToRgb(0f, out float r0, out float g0, out float b0);
        Assert.Equal(1f, r0, 3);
        Assert.Equal(0.05f, g0, 3);
        Assert.Equal(0.05f, b0, 3);

        PeeStyle.HueToRgb(1f / 3f, out float r1, out float g1, out float b1);
        Assert.Equal(0.05f, r1, 3);
        Assert.Equal(1f, g1, 3);
        Assert.Equal(0.05f, b1, 3);

        PeeStyle.HueToRgb(2f / 3f, out float r2, out float g2, out float b2);
        Assert.Equal(0.05f, r2, 3);
        Assert.Equal(0.05f, g2, 3);
        Assert.Equal(1f, b2, 3);

        PeeStyle.HueToRgb(-0.2f, out float rn, out float gn, out float bn);
        PeeStyle.HueToRgb(0.8f, out float rw, out float gw, out float bw);
        Assert.Equal(rw, rn, 4);
        Assert.Equal(gw, gn, 4);
        Assert.Equal(bw, bn, 4);

        PeeStyle.HueToRgb(1.5f, out float ra, out float ga, out float ba);
        PeeStyle.HueToRgb(0.5f, out float rb, out float gb, out float bb);
        Assert.Equal(rb, ra, 4);
        Assert.Equal(gb, ga, 4);
        Assert.Equal(bb, ba, 4);
    }
}
