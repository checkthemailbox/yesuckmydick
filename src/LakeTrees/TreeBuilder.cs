using System.Collections.Generic;
using UnityEngine;

namespace LakeTrees
{
    internal sealed class TreeBuilder
    {
        private readonly List<Vector3> points = new List<Vector3>();
        private readonly List<Vector3> normals = new List<Vector3>();
        private readonly List<Vector4> tangents = new List<Vector4>();
        private readonly List<Vector2> uv = new List<Vector2>();
        private readonly List<int> wood = new List<int>();
        private readonly List<int> leaves = new List<int>();
        private static readonly Vector3 Up = Vector3.forward;

        public bool Full => points.Count > 58000;
        public bool Empty => points.Count == 0;

        private static Vector3 Direction(float angle)
        {
            return new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
        }

        private void Quad(List<int> faces, int a, int b, int c, int d)
        {
            faces.Add(a); faces.Add(b); faces.Add(c);
            faces.Add(a); faces.Add(c); faces.Add(d);
        }

        private float Limb(Vector3 from, Vector3 to, float r0, float r1, int sides, int barkStrip, float vStart, Quaternion worldRot)
        {
            float u0 = barkStrip == 0 ? 0.02f : barkStrip == 1 ? 0.355f : 0.69f;
            float u1 = barkStrip == 0 ? 0.315f : barkStrip == 1 ? 0.645f : 0.98f;
            Vector3 diff = to - from;
            float len = diff.magnitude;
            Vector3 axis = len > 1e-5f ? diff / len : Up;
            Vector3 side = Vector3.Cross(axis, Mathf.Abs(axis.z) > 0.9f ? Vector3.right : Up).normalized;
            Vector3 across = Vector3.Cross(axis, side);
            float vEnd = vStart + len / Mathf.Max(0.35f, r0 * 7.5f);

            for (int i = 0; i <= sides; i++)
            {
                float frac = i / (float)sides;
                float a = frac * Mathf.PI * 2f;
                Vector3 n = side * Mathf.Cos(a) + across * Mathf.Sin(a);
                Vector3 wn = (worldRot * n).normalized;
                int at = points.Count;

                points.Add(from + n * r0);
                points.Add(to + n * r1);
                normals.Add(n);
                normals.Add(n);
                var tan = new Vector4(wn.x, wn.y, wn.z, -1f);
                tangents.Add(tan);
                tangents.Add(tan);

                float u = u0 + (u1 - u0) * frac;
                uv.Add(new Vector2(u, vStart));
                uv.Add(new Vector2(u, vEnd));
                if (i != 0) Quad(wood, at - 2, at, at + 1, at - 1);
            }

            return vEnd;
        }

        private void AddLeafVertex(Vector3 pos, Vector2 texCoord, float tipAo, Vector3 crownCenter, float invCrownR, Quaternion worldRot)
        {
            Vector3 rel = pos - crownCenter;
            float dist = rel.magnitude;
            Vector3 radial = dist > 1e-4f ? rel / dist : Up;
            Vector3 locN = (radial * 0.72f + Up * 0.55f).normalized;
            Vector3 wn = (worldRot * locN).normalized;
            float ao = Mathf.Clamp((dist * invCrownR - 0.50f) * 1.1f + tipAo * 0.35f + (rel.z * invCrownR) * 0.25f, -0.95f, 0.95f);

            points.Add(pos);
            normals.Add(locN);
            tangents.Add(new Vector4(wn.x, wn.y, wn.z, ao));
            uv.Add(texCoord);
        }

