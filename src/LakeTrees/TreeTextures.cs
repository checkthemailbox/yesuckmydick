using System;
using UnityEngine;

namespace LakeTrees
{
    internal static class TreeTextures
    {
        private const int BarkSize = 256;
        private const int LeafSize = 512;
        private const int QuadSize = 256;

        private struct Rng
        {
            private uint state;

            public Rng(uint seed)
            {
                state = seed;
            }

            public float Next()
            {
                state = state * 1664525u + 1013904223u;
                return (state >> 8) / 16777216f;
            }

            public float Range(float min, float max)
            {
                return min + (max - min) * Next();
            }
        }

        private static float Hash2(int x, int y, int seed)
        {
            unchecked
            {
                uint n = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
                n = (n ^ (n >> 13)) * 1274126177u;
                n = (n ^ (n >> 16)) & 0xFFFFFFu;
                return n / 16777216f;
            }
        }

        private static float PNoise(float x, float y, int px, int py, int seed)
        {
            int ix = Mathf.FloorToInt(x);
            int iy = Mathf.FloorToInt(y);
            float fx = x - ix;
            float fy = y - iy;
            float u = fx * fx * (3f - 2f * fx);
            float v = fy * fy * (3f - 2f * fy);

            int x0 = ((ix % px) + px) % px;
            int x1 = (x0 + 1) % px;
            int y0 = ((iy % py) + py) % py;
            int y1 = (y0 + 1) % py;

            float a = Hash2(x0, y0, seed);
            float b = Hash2(x1, y0, seed);
            float c = Hash2(x0, y1, seed);
            float d = Hash2(x1, y1, seed);

            float ab = a + (b - a) * u;
            float cd = c + (d - c) * u;
            return ab + (cd - ab) * v;
        }

        private static float FbmP(float u, float v, int fx, int fy, int seed)
        {
            float val = 0f;
            float amp = 0.5f;
            for (int o = 0; o < 4; o++)
            {
                int px = fx << o;
                int py = fy << o;
                val += amp * PNoise(u * px, v * py, px, py, seed + o * 17);
                amp *= 0.5f;
            }
            return val;
        }

        private static byte ToByte(float v)
        {
            if (v <= 0f) return 0;
            if (v >= 1f) return 255;
            return (byte)(v * 255f + 0.5f);
        }

