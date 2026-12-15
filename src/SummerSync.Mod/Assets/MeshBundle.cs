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
        Grille = 15,
        WheelRim = 16,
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
    /// Loads embedded Blender-exported .ssmesh assets into Unity 5.0 Meshes and GameObjects,
    /// pulling REAL native My Summer Car Texture2Ds and Materials (scratches, wood4, paint1,
    /// leather, dashboard_surface, headlight_glass, glass, CAR_PAINT_REGULAR, CHROME, CAR_WINDOWS)
    /// straight from the running game so guns and custom cars match MSC's exact look.
    /// </summary>
    internal static class MeshBundle
    {
        private static readonly Dictionary<string, SsmAsset> Cache = new Dictionary<string, SsmAsset>();
        private static readonly Dictionary<string, Texture2D> GameTextures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Material> GameMaterials = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static bool gameAssetsScanned;

        private static Texture2D fallbackWood;
        private static Texture2D fallbackMetal;
        private static Texture2D fallbackGrain;
        private static Shader diffuseShader;
        private static Shader bumpedDiffuseShader;
        private static Shader specularShader;
        private static Shader transparentShader;
        private static Shader unlitShader;

        private static readonly string[] WantedTextures =
        {
            "scratches",
            "wood4", "wood5", "wood3", "wood",
            "paint1", "paint2", "paint3",
            "leather", "leather_n",
            "dashboard_surface",
            "opaque_plastic",
            "headlight_glass",
            "car_lights_tga",
            "glass",
            "asphalt_detail", "asphalt_detail_n",
            "grille",
            "metal_floor",
            "tires_gobra", "tires_gobra_n", "tires_standard2",
            "rims_ao", "rim",
        };

        private static readonly string[] WantedMaterials =
        {
            "CAR_PAINT_REGULAR",
            "CAR_PAINT_METALLIC",
            "CHROME",
            "CAR_WINDOWS",
            "CAR_WINDOWS_dark",
            "RIM_PAINT_METALLIC",
            "RIM_PAINT_REGULAR",
        };

        /// <summary>Resets cached references to scene-loaded MSC textures/materials on level change.</summary>
        public static void RefreshGameTextures()
        {
            GameTextures.Clear();
            GameMaterials.Clear();
            gameAssetsScanned = false;
        }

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
            EnsureShadersAndGameAssets();
            Color col = baseColor;

            switch (kind)
            {
                case SsmMaterialKind.EmissiveFlash:
                {
                    var mat = new Material(unlitShader ?? diffuseShader);
                    mat.color = col;
                    return mat;
                }

                case SsmMaterialKind.PaintUpper:
                case SsmMaterialKind.PaintLower:
                {
                    // Use MSC's native CAR_PAINT_REGULAR / CAR_PAINT_METALLIC StandardSpecular shader
                    // paired with MSC's native 1024x1024 'scratches' painted-metal texture so every
                    // exterior panel visibly carries real weathered MSC car paint texture & reflections!
                    Texture2D paintTex = FindTexture("scratches", "paint1", "paint2") ?? fallbackMetal;
                    Material template = FindMaterial("CAR_PAINT_REGULAR", "CAR_PAINT_METALLIC");
                    Material mat;
                    if (template != null)
                    {
                        mat = new Material(template);
                        ClearDetailMaps(mat);
                        mat.mainTexture = paintTex;
                        mat.mainTextureScale = new Vector2(1.15f, 1.15f);
                        mat.color = col;
                        if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.36f, 0.37f, 0.39f, 1f));
                        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.68f);
                    }
                    else
                    {
                        mat = new Material(specularShader ?? diffuseShader);
                        mat.mainTexture = paintTex;
                        mat.mainTextureScale = new Vector2(1.15f, 1.15f);
                        mat.color = col;
                        if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.36f, 0.37f, 0.39f, 1f));
                        if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.48f);
                    }

                    return mat;
                }

                case SsmMaterialKind.Grille:
                {
                    Texture2D grilleTex = FindTexture("grille", "metal_floor", "scratches") ?? fallbackMetal;
                    var mat = new Material(diffuseShader);
                    mat.mainTexture = grilleTex;
                    mat.mainTextureScale = Vector2.one;
                    mat.color = col;
                    return mat;
                }

                case SsmMaterialKind.WheelRim:
                {
                    Texture2D rimTex = FindTexture("rims_ao", "rim", "scratches") ?? fallbackMetal;
                    Material template = FindMaterial("RIM_PAINT_METALLIC", "RIM_PAINT_REGULAR", "CHROME");
                    Material mat;
                    if (template != null)
                    {
                        mat = new Material(template);
                        ClearDetailMaps(mat);
                        mat.mainTexture = rimTex;
                        mat.mainTextureScale = Vector2.one;
                        mat.color = col;
                        if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.68f, 0.70f, 0.74f, 1f));
                        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.76f);
                    }
                    else
                    {
                        mat = new Material(specularShader ?? diffuseShader);
                        mat.mainTexture = rimTex;
                        mat.mainTextureScale = Vector2.one;
                        mat.color = col;
                        if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.60f, 0.62f, 0.66f, 1f));
                        if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.62f);
                    }

                    return mat;
                }

                case SsmMaterialKind.Chrome:
                {
                    // Clone MSC's native CHROME material + subtle MSC scratches texture so it catches
                    // MSC's real skybox reflections without blowing out.
                    Texture2D metalTex = FindTexture("scratches", "paint2") ?? fallbackMetal;
                    Material template = FindMaterial("CHROME", "RIM_PAINT_METALLIC", "RIM_PAINT_REGULAR");
                    Material mat;
                    if (template != null)
                    {
                        mat = new Material(template);
                        ClearDetailMaps(mat);
                        mat.mainTexture = metalTex;
                        mat.mainTextureScale = new Vector2(1.8f, 1.8f);
                        mat.color = col;
                        if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.74f, 0.76f, 0.79f, 1f));
                        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.78f);
                    }
                    else
                    {
                        mat = new Material(specularShader ?? diffuseShader);
                        mat.mainTexture = metalTex;
                        mat.mainTextureScale = new Vector2(1.8f, 1.8f);
                        mat.color = col;
                        if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.62f, 0.64f, 0.68f, 1f));
                        if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.65f);
                    }

                    return mat;
                }

                case SsmMaterialKind.Glass:
                {
                    Texture2D glassTex = FindTexture("glass");
                    var mat = new Material(transparentShader ?? diffuseShader);
                    if (glassTex != null)
                    {
                        mat.mainTexture = glassTex;
                        mat.mainTextureScale = new Vector2(1.2f, 1.2f);
                    }

                    // Clean light automotive tint so MSC's real interior & car radio stay clearly visible.
                    mat.color = new Color(col.r, col.g, col.b, Mathf.Clamp(col.a, 0.24f, 0.36f));
                    return mat;
                }

                case SsmMaterialKind.Headlight:
                {
                    Texture2D lensTex = FindTexture("car_lights_tga", "headlight_glass", "glass") ?? fallbackGrain;
                    var mat = new Material(specularShader ?? diffuseShader);
                    mat.mainTexture = lensTex;
                    mat.mainTextureScale = Vector2.one;
                    mat.color = col;
                    if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.55f, 0.55f, 0.52f, 1f));
                    if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.62f);
                    return mat;
                }

                case SsmMaterialKind.Taillight:
                {
                    Texture2D lensTex = FindTexture("car_lights_tga", "headlight_glass", "glass") ?? fallbackGrain;
                    var mat = new Material(specularShader ?? diffuseShader);
                    mat.mainTexture = lensTex;
                    mat.mainTextureScale = Vector2.one;
                    // car_lights_tga already has rich red taillight color; only tint red if falling back to headlight_glass.
                    mat.color = lensTex.name.Equals("car_lights_tga", StringComparison.OrdinalIgnoreCase)
                        ? new Color(0.95f, 0.92f, 0.92f, 1f)
                        : new Color(0.78f, 0.12f, 0.10f, 1f);
                    if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.45f, 0.16f, 0.14f, 1f));
                    if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.55f);
                    return mat;
                }

                case SsmMaterialKind.Wood:
                case SsmMaterialKind.InteriorWood:
                {
                    // Native MSC varnished Finnish hardwood (wood4 / wood5 / wood3) tinted warm walnut.
                    Texture2D woodTex = FindTexture("wood4", "wood5", "wood3", "wood") ?? fallbackWood;
                    var mat = new Material(kind == SsmMaterialKind.InteriorWood ? (specularShader ?? diffuseShader) : diffuseShader);
                    mat.mainTexture = woodTex;
                    mat.mainTextureScale = new Vector2(1.4f, 1.4f);
                    // Preserve wood4's natural grain richness without washing it out.
                    mat.color = new Color(
                        Mathf.Clamp01(col.r * 1.15f),
                        Mathf.Clamp01(col.g * 1.12f),
                        Mathf.Clamp01(col.b * 1.08f),
                        1f);
                    if (kind == SsmMaterialKind.InteriorWood)
                    {
                        if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.32f, 0.28f, 0.22f, 1f));
                        if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.40f);
                    }

                    return mat;
                }

                case SsmMaterialKind.BluedSteel:
                {
                    // Real MSC scratched metal (scratches 1024x1024) tinted weathered blued gun steel.
                    Texture2D metalTex = FindTexture("scratches", "paint1") ?? fallbackMetal;
                    var mat = new Material(specularShader ?? diffuseShader);
                    mat.mainTexture = metalTex;
                    mat.mainTextureScale = new Vector2(1.6f, 1.6f);
                    mat.color = new Color(
                        Mathf.Clamp01(col.r * 1.15f),
                        Mathf.Clamp01(col.g * 1.15f),
                        Mathf.Clamp01(col.b * 1.18f),
                        1f);
                    if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.30f, 0.32f, 0.35f, 1f));
                    if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.36f);
                    return mat;
                }

                case SsmMaterialKind.Brass:
                {
                    Texture2D metalTex = FindTexture("scratches", "paint1") ?? fallbackMetal;
                    var mat = new Material(specularShader ?? diffuseShader);
                    mat.mainTexture = metalTex;
                    mat.mainTextureScale = new Vector2(1.5f, 1.5f);
                    mat.color = col;
                    if (mat.HasProperty("_SpecColor")) mat.SetColor("_SpecColor", new Color(0.55f, 0.46f, 0.22f, 1f));
                    if (mat.HasProperty("_Shininess")) mat.SetFloat("_Shininess", 0.45f);
                    return mat;
                }

                case SsmMaterialKind.Polymer:
                case SsmMaterialKind.InteriorLeather:
                {
                    // Native MSC pebbled leather + normal map (or dashboard_surface).
                    Texture2D tex = FindTexture("leather", "dashboard_surface", "opaque_plastic") ?? fallbackGrain;
                    Texture2D bump = FindTexture("leather_n");
                    Material mat = (bump != null && bumpedDiffuseShader != null)
                        ? new Material(bumpedDiffuseShader)
                        : new Material(diffuseShader);
                    mat.mainTexture = tex;
                    mat.mainTextureScale = new Vector2(2.2f, 2.2f);
                    if (bump != null && mat.HasProperty("_BumpMap"))
                    {
                        mat.SetTexture("_BumpMap", bump);
                        mat.SetTextureScale("_BumpMap", new Vector2(2.2f, 2.2f));
                    }

                    mat.color = new Color(
                        Mathf.Clamp01(col.r * 1.35f),
                        Mathf.Clamp01(col.g * 1.35f),
                        Mathf.Clamp01(col.b * 1.35f),
                        1f);
                    return mat;
                }

                case SsmMaterialKind.RubberTire:
                {
                    // Native MSC Gommer Gobra / Standard2 tire sidewall + tread texture + normal map!
                    Texture2D tex = FindTexture("tires_gobra", "tires_standard2", "dashboard_surface", "leather") ?? fallbackGrain;
                    Texture2D bump = FindTexture("tires_gobra_n", "asphalt_detail_n", "leather_n");
                    Material mat = (bump != null && bumpedDiffuseShader != null)
                        ? new Material(bumpedDiffuseShader)
                        : new Material(diffuseShader);
                    mat.mainTexture = tex;
                    mat.mainTextureScale = Vector2.one;
                    if (bump != null && mat.HasProperty("_BumpMap"))
                    {
                        mat.SetTexture("_BumpMap", bump);
                        mat.SetTextureScale("_BumpMap", Vector2.one);
                    }

                    mat.color = new Color(0.92f, 0.92f, 0.92f, 1f);
                    return mat;
                }

                case SsmMaterialKind.MatteMetal:
                default:
                {
                    Texture2D metalTex = FindTexture("scratches", "paint1", "metal_floor") ?? fallbackMetal;
                    var mat = new Material(diffuseShader);
                    mat.mainTexture = metalTex;
                    mat.mainTextureScale = new Vector2(1.5f, 1.5f);
                    mat.color = new Color(
                        Mathf.Clamp01(col.r * 1.18f),
                        Mathf.Clamp01(col.g * 1.18f),
                        Mathf.Clamp01(col.b * 1.18f),
                        1f);
                    return mat;
                }
            }
        }

        private static void ClearDetailMaps(Material mat)
        {
            // Clear Satsuma-specific UV masks/albedos if cloned from CAR_PAINT_REGULAR or RIM_PAINT_REGULAR
            // so our Maybach panels inherit MSC's exact lighting & reflection without Satsuma seam lines.
            if (mat.HasProperty("_SpecGlossMap")) mat.SetTexture("_SpecGlossMap", null);
            if (mat.HasProperty("_DetailAlbedoMap")) mat.SetTexture("_DetailAlbedoMap", null);
            if (mat.HasProperty("_DetailNormalMap")) mat.SetTexture("_DetailNormalMap", null);
            if (mat.HasProperty("_DetailMask")) mat.SetTexture("_DetailMask", null);
            if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", null);
            if (mat.HasProperty("_OcclusionMap")) mat.SetTexture("_OcclusionMap", null);
        }

        private static Texture2D FindTexture(params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                Texture2D tex;
                if (GameTextures.TryGetValue(names[i], out tex) && tex != null)
                {
                    return tex;
                }
            }

            return null;
        }

        private static Material FindMaterial(params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                Material mat;
                if (GameMaterials.TryGetValue(names[i], out mat) && mat != null)
                {
                    return mat;
                }
            }

            return null;
        }

        public static Shader DiffuseShader
        {
            get
            {
                EnsureShadersAndGameAssets();
                return diffuseShader;
            }
        }

        public static Shader UnlitShader
        {
            get
            {
                EnsureShadersAndGameAssets();
                return unlitShader ?? diffuseShader;
            }
        }

        private static void EnsureShadersAndGameAssets()
        {
            if (diffuseShader == null)
            {
                diffuseShader = Shader.Find("Legacy Shaders/Diffuse")
                    ?? Shader.Find("Diffuse")
                    ?? Shader.Find("Standard");
            }

            if (bumpedDiffuseShader == null)
            {
                bumpedDiffuseShader = Shader.Find("Legacy Shaders/Bumped Diffuse")
                    ?? Shader.Find("Bumped Diffuse")
                    ?? diffuseShader;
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

            if (!gameAssetsScanned || GameTextures.Count == 0)
            {
                ScanGameAssets();
            }

            if (fallbackWood == null) fallbackWood = MakeFallbackTexture(0.84f, 0.98f, 111);
            if (fallbackMetal == null) fallbackMetal = MakeFallbackTexture(0.88f, 1.0f, 222);
            if (fallbackGrain == null) fallbackGrain = MakeFallbackTexture(0.92f, 1.0f, 333);
        }

        private static void ScanGameAssets()
        {
            gameAssetsScanned = true;
            try
            {
                var wantedTexSet = new HashSet<string>(WantedTextures, StringComparer.OrdinalIgnoreCase);
                Texture2D[] allTextures = Resources.FindObjectsOfTypeAll<Texture2D>();
                for (int i = 0; i < allTextures.Length; i++)
                {
                    Texture2D tex = allTextures[i];
                    if (tex == null || string.IsNullOrEmpty(tex.name)) continue;
                    if (wantedTexSet.Contains(tex.name) && !GameTextures.ContainsKey(tex.name))
                    {
                        GameTextures[tex.name] = tex;
                    }
                }

                var wantedMatSet = new HashSet<string>(WantedMaterials, StringComparer.OrdinalIgnoreCase);
                Material[] allMats = Resources.FindObjectsOfTypeAll<Material>();
                for (int i = 0; i < allMats.Length; i++)
                {
                    Material mat = allMats[i];
                    if (mat == null || string.IsNullOrEmpty(mat.name)) continue;
                    string baseName = mat.name.Replace(" (Instance)", string.Empty).Trim();
                    if (wantedMatSet.Contains(baseName) && !GameMaterials.ContainsKey(baseName))
                    {
                        GameMaterials[baseName] = mat;
                    }
                }
            }
            catch (Exception)
            {
                // Fall back gracefully if called before scene assets are ready.
            }
        }

        private static Texture2D MakeFallbackTexture(float lo, float hi, uint seed)
        {
            const int size = 32;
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