        private void LeafCard(Vector3 origin, Vector3 forward, Vector3 right, float length, float halfW, float bend,
            int quadId, Vector3 crownCenter, float crownR, Quaternion worldRot, bool flipU, bool arched)
        {
            float qx = (quadId & 1) * 0.5f;
            float qy = ((quadId >> 1) & 1) * 0.5f;
            const float pad = 0.008f;
            float uL = qx + pad;
            float uR = qx + 0.5f - pad;
            if (flipU)
            {
                float tmp = uL;
                uL = uR;
                uR = tmp;
            }
            float vB = qy + pad;
            float vM = qy + 0.25f;
            float vT = qy + 0.5f - pad;

            float invCrownR = 1f / Mathf.Max(0.5f, crownR);
            Vector3 cardUp = Vector3.Cross(right, forward).normalized;
            Vector3 pB = origin;
            Vector3 pT = origin + forward * length - cardUp * (arched ? bend * 0.45f : 0f);
            int k = points.Count;

            if (arched)
            {
                Vector3 pM = origin + forward * (length * 0.52f) + cardUp * (bend * 0.55f);
                AddLeafVertex(pB - right * (halfW * 0.80f), new Vector2(uL, vB), -0.65f, crownCenter, invCrownR, worldRot);
                AddLeafVertex(pB + right * (halfW * 0.80f), new Vector2(uR, vB), -0.65f, crownCenter, invCrownR, worldRot);
                AddLeafVertex(pM - right * halfW, new Vector2(uL, vM), 0.15f, crownCenter, invCrownR, worldRot);
                AddLeafVertex(pM + right * halfW, new Vector2(uR, vM), 0.15f, crownCenter, invCrownR, worldRot);
                AddLeafVertex(pT - right * (halfW * 0.85f), new Vector2(uL, vT), 0.75f, crownCenter, invCrownR, worldRot);
                AddLeafVertex(pT + right * (halfW * 0.85f), new Vector2(uR, vT), 0.75f, crownCenter, invCrownR, worldRot);
                Quad(leaves, k + 0, k + 1, k + 3, k + 2);
                Quad(leaves, k + 2, k + 3, k + 5, k + 4);
            }
            else
            {
                AddLeafVertex(pB - right * (halfW * 0.82f), new Vector2(uL, vB), -0.65f, crownCenter, invCrownR, worldRot);
                AddLeafVertex(pB + right * (halfW * 0.82f), new Vector2(uR, vB), -0.65f, crownCenter, invCrownR, worldRot);
                AddLeafVertex(pT - right * (halfW * 0.85f), new Vector2(uL, vT), 0.75f, crownCenter, invCrownR, worldRot);
                AddLeafVertex(pT + right * (halfW * 0.85f), new Vector2(uR, vT), 0.75f, crownCenter, invCrownR, worldRot);
                Quad(leaves, k + 0, k + 1, k + 3, k + 2);
            }
        }

        private void CrossedCluster(Vector3 origin, Vector3 forward, float length, float halfW, float bend,
            int quadId, Vector3 crownCenter, float crownR, Quaternion worldRot, float rollSeed, bool arched)
        {
            Vector3 fwd = forward.normalized;
            Vector3 refVec = Mathf.Abs(fwd.z) > 0.92f ? Vector3.right : Up;
            Vector3 r1 = Vector3.Cross(fwd, refVec).normalized;
            Vector3 u1 = Vector3.Cross(r1, fwd);
            float a1 = 0.25f * Mathf.Sin(rollSeed);
            float a2 = a1 + 1.15f;
            Vector3 right1 = r1 * Mathf.Cos(a1) + u1 * Mathf.Sin(a1);
            Vector3 right2 = r1 * Mathf.Cos(a2) + u1 * Mathf.Sin(a2);

            LeafCard(origin, fwd, right1, length, halfW, bend, quadId, crownCenter, crownR, worldRot, false, arched);
            LeafCard(origin + fwd * (length * 0.05f), fwd, right2, length * 0.96f, halfW * 0.95f, bend * 0.7f, quadId, crownCenter, crownR, worldRot, true, arched);
        }

        public void Add(Tree tree, Quaternion worldRot)
        {
            float height = tree.Height;
            float r = tree.Radius * 0.88f;
            float angle = tree.Index * 1.6180339f;
            float u = tree.Min.x;
            float v = tree.Min.y;

            bool sapling = u > 0.48f;
            bool spruce = !sapling && ((u > 0.38f && v > 0.65f) || (u > 0.148f && u < 0.20f && v < 0.10f));
            bool pine = !sapling && !spruce && (
                (u < 0.01f && v < 0.10f) ||
                (u > 0.12f && u < 0.148f && v > 0.30f) ||
                (u > 0.38f && u < 0.42f && v > 0.30f && v < 0.65f));
            bool birch = !sapling && !spruce && !pine && ((u < 0.02f && v > 0.30f) || (u > 0.38f && v < 0.10f));

            if (sapling)
                BuildSapling(tree.Base, height, r, angle, worldRot);
            else if (spruce)
                BuildSpruce(tree.Base, height, r, angle, worldRot);
            else if (pine)
                BuildScotsPine(tree.Base, height, r, angle, worldRot);
            else if (birch)
                BuildSilverBirch(tree.Base, height, r, angle, worldRot);
            else
                BuildDeciduous(tree.Base, height, r, angle, worldRot);
        }