        public static Texture2D MakeBark()
        {
            var pixels = new Color32[BarkSize * BarkSize];
            for (int y = 0; y < BarkSize; y++)
            {
                float v = y / (float)BarkSize;
                int row = y * BarkSize;
                for (int x = 0; x < BarkSize; x++)
                {
                    float r, g, b;
                    if (x < 86)
                    {
                        // Strip 0: Dark rough Nordic spruce & lower-pine furrowed bark
                        float u = x / 86f;
                        float warp = FbmP(u, v, 4, 4, 11) * 0.14f;
                        float ridge = FbmP(u + warp, v, 10, 4, 29);
                        float crack = FbmP(u, v, 16, 6, 43);
                        float grit = PNoise(u * 48f, v * 48f, 48, 48, 61);
                        float fis = Mathf.Max(0f, (0.44f - ridge) / 0.44f);
                        float lum = 0.25f + 0.16f * (ridge - 0.5f) + 0.09f * (crack - 0.5f) + 0.08f * (grit - 0.5f);
                        lum *= 1f - 0.52f * fis;
                        r = lum * 1.04f;
                        g = lum * 0.92f;
                        b = lum * 0.78f;

                        float moss = FbmP(u, v, 6, 8, 79);
                        if (moss > 0.69f && fis < 0.2f)
                        {
                            float t = Mathf.Min(1f, (moss - 0.69f) / 0.14f);
                            r = r * (1f - 0.35f * t) + 0.26f * t;
                            g = g * (1f - 0.35f * t) + 0.29f * t;
                            b = b * (1f - 0.35f * t) + 0.23f * t;
                        }
                    }
                    else if (x < 171)
                    {
                        // Strip 1: Scots pine weathered russet flaky upper bark
                        float u = (x - 86) / 85f;
                        float warp = FbmP(u, v, 4, 4, 101) * 0.12f;
                        float plate = FbmP(u + warp, v, 8, 5, 113);
                        float flake = FbmP(u, v, 14, 10, 127);
                        float grit = PNoise(u * 44f, v * 44f, 44, 44, 139);
                        float fis = Mathf.Max(0f, (0.40f - plate) / 0.40f);
                        float lum = 0.31f + 0.18f * (plate - 0.5f) + 0.10f * (flake - 0.5f) + 0.07f * (grit - 0.5f);
                        lum *= 1f - 0.58f * fis;
                        r = lum * 1.18f;
                        g = lum * 0.78f;
                        b = lum * 0.54f;
                    }
                    else
                    {
                        // Strip 2: Finnish silver birch bark (muted silver-grey + dark lenticels + dark knots)
                        float u = (x - 171) / 85f;
                        float baseN = FbmP(u, v, 4, 4, 211);
                        float peel = FbmP(u, v, 3, 18, 223);
                        float lent = FbmP(u, v, 5, 36, 239);
                        float grit = PNoise(u * 44f, v * 44f, 44, 44, 251);
                        float knot = FbmP(u, v, 4, 6, 263);
                        float lum = 0.48f + 0.14f * (baseN - 0.5f) + 0.07f * (peel - 0.5f) + 0.05f * (grit - 0.5f);
                        if (lent > 0.62f)
                        {
                            float t = Mathf.Min(1f, (lent - 0.62f) / 0.14f);
                            lum = lum * (1f - 0.62f * t) + 0.11f * t;
                        }
                        if (knot > 0.72f)
                        {
                            float t = Mathf.Min(1f, (knot - 0.72f) / 0.10f);
                            lum = lum * (1f - 0.76f * t) + 0.09f * t;
                        }
                        r = lum * 0.99f;
                        g = lum * 0.96f;
                        b = lum * 0.90f;
                    }

                    pixels[row + x] = new Color32(ToByte(r), ToByte(g), ToByte(b), 255);
                }
            }

            var texture = new Texture2D(BarkSize, BarkSize, TextureFormat.RGB24, true)
            {
                name = "LakeTrees bark",
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 4
            };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }

        private struct LeafCanvas
        {
            public readonly float[] R;
            public readonly float[] G;
            public readonly float[] B;
            public readonly float[] A;

            public LeafCanvas(int count)
            {
                R = new float[count];
                G = new float[count];
                B = new float[count];
                A = new float[count];
            }

            public void PutPx(int ox, int oy, int x, int y, float cr, float cg, float cb, float ca)
            {
                if (x < 2 || x >= QuadSize - 2 || y < 2 || y >= QuadSize - 2) return;
                int idx = (oy + y) * LeafSize + (ox + x);
                if (ca >= A[idx])
                {
                    R[idx] = cr;
                    G[idx] = cg;
                    B[idx] = cb;
                    A[idx] = ca;
                }
            }

            public void DrawTwig(int ox, int oy, float x0, float y0, float x1, float y1, float r0, float r1, float cr, float cg, float cb)
            {
                int steps = Mathf.CeilToInt(Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(y1 - y0)) * 1.5f) + 1;
                for (int i = 0; i <= steps; i++)
                {
                    float t = i / (float)steps;
                    float cx = x0 + (x1 - x0) * t;
                    float cy = y0 + (y1 - y0) * t;
                    float rad = r0 + (r1 - r0) * t;
                    int ir = Mathf.CeilToInt(rad);
                    int ix = (int)cx;
                    int iy = (int)cy;
                    for (int dy = -ir; dy <= ir; dy++)
                    {
                        for (int dx = -ir; dx <= ir; dx++)
                        {
                            if (dx * dx + dy * dy <= rad * rad)
                            {
                                float shade = 0.85f + 0.25f * (dx / (rad + 0.5f));
                                PutPx(ox, oy, ix + dx, iy + dy, cr * shade, cg * shade, cb * shade, 1f);
                            }
                        }
                    }
                }
            }

