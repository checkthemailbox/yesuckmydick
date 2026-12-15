using System;
using System.Collections.Generic;
using MSCLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LakeTrees
{
    public sealed class LakeTreesMod : Mod
    {
        public override string ID => "LakeTrees";
        public override string Name => "Lake Trees";
        public override string Author => "checkthemailbox";
        public override string Version => "1.1.0";
        public override string Description => "Three-dimensional trees along the road, with the original forest in the distance.";
        public override Game SupportedGames => Game.MySummerCar;

        private SettingsCheckBox enabled;
        private SettingsSliderInt distance;
        private Forest forest;

        public override void ModSetup()
        {
            SetupFunction(Setup.ModSettings, SettingsPanel);
            SetupFunction(Setup.OnLoad, Load);
            SetupFunction(Setup.OnMenuLoad, Clear);
            SetupFunction(Setup.Update, Update);
        }

        private void SettingsPanel()
        {
            enabled = Settings.AddCheckBox("nearTrees", "3D roadside trees", true, null, true);
            distance = Settings.AddSlider("range", "3D tree range (metres)", 50, 200, 110, null, null, true);
        }

        private void Load()
        {
            Clear();
            GameObject root = GameObject.Find("/MAP/MESH/FOLIAGE");
            if (root == null)
            {
                Debug.LogWarning("LakeTrees: forest not found. Keeping original trees.");
                return;
            }
            forest = root.AddComponent<Forest>();
        }

        private void Update()
        {
            if (forest == null) return;
            forest.Range = enabled != null && !enabled.GetValue() ? 0 : distance == null ? 110 : distance.GetValue();
        }

        private void Clear()
        {
            if (forest != null) Object.Destroy(forest);
            forest = null;
        }
    }

    internal sealed class Forest : MonoBehaviour
    {
        private static readonly string[] Names = {
            "TREES1", "TREES2", "TREES_MEDIUM1", "TREES_MEDIUM2", "TREES_MEDIUM3",
            "TREES_SMALL1", "TREES_SMALL2", "TREES_SMALL3", "TREES_SMALL4"
        };
        private readonly List<Stand> stands = new List<Stand>();
        private readonly TreeBuilder builder = new TreeBuilder();
        private Material bark;
        private Material foliage;
        private Texture2D barkTexture;
        private Texture2D leafTexture;
        private int next;
        private int cursor;
        private int count;
        private Camera eye;
        public int Range = 110;

        private void LateUpdate()
        {
            try
            {
                if (Range == 0)
                {
                    if (next != 0) ResetForest();
                    return;
                }
                if (eye == null || !eye.isActiveAndEnabled) eye = Camera.main;
                if (eye == null) return;
                if (next < Names.Length)
                {
                    Transform part = transform.Find(Names[next++]);
                    if (part != null)
                    {
                        MeshFilter filter = part.GetComponent<MeshFilter>();
                        MeshRenderer renderer = part.GetComponent<MeshRenderer>();
                        if (filter != null && renderer != null && filter.sharedMesh != null && filter.sharedMesh.isReadable &&
                            filter.sharedMesh.subMeshCount == 1 && renderer.sharedMaterial != null && !renderer.isPartOfStaticBatch)
                        {
                            if (bark == null)
                            {
                                barkTexture = TreeTextures.MakeBark();
                                leafTexture = TreeTextures.MakeFoliage();
                                Shader diffuse = Shader.Find("Legacy Shaders/Diffuse");
                                if (diffuse != null)
                                {
                                    bark = new Material(diffuse)
                                    {
                                        mainTexture = barkTexture,
                                        color = new Color(0.72f, 0.70f, 0.66f, 1f)
                                    };
                                }
                                else
                                {
                                    bark = new Material(renderer.sharedMaterial) { mainTexture = barkTexture };
                                    bark.SetFloat("_Occlusion", 0f);
                                    bark.SetFloat("_AO", 0f);
                                    bark.SetFloat("_BaseLight", 0.3f);
                                }
                                foliage = new Material(renderer.sharedMaterial) { mainTexture = leafTexture };
                                foliage.SetFloat("_Cutoff", 0.42f);
                                foliage.SetFloat("_BaseLight", 0.20f);
                                foliage.SetFloat("_Occlusion", 0.26f);
                                foliage.SetFloat("_AO", 0.14f);
                            }
                            var stand = new Stand(filter, renderer, bark, foliage);
                            stands.Add(stand);
                            count += stand.Count;
                        }
                    }
                    if (next == Names.Length)
                        Debug.Log("LakeTrees: indexed " + count + " trees in " + stands.Count + " forest meshes.");
                }
                if (stands.Count == 0) return;
                Vector3 view = transform.InverseTransformPoint(eye.transform.position);
                for (int i = 0; i < stands.Count; i++)
                {
                    cursor = (cursor + 1) % stands.Count;
                    if (stands[cursor].Refresh(view, Range, builder)) break;
                }
            }
            catch (Exception e)
            {
                enabled = false;
                Debug.LogError("LakeTrees: restoring original forest. " + e);
                ResetForest();
            }
        }

        private void OnDestroy() { ResetForest(); }

        private void ResetForest()
        {
            foreach (Stand stand in stands) stand.Restore();
            stands.Clear();
            if (bark != null) { Destroy(bark); bark = null; }
            if (foliage != null) { Destroy(foliage); foliage = null; }
            if (barkTexture != null) { Destroy(barkTexture); barkTexture = null; }
            if (leafTexture != null) { Destroy(leafTexture); leafTexture = null; }
            next = cursor = count = 0;
        }
    }
}