        private void BuildSpruce(Vector3 basePos, float height, float r, float angle, Quaternion worldRot)
        {
            Vector3 lean = Direction(angle) * (0.04f * r);
            float thick = Mathf.Clamp(height * 0.015f, 0.08f, 0.24f);
            Vector3 crownCenter = basePos + Up * (height * 0.48f);
            float crownR = Mathf.Max(r, height * 0.35f);

            Vector3 p0 = basePos - Up * 0.30f;
            Vector3 p1 = basePos + Up * (height * 0.12f);
            Vector3 p2 = basePos + Up * (height * 0.56f) + lean * 0.4f;
            Vector3 p3 = basePos + Up * (height * 0.96f) + lean;
            float vs = Limb(p0, p1, thick * 1.32f, thick * 0.92f, 6, 0, 0f, worldRot);
            vs = Limb(p1, p2, thick * 0.92f, thick * 0.45f, 6, 0, vs, worldRot);
            Limb(p2, p3, thick * 0.45f, 0.02f, 5, 0, vs, worldRot);

            const int whorls = 12;
            for (int w = 0; w < whorls; w++)
            {
                float t = w / (float)(whorls - 1);
                float hz = 0.10f + t * 0.80f;
                Vector3 origin = basePos + Up * (height * hz) + lean * hz;
                float cone = 1f - 0.78f * Mathf.Pow(t, 1.12f);
                int nBoughs = w < 5 ? 6 : (w < 9 ? 5 : 4);
                for (int b = 0; b < nBoughs; b++)
                {
                    float phi = angle + w * 0.82f + b * (Mathf.PI * 2f / nBoughs) + 0.18f * Mathf.Sin(w * 2.7f + b * 2.1f);
                    Vector3 outward = Direction(phi);
                    float blen = Mathf.Max(0.75f, r * cone * (0.94f + 0.16f * Mathf.Sin(phi * 3.7f + w)));
                    float droop = -0.34f * (1f - t) + 0.12f * t;
                    Vector3 fwd = (outward + Up * droop).normalized;
                    Vector3 right = Vector3.Cross(fwd, Up).normalized;
                    float hw = blen * (0.58f + 0.10f * (1f - t));

                    LeafCard(origin - outward * 0.15f, fwd, right, blen * 1.18f, hw, blen * 0.22f, 0, crownCenter, crownR, worldRot, (b & 1) == 0, true);
                    Vector3 rTilt = (right * 0.42f + Up * 0.91f).normalized;
                    LeafCard(origin - outward * 0.05f, fwd, rTilt, blen * 0.98f, hw * 0.78f, blen * 0.14f, 0, crownCenter, crownR, worldRot, (b & 1) != 0, false);
                }
            }

            float spireH = Mathf.Max(1.6f, height * 0.24f);
            Vector3 spireO = basePos + Up * (height * 0.78f) + lean * 0.86f;
            CrossedCluster(spireO, Up, spireH, spireH * 0.42f, 0.06f, 0, crownCenter, crownR, worldRot, angle, true);
        }