            public void DrawNeedle(int ox, int oy, float x0, float y0, float angle, float length, float thick,
                float r0, float g0, float b0, float r1, float g1, float b1)
            {
                float ca = Mathf.Cos(angle);
                float sa = Mathf.Sin(angle);
                int steps = Mathf.CeilToInt(length * 1.4f) + 1;
                for (int i = 0; i <= steps; i++)
                {
                    float t = i / (float)steps;
                    float cx = x0 + ca * length * t;
                    float cy = y0 + sa * length * t;
                    float rad = thick * (1f - 0.48f * t);
                    int ir = Mathf.Max(1, Mathf.CeilToInt(rad));
                    float rr = r0 + (r1 - r0) * t;
                    float gg = g0 + (g1 - g0) * t;
                    float bb = b0 + (b1 - b0) * t;
                    float r2 = rad * rad + 0.25f;
                    int ix = (int)cx;
                    int iy = (int)cy;
                    for (int dy = -ir; dy <= ir; dy++)
                    {
                        for (int dx = -ir; dx <= ir; dx++)
                        {
                            if (dx * dx + dy * dy <= r2)
                            {
                                PutPx(ox, oy, ix + dx, iy + dy, rr, gg, bb, 1f);
                            }
                        }
                    }
                }
            }

            public void DrawLeaf(int ox, int oy, float cx, float cy, float angle, float length, float width,
                float r0, float g0, float b0, float r1, float g1, float b1)
            {
                float ca = Mathf.Cos(angle);
                float sa = Mathf.Sin(angle);
                int rad = Mathf.CeilToInt(Mathf.Max(length, width)) + 1;
                int ix0 = (int)cx;
                int iy0 = (int)cy;
                float invLen = 1f / length;
                float invWid = 1f / width;
                for (int dy = -rad; dy <= rad; dy++)
                {
                    for (int dx = -rad; dx <= rad; dx++)
                    {
                        float u = (dx * ca + dy * sa) * invLen;
                        if (u < 0f || u > 1f) continue;
                        float v = (-dx * sa + dy * ca) * invWid;
                        float prof = Mathf.Pow(Mathf.Sin(u * Mathf.PI), 0.78f) * (1f - 0.30f * u);
                        float av = Mathf.Abs(v);
                        if (av <= prof)
                        {
                            float vein = av < 0.13f ? 0.90f : 1f;
                            float edge = 1f - 0.12f * (av / (prof + 1e-4f));
                            float k = vein * edge;
                            float rr = (r0 + (r1 - r0) * u) * k;
                            float gg = (g0 + (g1 - g0) * u) * k;
                            float bb = (b0 + (b1 - b0) * u) * k;
                            PutPx(ox, oy, ix0 + dx, iy0 + dy, rr, gg, bb, 1f);
                        }
                    }
                }
            }
        }

        private struct Segment
        {
            public float X0, Y0, X1, Y1, R0, R1;
        }

        private struct LeafAnchor
        {
            public float X, Y, Angle;
        }

