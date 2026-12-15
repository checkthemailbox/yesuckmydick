using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LakeTrees
{
    internal struct Tree
    {
        public int Index;
        public Vector3 Base;
        public float Height, Radius;
        public Vector2 Min, Max;
    }

    internal sealed class Stand
    {
        private const int Cell = 32;
        private readonly MeshFilter filter;
        private readonly MeshRenderer source;
        private readonly Mesh original;
        private readonly Material[] materials;
        private readonly int[] indices;
        private readonly int[] visible;
        private readonly Dictionary<int, List<Tree>> grid = new Dictionary<int, List<Tree>>();
        private readonly Dictionary<int, List<MeshFilter>> loaded = new Dictionary<int, List<MeshFilter>>();
        private readonly List<int> remove = new List<int>();
        private Mesh distant;
        private Vector2 last;
        private int lastRange;
        public int Count { get; private set; }

        public Stand(MeshFilter filter, MeshRenderer source, Material bark, Material foliage)
        {
            this.filter = filter;
            this.source = source;
            materials = new[] { bark, foliage };
            original = filter.sharedMesh;
            indices = original.triangles;
            visible = (int[])indices.Clone();
            Vector3[] v = original.vertices;
            Vector2[] uv = original.uv;
            if (uv.Length != v.Length) return;
            for (int i = 0; i + 11 < indices.Length; i += 6)
            {
                // Each imported tree is two intersecting quads. Their intersection, not
                // the centre of the transparent image, is where the original trunk stood.
                int a = indices[i], b = indices[i + 1], c = indices[i + 2], d = indices[i + 4];
                int e = indices[i + 6], f = indices[i + 7], g = indices[i + 8], h = indices[i + 10];
                if (indices[i + 3] != a || indices[i + 5] != b || indices[i + 9] != e || indices[i + 11] != f) continue;
                Vector3 p = (v[a] + v[c]) * .5f, q = (v[e] + v[g]) * .5f;
                Vector3 axis = (v[b] + v[d]) * .5f - p;
                Vector3 other = (v[f] + v[h]) * .5f - q;
                float height = Mathf.Abs(v[a].z - v[c].z);
                float width = axis.magnitude;
                if (width < .5f || height < 1f || height > 32f || Mathf.Abs(axis.z) > .15f * height ||
                    Mathf.Abs(uv[a].x - uv[e].x) > .005f || Mathf.Abs(uv[a].x - uv[b].x) < .04f ||
                    (p + axis * .5f - q - other * .5f).sqrMagnitude > width * width * .09f) continue;
                float det = axis.x * other.y - axis.y * other.x;
                if (Mathf.Abs(det) < width * width * .65f) continue;
                float t = ((q.x - p.x) * other.y - (q.y - p.y) * other.x) / det;
                if (t < .2f || t > .8f) continue;
                Vector3 foot = p + axis * t;
                foot.z -= height * .5f;
                int key = Key(Mathf.FloorToInt(foot.x / Cell), Mathf.FloorToInt(foot.y / Cell));
                List<Tree> group;
                if (!grid.TryGetValue(key, out group)) grid.Add(key, group = new List<Tree>());
                group.Add(new Tree { Index = i, Base = foot, Height = height, Radius = width * .5f,
                    Min = Vector2.Min(uv[a], uv[b]), Max = Vector2.Max(uv[a], uv[b]) });
                Count++;
                i += 6;
            }
        }

        private static int Key(int x, int y) { return (x << 16) | (y & 65535); }

        public bool Refresh(Vector3 eye, int range, TreeBuilder builder)
        {
            Vector2 point = new Vector2(eye.x, eye.y);
            if (range == lastRange && (point - last).sqrMagnitude < 36f) return false;
            lastRange = range;
            last = point;
            float reach = (source.enabled ? range : 0) * (filter.name.StartsWith("TREES_SMALL") ? .6f : 1f);
            remove.Clear();
            foreach (var pair in loaded)
            {
                float x = ((pair.Key >> 16) + .5f) * Cell - eye.x;
                float y = ((short)pair.Key + .5f) * Cell - eye.y;
                if (reach == 0 || x*x + y*y > (reach + 18) * (reach + 18)) remove.Add(pair.Key);
            }
            foreach (int key in remove)
            {
                foreach (Tree tree in grid[key]) System.Array.Copy(indices, tree.Index, visible, tree.Index, 12);
                Unload(loaded[key]);
                loaded.Remove(key);
            }
            bool changed = remove.Count > 0;
            Quaternion worldRot = source.transform.rotation;
            for (int x = Mathf.FloorToInt((eye.x - reach) / Cell); x <= (eye.x + reach) / Cell; x++)
            for (int y = Mathf.FloorToInt((eye.y - reach) / Cell); y <= (eye.y + reach) / Cell; y++)
            {
                float dx = (x + .5f) * Cell - eye.x, dy = (y + .5f) * Cell - eye.y;
                if (dx*dx + dy*dy >= reach * reach) continue;
                int key = Key(x, y);
                List<Tree> group;
                if (loaded.ContainsKey(key) || !grid.TryGetValue(key, out group)) continue;
                var pieces = new List<MeshFilter>();
                loaded.Add(key, pieces);
                foreach (Tree tree in group)
                {
                    builder.Add(tree, worldRot);
                    System.Array.Clear(visible, tree.Index, 12);
                    if (builder.Full) pieces.Add(builder.Finish(source, materials));
                }
                if (!builder.Empty) pieces.Add(builder.Finish(source, materials));
                changed = true;
            }
            if (!changed) return false;
            if (distant == null)
            {
                distant = Object.Instantiate(original) as Mesh;
                distant.MarkDynamic();
                filter.sharedMesh = distant;
            }
            distant.triangles = visible;
            distant.bounds = original.bounds;
            return true;
        }

        private static void Unload(List<MeshFilter> pieces)
        {
            foreach (MeshFilter part in pieces)
            {
                if (part == null) continue;
                Object.Destroy(part.sharedMesh);
                Object.Destroy(part.gameObject);
            }
        }

        public void Restore()
        {
            if (filter != null && distant != null && filter.sharedMesh == distant) filter.sharedMesh = original;
            if (distant != null) Object.Destroy(distant);
            foreach (var pair in loaded) Unload(pair.Value);
        }
    }
}