        private void BuildScotsPine(Vector3 basePos, float height, float r, float angle, Quaternion worldRot)
        {
            Vector3 lean = Direction(angle) * (0.04f * r);
            float thick = Mathf.Clamp(height * 0.015f, 0.09f, 0.26f);
            float crownStart = height > 11f ? 0.44f : 0.35f;
            Vector3 crownCenter = basePos + Up * (height * (crownStart + (1f - crownStart) * 0.52f));
            float crownR = Mathf.Max(r, height * 0.36f);

            Vector3 midBend = Direction(angle + 1.2f) * (0.09f * r);
            Vector3 p0 = basePos - Up * 0.30f;
            Vector3 p1 = basePos + Up * (height * 0.14f);
            Vector3 p2 = basePos + Up * (height * crownStart) + midBend * 0.7f;
            Vector3 p3 = basePos + Up * (height * 0.72f) + midBend + lean * 0.6f;
            Vector3 p4 = basePos + Up * (height * 0.92f) + lean;

            float vs = Limb(p0, p1, thick * 1.35f, thick * 0.96f, 6, 0, 0f, worldRot);
            vs = Limb(p1, p2, thick * 0.96f, thick * 0.72f, 6, 0, vs, worldRot);
            vs = Limb(p2, p3, thick * 0.72f, thick * 0.42f, 6, 1, vs, worldRot);
            Limb(p3, p4, thick * 0.42f, 0.04f, 5, 1, vs, worldRot);

            const int nLimbs = 18;
            for (int i = 0; i < nLimbs; i++)
            {
                float t = i / (float)(nLimbs - 1);
                float hz = crownStart + t * (0.91f - crownStart);
                Vector3 org;
                if (hz < 0.72f)
                {
                    float lt = (hz - crownStart) / Mathf.Max(0.01f, 0.72f - crownStart);
                    org = Vector3.Lerp(p2, p3, lt);
                }
                else
                {
                    float lt = (hz - 0.72f) / 0.20f;
                    org = Vector3.Lerp(p3, p4, lt);
                }

                float phi = angle + i * 2.399963f;
                Vector3 outward = Direction(phi);
                float spread = Mathf.Sin((0.18f + 0.78f * t) * Mathf.PI) * 0.88f + 0.28f;
                float reach = r * spread * (0.78f + 0.24f * Mathf.Sin(phi * 3.3f + i));
                float rise = height * (0.03f + 0.08f * t);
                Vector3 tip = org + outward * reach + Up * rise;

                if (i % 3 != 2)
                {
                    Limb(org, Vector3.Lerp(org, tip, 0.72f), thick * (0.34f - 0.15f * t), 0.025f, 4, 1, 0f, worldRot);
                }

                Vector3 clO = Vector3.Lerp(org, tip, 0.40f);
                Vector3 fwd = (tip - clO + Up * (0.14f * reach)).normalized;
                float clLen = Mathf.Max(1.6f, reach * 0.96f);
                CrossedCluster(clO, fwd, clLen, clLen * 0.66f, clLen * 0.16f, 1, crownCenter, crownR, worldRot, phi, true);
            }

            for (int j = 0; j < 4; j++)
            {
                float phi = angle + j * 1.571f;
                Vector3 outward = Direction(phi);
                float clLen = Mathf.Max(1.6f, r * 0.74f);
                Vector3 fwd = (outward * 0.50f + Up * 0.86f).normalized;
                CrossedCluster(p4 - Up * (height * 0.07f), fwd, clLen, clLen * 0.66f, clLen * 0.14f, 1, crownCenter, crownR, worldRot, phi + 1f, true);
            }
        }