        public static Texture2D MakeFoliage()
        {
            var canvas = new LeafCanvas(LeafSize * LeafSize);

            DrawSpruceQuad(ref canvas, 0, 0);
            DrawScotsPineQuad(ref canvas, QuadSize, 0);
            DrawDeciduousSpray(ref canvas, 0, QuadSize, 309u, 0.27f, 0.31f, 0.04f, 0.43f, 0.45f, 0.07f, 1.0f, 1.0f, 3);
            DrawDeciduousSpray(ref canvas, QuadSize, QuadSize, 409u, 0.31f, 0.39f, 0.13f, 0.49f, 0.57f, 0.21f, 0.35f, 1.08f, 3);

            // Boost RGB ~1.28x (clamped <= 0.85) so opaque means match MSC treecollection colors
            int total = LeafSize * LeafSize;
            var mask = new bool[total];
            for (int i = 0; i < total; i++)
            {
                if (canvas.A[i] > 0.5f)
                {
                    canvas.R[i] = Mathf.Min(0.85f, canvas.R[i] * 1.28f);
                    canvas.G[i] = Mathf.Min(0.85f, canvas.G[i] * 1.28f);
                    canvas.B[i] = Mathf.Min(0.85f, canvas.B[i] * 1.28f);
                    mask[i] = true;
                }
            }

            // 8-pass RGB dilation into transparent pixels for clean mipmap edges without black halos
            var nextR = new float[total];
            var nextG = new float[total];
            var nextB = new float[total];
            var nextMask = new bool[total];
            for (int pass = 0; pass < 8; pass++)
            {
                Array.Copy(canvas.R, nextR, total);
                Array.Copy(canvas.G, nextG, total);
                Array.Copy(canvas.B, nextB, total);
                Array.Copy(mask, nextMask, total);

                for (int y = 0; y < LeafSize; y++)
                {
                    int row = y * LeafSize;
                    for (int x = 0; x < LeafSize; x++)
                    {
                        int idx = row + x;
                        if (mask[idx]) continue;

                        int src = -1;
                        if (x > 0 && mask[idx - 1]) src = idx - 1;
                        else if (x + 1 < LeafSize && mask[idx + 1]) src = idx + 1;
                        else if (y > 0 && mask[idx - LeafSize]) src = idx - LeafSize;
                        else if (y + 1 < LeafSize && mask[idx + LeafSize]) src = idx + LeafSize;

                        if (src >= 0)
                        {
                            nextR[idx] = canvas.R[src];
                            nextG[idx] = canvas.G[src];
                            nextB[idx] = canvas.B[src];
                            nextMask[idx] = true;
                        }
                    }
                }

                Array.Copy(nextR, canvas.R, total);
                Array.Copy(nextG, canvas.G, total);
                Array.Copy(nextB, canvas.B, total);
                Array.Copy(nextMask, mask, total);
            }

            var pixels = new Color32[total];
            for (int i = 0; i < total; i++)
            {
                pixels[i] = new Color32(
                    ToByte(canvas.R[i]),
                    ToByte(canvas.G[i]),
                    ToByte(canvas.B[i]),
                    ToByte(canvas.A[i]));
            }

            var texture = new Texture2D(LeafSize, LeafSize, TextureFormat.RGBA32, true)
            {
                name = "LakeTrees foliage",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 4
            };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }

