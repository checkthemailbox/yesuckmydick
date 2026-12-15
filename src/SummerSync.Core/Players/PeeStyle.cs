using System;
using SummerSync.Core.Outfits;

namespace SummerSync.Core.Players
{
    public enum PeeShape : byte
    {
        Default = 0,
        Circle = 1,
        Square = 2,
        CustomImage = 3,
    }

    public struct PeeStyle : IEquatable<PeeStyle>
    {
        public const string TallyPrefix = "lake/pee/";
        public const float MinScale = 0.25f;
        public const float MaxScale = 10f;
        public const int CustomImageSize = 64;

        public static readonly string[] ShapeNames = { "Default", "Circle", "Square", "Custom image" };

        public static readonly PeeStyle DefaultStyle = new PeeStyle
        {
            Length = 1f,
            Thickness = 1f,
            R = 217,
            G = 8,
            B = 8,
            Rainbow = false,
            Shape = PeeShape.Default,
            ImageId = 0,
            ImageSize = 0,
        };

        public float Length;
        public float Thickness;
        public byte R;
        public byte G;
        public byte B;
        public bool Rainbow;
        public PeeShape Shape;
        public ulong ImageId;
        public int ImageSize;

        public static float ClampScale(float value)
        {
            if (float.IsNaN(value))
            {
                return 1f;
            }

            if (value < MinScale)
            {
                return MinScale;
            }

            return value > MaxScale ? MaxScale : value;
        }

        public int[] ToValues()
        {
            return new[]
            {
                (int)Math.Round(ClampScale(Length) * 100f),
                (int)Math.Round(ClampScale(Thickness) * 100f),
                (R << 16) | (G << 8) | B,
                ((int)Shape & 0xFF) | (Rainbow ? 0x100 : 0),
                (int)(uint)ImageId,
                (int)(uint)(ImageId >> 32),
                ImageSize,
            };
        }

        public static PeeStyle FromValues(int[] values)
        {
            if (values == null || values.Length < 4)
            {
                return DefaultStyle;
            }

            int rgb = values[2];
            int flags = values[3];
            int shapeVal = flags & 0xFF;
            ulong imageId = 0;
            int imageSize = 0;
            if (values.Length >= 7)
            {
                imageId = (uint)values[4] | ((ulong)(uint)values[5] << 32);
                imageSize = values[6];
                if (imageSize <= 0 || imageSize > ShirtCodec.MaxBytes)
                {
                    imageId = 0;
                    imageSize = 0;
                }
            }

            return new PeeStyle
            {
                Length = ClampScale(values[0] / 100f),
                Thickness = ClampScale(values[1] / 100f),
                R = (byte)((rgb >> 16) & 0xFF),
                G = (byte)((rgb >> 8) & 0xFF),
                B = (byte)(rgb & 0xFF),
                Rainbow = (flags & 0x100) != 0,
                Shape = shapeVal >= 0 && shapeVal <= (int)PeeShape.CustomImage ? (PeeShape)shapeVal : PeeShape.Default,
                ImageId = imageId,
                ImageSize = imageSize,
            };
        }

        public static void HueToRgb(float hue, out float r, out float g, out float b)
        {
            if (float.IsNaN(hue) || float.IsInfinity(hue))
            {
                hue = 0f;
            }

            double wrapped = hue - Math.Floor(hue);
            double h = wrapped * 6.0;
            int sector = (int)Math.Floor(h) % 6;
            double f = h - Math.Floor(h);
            const float v = 1.0f;
            const float s = 0.95f;
            float p = v * (1f - s);
            float q = (float)(v * (1.0 - (s * f)));
            float t = (float)(v * (1.0 - (s * (1.0 - f))));

            switch (sector)
            {
                case 0: r = v; g = t; b = p; break;
                case 1: r = q; g = v; b = p; break;
                case 2: r = p; g = v; b = t; break;
                case 3: r = p; g = q; b = v; break;
                case 4: r = t; g = p; b = v; break;
                default: r = v; g = p; b = q; break;
            }
        }

        public bool Equals(PeeStyle other)
        {
            return Math.Abs(Length - other.Length) < 0.005f
                && Math.Abs(Thickness - other.Thickness) < 0.005f
                && R == other.R
                && G == other.G
                && B == other.B
                && Rainbow == other.Rainbow
                && Shape == other.Shape
                && ImageId == other.ImageId
                && ImageSize == other.ImageSize;
        }

        public override bool Equals(object obj)
        {
            return obj is PeeStyle && Equals((PeeStyle)obj);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)Math.Round(Length * 100f);
                hash = (hash * 397) ^ (int)Math.Round(Thickness * 100f);
                hash = (hash * 397) ^ ((R << 16) | (G << 8) | B);
                hash = (hash * 397) ^ (Rainbow ? 1 : 0);
                hash = (hash * 397) ^ (int)Shape;
                hash = (hash * 397) ^ ImageId.GetHashCode();
                hash = (hash * 397) ^ ImageSize;
                return hash;
            }
        }

        public static bool operator ==(PeeStyle left, PeeStyle right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(PeeStyle left, PeeStyle right)
        {
            return !left.Equals(right);
        }
    }
}