        private void BuildSilverBirch(Vector3 basePos, float height, float r, float angle, Quaternion worldRot)
        {
            Vector3 lean = Direction(angle) * (0.04f * r);
            float thick = Mathf.Clamp(height * 0.013f, 0.07f, 0.22f);
            Vector3 crownCenter = basePos + Up * (height * 0.58f);
            float crownR = Mathf.Max(r, height * 0.36f);

            Vector3 bend = Direction(angle + 0.8f) * (0.08f * r);
            Vector3 p0 = basePos - Up * 0.30f;
            Vector3 p1 = basePos + Up * (height * 0.14f);
            Vector3 p2 = basePos + Up * (height * 0.44f) + bend * 0.5f;
            Vector3 p3 = basePos + Up * (height * 0.74f) + bend + lean * 0.5f;
            Vector3 p4 = basePos + Up * (height * 0.94f) + lean;

            float vs = Limb(p0, p1, thick * 1.32f, thick * 0.90f, 6, 0, 0f, worldRot);
            vs = Limb(p1, p2, thick * 0.90f, thick * 0.66f, 6, 2, vs, worldRot);
            vs = Limb(p2, p3, thick * 0.66f, thick * 0.35f, 5, 2, vs, worldRot);
            Limb(p3, p4, thick * 0.35f, 0.02f, 4, 2, vs, worldRot);

            Vector3 fDir = Direction(angle + 2.4f);
            Vector3 fTip = p2 + fDir * (r * 0.36f) + Up * (height * 0.38f);
            Limb(p2, fTip, thick * 0.44f, 0.02f, 4, 2, 0f, worldRot);

            const int nCl = 26;
            for (int i = 0; i < nCl; i++)
            {
                float t = i / (float)(nCl - 1);
                float hz = 0.22f + t * 0.70f;
                Vector3 org = basePos + Up * (height * hz) + bend * Mathf.Sin(hz * Mathf.PI);
                float phi = angle + i * 2.399963f;
                Vector3 outward = Direction(phi);
                float dt = (t - 0.36f) / 0.68f;
                float spread = Mathf.Sqrt(Mathf.Max(0.08f, 1f - dt * dt));
                float reach = r * spread * (0.84f + 0.18f * Mathf.Sin(phi * 4.1f));
                float rise = height * (0.04f + 0.06f * (1f - t));
                Vector3 tip = org + outward * reach + Up * rise;

                if (i % 3 == 0 && t < 0.72f)
                {
                    Limb(org, Vector3.Lerp(org, tip, 0.65f), thick * 0.26f * (1f - t * 0.6f), 0.015f, 3, 2, 0f, worldRot);
                }

                Vector3 clO = Vector3.Lerp(org, tip, 0.22f);
                Vector3 fwd = (tip - clO - Up * (0.14f * reach)).normalized;
                float clLen = Mathf.Max(1.6f, reach * 1.15f);
                CrossedCluster(clO, fwd, clLen, clLen * 0.64f, clLen * 0.24f, 2, crownCenter, crownR, worldRot, phi, true);
            }

            for (int j = 0; j < 2; j++)
            {
                float phi = angle + j * Mathf.PI;
                Vector3 fwd = (Up + Direction(phi) * 0.22f).normalized;
                CrossedCluster(p4 - Up * (height * 0.12f), fwd, Mathf.Max(1.8f, height * 0.20f), Mathf.Max(1.1f, r * 0.44f), 0.15f, 2, crownCenter, crownR, worldRot, phi, true);
            }
        }

        private void BuildDeciduous(Vector3 basePos, float height, float r, float angle, Quaternion worldRot)
        {
            Vector3 lean = Direction(angle) * (0.04f * r);
            float thick = Mathf.Clamp(height * 0.015f, 0.08f, 0.24f);
            Vector3 crownCenter = basePos + Up * (height * 0.58f);
            float crownR = Mathf.Max(r, height * 0.38f);

            Vector3 p0 = basePos - Up * 0.30f;
            Vector3 p1 = basePos + Up * (height * 0.25f);
            Vector3 p2 = basePos + Up * (height * 0.56f) + lean * 0.5f;
            float vs = Limb(p0, p1, thick * 1.35f, thick * 0.88f, 6, 0, 0f, worldRot);
            Limb(p1, p2, thick * 0.88f, thick * 0.42f, 5, 0, vs, worldRot);

            const int nMain = 5;
            for (int m = 0; m < nMain; m++)
            {
                float mPhi = angle + m * (Mathf.PI * 2f / nMain) + 0.22f * Mathf.Sin(m * 2.1f);
                Vector3 mOut = Direction(mPhi);
                Vector3 startP = (m & 1) == 0 ? Vector3.Lerp(p1, p2, 0.70f) : p2;
                Vector3 endP = startP + mOut * (r * (0.56f + 0.12f * (m & 1))) + Up * (height * (0.28f + 0.05f * (m & 1)));
                Limb(startP, endP, thick * 0.45f, 0.03f, 4, 0, 0f, worldRot);

                for (int s = 0; s < 4; s++)
                {
                    float st = 0.26f + s * 0.22f;
                    Vector3 so = Vector3.Lerp(startP, endP, st);
                    float sPhi = mPhi + (s - 1.5f) * 0.75f;
                    Vector3 sOut = Direction(sPhi);
                    Vector3 fwd = (sOut * 0.78f + Up * (0.34f + 0.14f * s)).normalized;
                    float clLen = Mathf.Max(1.7f, r * (0.68f + 0.08f * (1f - st)));
                    CrossedCluster(so, fwd, clLen, clLen * 0.66f, clLen * 0.18f, 2, crownCenter, crownR, worldRot, sPhi, true);
                }
            }

            for (int j = 0; j < 5; j++)
            {
                float phi = angle + j * 1.256f + 0.4f;
                Vector3 fwd = (Direction(phi) * 0.42f + Up * 0.90f).normalized;
                float clLen = Mathf.Max(1.8f, r * 0.74f);
                CrossedCluster(p2 + Up * (height * 0.10f), fwd, clLen, clLen * 0.66f, clLen * 0.16f, 2, crownCenter, crownR, worldRot, phi, true);
            }
        }