        private static void DrawSpruceQuad(ref LeafCanvas canvas, int ox, int oy)
        {
            var rng = new Rng(101u);
            var shoots = new System.Collections.Generic.List<Segment>(64)
            {
                new Segment { X0 = 128f, Y0 = 10f, X1 = 128f, Y1 = 242f, R0 = 3.0f, R1 = 1.0f }
            };

            for (int k = 1; k < 9; k++)
            {
                float t = k / 9.2f;
                float sy = 20f + t * 206f;
                float span = (1f - 0.88f * t) * 114f + 10f;
                for (int side = -1; side <= 1; side += 2)
                {
                    float a = Mathf.PI * 0.5f + side * (0.52f + 0.36f * (1f - t) + rng.Range(-0.08f, 0.08f));
                    float ln = span * rng.Range(0.84f, 1.06f);
                    float ex = 128f + Mathf.Cos(a) * ln;
                    float ey = sy + Mathf.Sin(a) * ln;
                    shoots.Add(new Segment { X0 = 128f, Y0 = sy, X1 = ex, Y1 = ey, R0 = 2.0f * (1f - t * 0.5f), R1 = 0.8f });

                    if (ln > 46f)
                    {
                        for (int si = 0; si < 2; si++)
                        {
                            float subT = si == 0 ? 0.38f : 0.66f;
                            float mx = 128f + (ex - 128f) * subT;
                            float my = sy + (ey - sy) * subT;
                            for (int s2 = -1; s2 <= 1; s2 += 2)
                            {
                                float sa = a + s2 * rng.Range(0.45f, 0.72f);
                                float sln = ln * (0.38f - 0.14f * subT);
                                shoots.Add(new Segment
                                {
                                    X0 = mx, Y0 = my,
                                    X1 = mx + Mathf.Cos(sa) * sln, Y1 = my + Mathf.Sin(sa) * sln,
                                    R0 = 1.2f, R1 = 0.6f
                                });
                            }
                        }
                    }
                }
            }

            for (int layer = 0; layer < 2; layer++)
            {
                if (layer == 1)
                {
                    for (int i = 0; i < shoots.Count; i++)
                    {
                        Segment s = shoots[i];
                        canvas.DrawTwig(ox, oy, s.X0, s.Y0, s.X1, s.Y1, s.R0, s.R1, 0.20f, 0.14f, 0.09f);
                    }
                }

                for (int i = 0; i < shoots.Count; i++)
                {
                    Segment s = shoots[i];
                    float dx = s.X1 - s.X0;
                    float dy = s.Y1 - s.Y0;
                    float ln = Mathf.Sqrt(dx * dx + dy * dy);
                    float baseAng = Mathf.Atan2(dy, dx);
                    int nCount = (int)(ln * (layer == 0 ? 1.10f : 1.20f));
                    for (int n = 0; n < nCount; n++)
                    {
                        float t = n / (float)Mathf.Max(1, nCount);
                        float px = s.X0 + dx * t;
                        float py = s.Y0 + dy * t;
                        float ao = (layer == 0 ? 0.76f : 1.06f) * (0.64f + 0.36f * (py / 256f));
                        for (int side = -1; side <= 1; side += 2)
                        {
                            float na = baseAng + side * rng.Range(0.32f, 0.98f);
                            float nlen = rng.Range(10.0f, 19.0f) * (1f - 0.30f * t);
                            float v = rng.Range(0.86f, 1.15f) * ao;
                            canvas.DrawNeedle(ox, oy, px, py, na, nlen, layer == 0 ? 1.45f : 1.25f,
                                0.14f * v, 0.17f * v, 0.09f * v,
                                0.27f * v, 0.32f * v, 0.18f * v);
                        }
                    }
                }
            }
        }

