using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace SummerSync.Unity.Assets
{
    internal enum SsmMaterialKind : byte
    {
        MatteMetal = 0,
        BluedSteel = 1,
        Wood = 2,
        Polymer = 3,
        Brass = 4,
        PaintUpper = 5,
        PaintLower = 6,
        Chrome = 7,
        Glass = 8,
        InteriorLeather = 9,
        InteriorWood = 10,
        Headlight = 11,
        Taillight = 12,
        RubberTire = 13,
        EmissiveFlash = 14,
    }

    internal sealed class SsmPartData
    {
        public string Name;
        public SsmMaterialKind MaterialKind;
        public Color32 Color;
        public Vector3 Pivot;
        public Vector3[] Vertices;
        public Vector3[] Normals;
        public Vector2[] Uvs;
        public int[] Triangles;
        public Mesh CachedMesh;
    }

    internal sealed class SsmAsset
    {
        public string ResourceName;
        public SsmPartData[] Parts;

        public SsmPartData FindPart(string name)
        {
            if (Parts == null) return null;
            for (int i = 0; i < Parts.Length; i++)
            {
                if (Parts[i].Name == name) return Parts[i];
            }

            return null;
        }
    }

    /// <summary>
    /// Loads embedded Blender-exported .ssmesh assets into Unity 5.0 Meshes and GameObjects with
    /// authentic My Summer Car matte/specular shading and procedural grain textures.
    /// </summary>
    internal static class MeshBundle
    {
        private static readonly Dictionary<string, SsmAsset> Cache = new Dictionary<string, SsmAsset>();
        private static Texture2D woodTex;
        private static Texture2D metalTex;
        private static Texture2D paintTex;
        private static Texture2D leatherTex;
        private static Shader diffuseShader;
        private static Shader specularShader;
        private static Shader transparentShader;
        private static Shader unlitShader;

        public static SsmAsset Load(string resourceName)
        {
            if (string.IsNullOrEmpty(resourceName))
            {
                return null;
            }

            SsmAsset cached;
            if (Cache.TryGetValue(resourceName, out cached))
            {
                return cached;
            }

            Assembly asm = typeof(MeshBundle).Assembly;
            using (Stream stream = asm.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                {
                    return null;
                }

                using (var reader = new BinaryReader(stream, Encoding.UTF8))
                {
                    byte[] magic = reader.ReadBytes(4);
                    if (magic.Length != 4 || magic[0] != (byte)'S' || magic[1] != (byte)'S' || magic[2] != (byte)'M' || magic[3] != (byte)'S')
                    {
                        return null;
                    }

                    byte version = reader.ReadByte();
                    if (version != 1)
                    {
                        return null;
                    }

                    ushort partCount = reader.ReadUInt16();
                    var parts = new SsmPartData[partCount];
                    for (int p = 0; p < partCount; p++)
                    {
                        ushort nameLen = reader.ReadUInt16();
                        string name = Encoding.UTF8.GetString(reader.ReadBytes(nameLen));
                        var matKind = (SsmMaterialKind)reader.ReadByte();
                        byte r = reader.ReadByte();
                        byte g = reader.ReadByte();
                        byte b = reader.ReadByte();
                        byte a = reader.ReadByte();
                        float px = reader.ReadSingle();
                        float py = reader.ReadSingle();
                        float pz = reader.ReadSingle();
                        ushort vertCount = reader.ReadUInt16();
                        uint indexCount = reader.ReadUInt32();

                        var verts = new Vector3[vertCount];
                        for (int i = 0; i < vertCount; i++)
                        {
                            verts[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        }

                        var norms = new Vector3[vertCount];
                        for (int i = 0; i < vertCount; i++)
                        {
                            norms[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        }

                        var uvs = new Vector2[vertCount];
                        for (int i = 0; i < vertCount; i++)
                        {
                            uvs[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                        }

                        var tris = new int[indexCount];
                        for (int i = 0; i < indexCount; i++)
                        {
                            tris[i] = reader.ReadUInt16();
                        }

                        parts[p] = new SsmPartData
                        {
                            Name = name,
                            MaterialKind = matKind,
                            Color = new Color32(r, g, b, a),
                            Pivot = new Vector3(px, py, pz),
                            Vertices = verts,
                            Normals = norms,
                            Uvs = uvs,
                            Triangles = tris,
                        };
                    }

                    var asset = new SsmAsset
                    {
                        ResourceName = resourceName,
                        Parts = parts,
                    };
                    Cache[resourceName] = asset;
                    return asset;
                }
            }
        }

        public static Mesh GetUnityMesh(SsmPartData part)
        {
            if (part == null) return null;
            if (part.CachedMesh != null) return part.CachedMesh;

            var mesh = new Mesh();
            mesh.name = part.Name;
            mesh.vertices = part.Vertices;
            mesh.normals = part.Normals;
            mesh.uv = part.Uvs;
            mesh.triangles = part.Triangles;
            mesh.RecalculateBounds();
            part.CachedMesh = mesh;
            return mesh;
        }

        public static GameObject InstantiatePart(
            SsmPartData part,
            Transform parent,
            bool usePivotOffset,
            bool castShadows)
        {
            var go = new GameObject(part.Name);
            go.transform.parent = parent;
            go.transform.localPosition = usePivotOffset ? part.Pivot : Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            if (part.Vertices != null && part.Vertices.Length > 0 && part.Triangles != null && part.Triangles.Length > 0)
            {
                MeshFilter mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = GetUnityMesh(part);

                MeshRenderer mr = go.AddComponent<MeshRenderer>();
                mr.material = CreateMaterial(part.MaterialKind, part.Color);
                mr.shadowCastingMode = castShadows
                    ? UnityEngine.Rendering.ShadowCastingMode.On
                    : UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = true;
            }

            return go;
        }

        public static Dictionary<string, Transform> InstantiateAll(
            SsmAsset asset,
            Transform parent,
            bool castShadows,
            string[] excludeNames)
        {
            var map = new Dictionary<string, Transform>();
            if (asset == null || asset.Parts == null) return map;

            for (int i = 0; i < asset.Parts.Length; i++)
            {
                SsmPartData part = asset.Parts[i];
                if (excludeNames != null && Array.IndexOf(excludeNames, part.Name) >= 0)
                {
                    continue;
                }

                GameObject go = InstantiatePart(part, parent, true, castShadows);
                map[part.Name] = go.transform;
            }

            return map;
        }

        public static Material CreateMaterial(SsmMaterialKind kind, Color32 baseColor)
        {
            EnsureShadersAndTextures();
            Color col = baseColor;

            Material mat;
            switch (kind)
            {
                case SsmMaterialKind.EmissiveFlash:
                    mat = new Material(unlitShader ?? diffuseShader);
                    mat.color = col;
                    return mat;

                case SsmMaterialKind.Glass:
                    mat = new Material(transparentShader ?? diffuseShader);
                    mat.color = new Color(col.r, col.g, col.b, Mathf.Clamp(col.a, 0.25f, 0.55f));
                    return mat;

                case SsmMaterialKind.Chrome:
                    mat = new Material(specularShader ?? diffuseShader);
                    mat.mainTexture = metalTex;
                    mat.color = col;
                    if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.55f, 0.57f, 0.60f, 1f));
                    if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.55f);
                    return mat;

                case SsmMaterialKind.PaintUpper:
                case SsmMaterialKind.PaintLower:
                    mat = new Material(specularShader ?? diffuseShader);
                    mat.mainTexture = paintTex;
                    mat.color = col;
                    if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.28f, 0.29f, 0.31f, 1f));
                    if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.42f);
                    return mat;

                case SsmMaterialKind.BluedSteel:
                case SsmMaterialKind.Brass:
                case SsmMaterialKind.Headlight:
                case SsmMaterialKind.Taillight:
                case SsmMaterialKind.InteriorWood:
                    mat = new Material(specularShader ?? diffuseShader);
                    mat.mainTexture = kind == SsmMaterialKind.InteriorWood ? woodTex : metalTex;
                    mat.color = col;
                    if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.24f, 0.24f, 0.24f, 1f));
                    if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.28f);
                    return mat;

                case SsmMaterialKind.Wood:
                    mat = new Material(diffuseShader);
                    mat.mainTexture = woodTex;
                    mat.color = col;
                    return mat;

                case SsmMaterialKind.InteriorLeather:
                    mat = new Material(diffuseShader);
                    mat.mainTexture = leatherTex;
                    mat.color = col;
                    return mat;

                case SsmMaterialKind.MatteMetal:
                case SsmMaterialKind.Polymer:
                case SsmMaterialKind.RubberTire:
                default:
                    mat = new Material(diffuseShader);
                    mat.mainTexture = kind == SsmMaterialKind.MatteMetal ? metalTex : paintTex;
                    mat.color = col;
                    return mat;
            }
        }

        public static Shader DiffuseShader
        {
            get
            {
                EnsureShadersAndTextures();
                return diffuseShader;
            }
        }

        public static Shader UnlitShader
        {
            get
            {
                EnsureShadersAndTextures();
                return unlitShader ?? diffuseShader;
            }
        }

        private static void EnsureShadersAndTextures()
        {
            if (diffuseShader == null)
            {
                diffuseShader = Shader.Find("Legacy Shaders/Diffuse")
                    ?? Shader.Find("Diffuse")
                    ?? Shader.Find("Standard");
            }

            if (specularShader == null)
            {
                specularShader = Shader.Find("Legacy Shaders/Specular")
                    ?? Shader.Find("Specular")
                    ?? diffuseShader;
            }

            if (transparentShader == null)
            {
                transparentShader = Shader.Find("Legacy Shaders/Transparent/Diffuse")
                    ?? Shader.Find("Transparent/Diffuse")
                    ?? diffuseShader;
            }

            if (unlitShader == null)
            {
                unlitShader = Shader.Find("Unlit/Color")
                    ?? Shader.Find("Sprites/Default")
                    ?? diffuseShader;
            }

            if (woodTex == null) woodTex = MakeWoodTexture();
            if (metalTex == null) metalTex = MakeMetalTexture();
            if (paintTex == null) paintTex = MakeGrainTexture(0.92f, 1.0f, 1337);
            if (leatherTex == null) leatherTex = MakeGrainTexture(0.88f, 1.0f, 4242);
        }

        private static Texture2D MakeWoodTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = x / (float)size;
                    float v = y / (float)size;
                    float wave = Mathf.Sin((v * 18f + Mathf.Sin(u * 6.2831f) * 0.45f) * 3.14159f) * 0.5f + 0.5f;
                    float fine = Mathf.Sin((v * 48f + u * 4f) * 3.14159f) * 0.05f;
                    float val = Mathf.Clamp01(0.78f + wave * 0.20f + fine);
                    byte c = (byte)(val * 255f);
                    px[y * size + x] = new Color32(c, (byte)(c * 0.96f), (byte)(c * 0.90f), 255);
                }
            }

            tex.SetPixels32(px);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            tex.Apply(true);
            return tex;
        }

        private static Texture2D MakeMetalTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            var px = new Color32[size * size];
            uint state = 0x1995BEEFu;
            for (int y = 0; y < size; y++)
            {
                state = state * 1664525u + 1013904223u;
                float streak = ((state >> 16) & 255u) / 255f * 0.08f;
                for (int x = 0; x < size; x++)
                {
                    state = state * 1664525u + 1013904223u;
                    float grain = ((state >> 16) & 255u) / 255f * 0.06f;
                    float val = Mathf.Clamp01(0.88f + streak + grain);
                    byte c = (byte)(val * 255f);
                    px[y * size + x] = new Color32(c, c, c, 255);
                }
            }

            tex.SetPixels32(px);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            tex.Apply(true);
            return tex;
        }

        private static Texture2D MakeGrainTexture(float lo, float hi, uint seed)
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            var px = new Color32[size * size];
            uint state = seed;
            for (int i = 0; i < px.Length; i++)
            {
                state = state * 1664525u + 1013904223u;
                float n = ((state >> 16) & 255u) / 255f;
                byte c = (byte)(Mathf.Lerp(lo, hi, n) * 255f);
                px[i] = new Color32(c, c, c, 255);
            }

            tex.SetPixels32(px);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            tex.Apply(true);
            return tex;
        }
    }
}