        private void BuildSapling(Vector3 basePos, float height, float r, float angle, Quaternion worldRot)
        {
            float thick = Mathf.Clamp(height * 0.011f, 0.025f, 0.075f);
            Vector3 crownCenter = basePos + Up * (height * 0.55f);
            float crownR = Mathf.Max(r, height * 0.35f);

            Vector3 bend = Direction(angle + 1.0f) * (0.07f * r);
            Vector3 p0 = basePos - Up * 0.20f;
            Vector3 p1 = basePos + Up * (height * 0.38f) + bend * 0.5f;
            Vector3 p2 = basePos + Up * (height * 0.86f) + bend;
            float vs = Limb(p0, p1, thick * 1.25f, thick * 0.62f, 5, 0, 0f, worldRot);
            Limb(p1, p2, thick * 0.62f, 0.012f, 4, 0, vs, worldRot);

            int nCl = height < 4.5f ? 10 : 13;
            for (int i = 0; i < nCl; i++)
            {
                float t = i / (float)(nCl - 1);
                float hz = 0.18f + t * 0.68f;
                Vector3 org = basePos + Up * (height * hz) + bend * hz;
                float phi = angle + i * 2.399963f;
                Vector3 outward = Direction(phi);
                float spread = Mathf.Sin((0.18f + 0.78f * t) * Mathf.PI) * 0.85f + 0.26f;
                float clLen = Mathf.Max(0.75f, r * spread * 1.30f);
                Vector3 fwd = (outward * 0.74f + Up * (0.40f + 0.20f * t)).normalized;
                CrossedCluster(org - outward * 0.08f, fwd, clLen, clLen * 0.64f, clLen * 0.16f, 3, crownCenter, crownR, worldRot, phi, false);
            }

            CrossedCluster(p2 - Up * (height * 0.14f), Up, Mathf.Max(0.8f, height * 0.28f), Mathf.Max(0.45f, r * 0.48f), 0.08f, 3, crownCenter, crownR, worldRot, angle, false);
        }

        public MeshFilter Finish(MeshRenderer source, Material[] materials)
        {
            var mesh = new Mesh
            {
                name = "LakeTrees grove",
                vertices = points.ToArray(),
                normals = normals.ToArray(),
                tangents = tangents.ToArray(),
                uv = uv.ToArray(),
                subMeshCount = 2
            };
            mesh.SetTriangles(wood.ToArray(), 0);
            mesh.SetTriangles(leaves.ToArray(), 1);
            mesh.RecalculateBounds();

            var tile = new GameObject("LakeTrees grove") { layer = source.gameObject.layer };
            tile.transform.SetParent(source.transform, false);
            var filter = tile.AddComponent<MeshFilter>();
            filter.sharedMesh = mesh;
            var renderer = tile.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = materials;
            renderer.shadowCastingMode = source.shadowCastingMode;
            renderer.receiveShadows = source.receiveShadows;

            points.Clear();
            normals.Clear();
            tangents.Clear();
            uv.Clear();
            wood.Clear();
            leaves.Clear();
            return filter;
        }
    }
}