        private static void DrawScotsPineQuad(ref LeafCanvas canvas, int ox, int oy)
        {
            var rng = new Rng(205u);
            var twigs = new System.Collections.Generic.List<Segment>(32)
            {
                new Segment { X0 = 128f, Y0 = 10f, X1 = 124f, Y1 = 90f, R0 = 3.4f, R1 = 2.2f },
                new Segment { X0 = 124f, Y0 = 90f, X1 = 132f, Y1 = 168f, R0 = 2.2f, R1 = 1.2f }
            };
            var tufts = new System.Collections.Generic.List<Vector3>(32);

            float[] lx0 = { 125f, 126f, 128f, 129f, 131f, 132f, 132f };
            float[] ly0 = {  56f,  68f, 106f, 114f, 148f, 154f, 168f };
            float[] lx1 = {  54f, 198f,  48f, 206f,  76f, 182f, 126f };
            float[] ly1 = { 108f, 118f, 166f, 174f, 212f, 216f, 226f };

            for (int i = 0; i < lx0.Length; i++)
            {
                float x0 = lx0[i], y0 = ly0[i], x1 = lx1[i], y1 = ly1[i];
                float mx = (x0 + x1) * 0.5f + rng.Range(-10f, 10f);
                float my = (y0 + y1) * 0.5f + rng.Range(-6f, 8f);
                twigs.Add(new Segment { X0 = x0, Y0 = y0, X1 = mx, Y1 = my, R0 = 2.2f, R1 = 1.5f });
                twigs.Add(new Segment { X0 = mx, Y0 = my, X1 = x1, Y1 = y1, R0 = 1.5f, R1 = 0.9f });
                tufts.Add(new Vector3(x1, y1, 32f));
                tufts.Add(new Vector3(mx + (x1 - mx) * 0.45f, my + (y1 - my) * 0.45f, 25f));

                float ang = Mathf.Atan2(y1 - my, x1 - mx) + rng.Range(-0.65f, 0.65f);
                float sx = mx + Mathf.Cos(ang) * 42f;
                float sy = my + Mathf.Sin(ang) * 42f;
                twigs.Add(new Segment { X0 = mx, Y0 = my, X1 = sx, Y1 = sy, R0 = 1.3f, R1 = 0.8f });
                tufts.Add(new Vector3(sx, sy, 26f));
            }
            tufts.Add(new Vector3(118f, 132f, 26f));
            tufts.Add(new Vector3(144f, 142f, 25f));
            tufts.Add(new Vector3(128f, 182f, 30f));

            for (int i = 0; i < twigs.Count; i++)
            {
                Segment s = twigs[i];
                canvas.DrawTwig(ox, oy, s.X0, s.Y0, s.X1, s.Y1, s.R0, s.R1, 0.34f, 0.21f, 0.13f);
            }

            for (int layer = 0; layer < 2; layer++)
            {
                int nNeedles = layer == 0 ? 42 : 40;
                for (int ti = 0; ti < tufts.Count; ti++)
                {
                    Vector3 tuft = tufts[ti];
                    for (int i = 0; i < nNeedles; i++)
                    {
                        float a = rng.Range(0f, Mathf.PI * 2f);
                        float dist = rng.Range(0f, tuft.z * 0.50f);
                        float px = tuft.x + Mathf.Cos(a) * dist;
                        float py = tuft.y + Mathf.Sin(a) * dist;
                        float na = a + rng.Range(-0.35f, 0.35f);
                        float nlen = rng.Range(12f, 21f);
                        float ao = (layer == 0 ? 0.74f : 1.06f) * (0.68f + 0.32f * (py / 256f));
                        float v = rng.Range(0.84f, 1.16f) * ao;
                        canvas.DrawNeedle(ox, oy, px, py, na, nlen, layer == 0 ? 1.55f : 1.30f,
                            0.18f * v, 0.23f * v, 0.17f * v,
                            0.32f * v, 0.37f * v, 0.28f * v);
                    }
                }
            }
        }

        private static void DrawDeciduousSpray(ref LeafCanvas canvas, int ox, int oy, uint seed,
            float dr, float dg, float db, float br, float bg, float bb,
            float warmShift, float leafScale, int density)
        {
            var rng = new Rng(seed);
            var twigs = new System.Collections.Generic.List<Segment>(64);
            var leafPts = new System.Collections.Generic.List<LeafAnchor>(128);

            var spine = new Vector2[8];
            spine[0] = new Vector2(128f, 12f);
            float cx = 128f;
            for (int s = 1; s < 8; s++)
            {
                cx += rng.Range(-6f, 6f);
                float cy = 12f + s * 30f;
                spine[s] = new Vector2(cx, cy);
                twigs.Add(new Segment
                {
                    X0 = spine[s - 1].x, Y0 = spine[s - 1].y,
                    X1 = cx, Y1 = cy,
                    R0 = 2.4f * (1f - s * 0.09f), R1 = 2.4f * (1f - (s + 1) * 0.09f)
                });
            }

            for (int s = 1; s < 7; s++)
            {
                float bx = spine[s].x;
                float by = spine[s].y;
                float t = s / 7f;
                float maxSpan = Mathf.Sin(t * Mathf.PI) * 92f + 18f;
                for (int side = -1; side <= 1; side += 2)
                {
                    float ang = Mathf.PI * 0.5f + side * rng.Range(0.42f, 0.98f);
                    float ln = maxSpan * rng.Range(0.75f, 1.05f);
                    float ex = bx + Mathf.Cos(ang) * ln;
                    float ey = by + Mathf.Sin(ang) * ln;
                    float mx = (bx + ex) * 0.5f + rng.Range(-6f, 6f);
                    float my = (by + ey) * 0.5f + rng.Range(-4f, 6f);
                    twigs.Add(new Segment { X0 = bx, Y0 = by, X1 = mx, Y1 = my, R0 = 1.5f * (1f - t * 0.3f), R1 = 1.0f });
                    twigs.Add(new Segment { X0 = mx, Y0 = my, X1 = ex, Y1 = ey, R0 = 1.0f, R1 = 0.6f });

                    for (int si = 0; si < 2; si++)
                    {
                        float st = si == 0 ? 0.35f : 0.68f;
                        float sx = bx + (ex - bx) * st;
                        float sy = by + (ey - by) * st;
                        for (int s2 = -1; s2 <= 1; s2 += 2)
                        {
                            if (rng.Next() < 0.30f) continue;
                            float sa = ang + s2 * rng.Range(0.38f, 0.80f);
                            float sln = ln * rng.Range(0.28f, 0.45f);
                            float tex = sx + Mathf.Cos(sa) * sln;
                            float tey = sy + Mathf.Sin(sa) * sln;
                            twigs.Add(new Segment { X0 = sx, Y0 = sy, X1 = tex, Y1 = tey, R0 = 0.8f, R1 = 0.5f });
                            for (int k = 0; k < 3; k++)
                            {
                                float kt = (k + 1) / 3f;
                                leafPts.Add(new LeafAnchor { X = sx + (tex - sx) * kt, Y = sy + (tey - sy) * kt, Angle = sa });
                            }
                        }
                    }

                    for (int k = 1; k <= 4; k++)
                    {
                        float kt = k / 4f;
                        leafPts.Add(new LeafAnchor { X = bx + (ex - bx) * kt, Y = by + (ey - by) * kt, Angle = ang });
                    }
                }
            }

            Vector2 tip = spine[7];
            for (int k = 0; k < 5; k++)
            {
                leafPts.Add(new LeafAnchor { X = tip.x + rng.Range(-12f, 12f), Y = tip.y - k * 7f, Angle = Mathf.PI * 0.5f });
            }

            for (int layer = 0; layer < 2; layer++)
            {
                if (layer == 1)
                {
                    for (int i = 0; i < twigs.Count; i++)
                    {
                        Segment s = twigs[i];
                        canvas.DrawTwig(ox, oy, s.X0, s.Y0, s.X1, s.Y1, s.R0, s.R1, 0.21f, 0.16f, 0.11f);
                    }
                }

                int cnt = layer == 0 ? density : density + 1;
                for (int i = 0; i < leafPts.Count; i++)
                {
                    LeafAnchor anchor = leafPts[i];
                    for (int j = 0; j < cnt; j++)
                    {
                        float lx = anchor.X + rng.Range(-9f, 9f);
                        float ly = anchor.Y + rng.Range(-9f, 9f);
                        if (lx < 14f || lx > 242f || ly < 14f || ly > 242f) continue;

                        float la = anchor.Angle + rng.Range(-1.15f, 1.15f);
                        float llen = rng.Range(9.5f, 16.0f) * leafScale;
                        float lwid = llen * rng.Range(0.40f, 0.54f);
                        float ao = (layer == 0 ? 0.74f : 1.06f) * (0.70f + 0.30f * (ly / 256f));
                        float w = rng.Range(0f, 1f) * warmShift;
                        float v = rng.Range(0.84f, 1.16f) * ao;

                        canvas.DrawLeaf(ox, oy, lx, ly, la, llen, lwid,
                            (dr + 0.10f * w) * v, (dg + 0.06f * w) * v, (db + 0.01f * w) * v,
                            (br + 0.14f * w) * v, (bg + 0.09f * w) * v, (bb + 0.02f * w) * v);
                    }
                }
            }
        }
    }
}
