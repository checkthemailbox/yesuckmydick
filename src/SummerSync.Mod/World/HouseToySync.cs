using System;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.World;
using SummerSync.Unity.Assets;
using SummerSync.Unity.Weapons;
using UnityEngine;

namespace SummerSync.Unity.World
{
    /// <summary>
    /// Spawns an interactive glossy pink vibrating novelty toy inside the player's house
    /// (standing upright on the player's bed in BEDROOM1).
    /// - Uses MSC's native pickup layer (19 / "PART") so you can pick it up, carry it, place it
    ///   in vehicles, and throw it with MSC's normal hands.
    /// - Press F while looking at it or holding it to cycle vibration (OFF -> ON -> TURBO -> OFF)
    ///   with high-frequency visual jitter, surface buzzing/scooting physics, glowing LED, and
    ///   looping 3D spatialized motor buzz audio.
    /// - Vibration mode syncs across multiplayer peers via TallyReplication ("prop/dildo").
    /// </summary>
    internal sealed class HouseToySync
    {
        private const string TallyKey = "prop/dildo";
        private const int PickableLayer = 19;
        private const int HeldLayer = 16;
        private const float InteractRange = 2.6f;

        private static readonly string[] SpawnAnchors =
        {
            "/YARD/Building/BEDROOM1/boybed/coll",
            "/YARD/Building/KITCHEN/kitchen_table",
            "/YARD/Building/LIVINGROOM/table",
        };

        private readonly Logger log;
        private readonly NetworkManager manager;
        private TallyReplication currentTallies;

        private GameObject root;
        private Transform visual;
        private Rigidbody body;
        private AudioSource buzzSource;
        private AudioClip buzzClip;
        private Renderer ledRenderer;
        private Material ledMat;
        private Light ledLight;
        private Vector3 spawnPosition;

        private int mode; // 0 = Off, 1 = On, 2 = Turbo
        private int toggleSeq;
        private float buzzPhase;
        private float scootTimer;
        private bool lookingOrHolding;
        private bool isHeld;
        private double nextSpawnRetry;

        private Texture2D hudDarkTex;
        private GUIStyle promptStyle;

        public HouseToySync(Logger log, NetworkManager manager)
        {
            this.log = log;
            this.manager = manager;
        }

        public void LateUpdate(double now, Transform localPlayer, bool blockInput)
        {
            SyncTallies();

            if (localPlayer == null)
            {
                DestroyProp();
                lookingOrHolding = false;
                isHeld = false;
                return;
            }

            if (root == null)
            {
                if (now >= nextSpawnRetry)
                {
                    nextSpawnRetry = now + 1.5;
                    TrySpawnInHouse();
                }

                lookingOrHolding = false;
                isHeld = false;
                return;
            }

            // Recover back onto the bed if somehow blasted out of the world.
            if (root.transform.position.y < -25f)
            {
                root.transform.position = spawnPosition;
                root.transform.rotation = Quaternion.identity;
                if (body != null && !body.isKinematic)
                {
                    body.velocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }
            }

            isHeld = root.layer == HeldLayer || root.transform.IsChildOf(localPlayer);
            lookingOrHolding = isHeld || IsPlayerLookingAtProp(localPlayer);

            if (lookingOrHolding && !blockInput && !Cursor.visible && Input.GetKeyDown(KeyCode.F))
            {
                SetMode((mode + 1) % 3, true);
            }

            UpdateVibration(Time.deltaTime);
        }

        private void TrySpawnInHouse()
        {
            Vector3 at;
            if (!TryFindSpawnPoint(out at))
            {
                return;
            }

            spawnPosition = at;

            root = new GameObject("SSPinkVibrator");
            root.tag = "PART";
            root.layer = PickableLayer;
            root.transform.position = at;
            root.transform.rotation = Quaternion.identity;

            // Flat base collider so it stands upright cleanly on beds/tables + capsule along the shaft.
            BoxCollider baseCol = root.AddComponent<BoxCollider>();
            baseCol.center = new Vector3(0f, 0.014f, 0f);
            baseCol.size = new Vector3(0.068f, 0.028f, 0.068f);

            CapsuleCollider shaftCol = root.AddComponent<CapsuleCollider>();
            shaftCol.center = new Vector3(0f, 0.125f, 0f);
            shaftCol.radius = 0.022f;
            shaftCol.height = 0.235f;

            body = root.AddComponent<Rigidbody>();
            body.mass = 0.45f;
            body.drag = 0.65f;
            body.angularDrag = 1.25f;
            body.collisionDetectionMode = CollisionDetectionMode.Continuous;

            var visGo = new GameObject("Visual");
            visGo.layer = PickableLayer;
            visGo.transform.parent = root.transform;
            visGo.transform.localPosition = Vector3.zero;
            visGo.transform.localRotation = Quaternion.identity;
            visual = visGo.transform;

            // Glossy hot-pink contoured silicone body (revolved 24x22 smooth lathe mesh).
            var bodyGo = new GameObject("SiliconeBody");
            bodyGo.layer = PickableLayer;
            bodyGo.transform.parent = visual;
            bodyGo.transform.localPosition = Vector3.zero;
            bodyGo.transform.localRotation = Quaternion.identity;
            MeshFilter mf = bodyGo.AddComponent<MeshFilter>();
            mf.sharedMesh = BuildRevolvedMesh();
            MeshRenderer mr = bodyGo.AddComponent<MeshRenderer>();
            mr.material = CreatePinkSiliconeMaterial();

            // Brushed silver twist-cap base ring.
            GameObject cap = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            cap.name = "BaseCap";
            cap.layer = PickableLayer;
            Collider capCol = cap.GetComponent<Collider>();
            if (capCol != null) UnityEngine.Object.Destroy(capCol);
            cap.transform.parent = visual;
            cap.transform.localPosition = new Vector3(0f, 0.011f, 0f);
            cap.transform.localScale = new Vector3(0.066f, 0.011f, 0.066f);
            cap.GetComponent<Renderer>().material = MeshBundle.CreateMaterial(SsmMaterialKind.Chrome, new Color32(210, 212, 218, 255));

            // Glowing power indicator LED on the base collar.
            GameObject led = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            led.name = "PowerLed";
            led.layer = PickableLayer;
            Collider ledCol = led.GetComponent<Collider>();
            if (ledCol != null) UnityEngine.Object.Destroy(ledCol);
            led.transform.parent = visual;
            led.transform.localPosition = new Vector3(0f, 0.015f, 0.032f);
            led.transform.localScale = new Vector3(0.008f, 0.008f, 0.008f);
            ledRenderer = led.GetComponent<Renderer>();
            ledMat = new Material(MeshBundle.UnlitShader);
            ledMat.color = new Color(0.25f, 0.16f, 0.20f, 1f);
            ledRenderer.material = ledMat;

            var lightGo = new GameObject("LedGlow");
            lightGo.transform.parent = visual;
            lightGo.transform.localPosition = new Vector3(0f, 0.025f, 0.05f);
            ledLight = lightGo.AddComponent<Light>();
            ledLight.type = LightType.Point;
            ledLight.color = new Color(1.0f, 0.25f, 0.65f);
            ledLight.range = 0.65f;
            ledLight.intensity = 0f;
            ledLight.enabled = false;

            // Looping 3D spatialized vibrator buzz audio source.
            buzzClip = BuildBuzzClip();
            buzzSource = root.AddComponent<AudioSource>();
            buzzSource.clip = buzzClip;
            buzzSource.loop = true;
            buzzSource.playOnAwake = false;
            buzzSource.spatialBlend = 1f;
            buzzSource.dopplerLevel = 0f;
            buzzSource.rolloffMode = AudioRolloffMode.Linear;
            buzzSource.minDistance = 0.6f;
            buzzSource.maxDistance = 18f;
            buzzSource.volume = 0f;

            ApplyModeVisualsAndAudio();
            if (log != null)
            {
                log.Info(LogCategory.General, "Spawned interactive pink vibrating prop inside the house at " + at + ".");
            }
        }

        private void SetMode(int newMode, bool publish)
        {
            mode = Mathf.Clamp(newMode, 0, 2);
            toggleSeq++;

            if (buzzSource != null)
            {
                AudioClip click = WeaponAudio.DryClick;
                if (click != null)
                {
                    buzzSource.PlayOneShot(click, 0.45f);
                }
            }

            ApplyModeVisualsAndAudio();

            if (publish && currentTallies != null && manager.Session != null && manager.Session.State == SessionState.Connected)
            {
                currentTallies.Set(TallyKey, new[] { mode, toggleSeq });
            }
        }

        private void ApplyModeVisualsAndAudio()
        {
            if (mode == 0)
            {
                if (buzzSource != null && buzzSource.isPlaying)
                {
                    buzzSource.Stop();
                }

                if (visual != null)
                {
                    visual.localPosition = Vector3.zero;
                    visual.localRotation = Quaternion.identity;
                }

                if (ledMat != null) ledMat.color = new Color(0.24f, 0.16f, 0.20f, 1f);
                if (ledLight != null)
                {
                    ledLight.enabled = false;
                    ledLight.intensity = 0f;
                }

                return;
            }

            if (buzzSource != null)
            {
                buzzSource.pitch = mode == 2 ? 1.44f : 1.0f;
                buzzSource.volume = mode == 2 ? 0.72f : 0.45f;
                if (!buzzSource.isPlaying)
                {
                    buzzSource.Play();
                }
            }

            if (ledLight != null)
            {
                ledLight.enabled = true;
            }
        }

        private void UpdateVibration(float dt)
        {
            if (dt <= 0f || mode == 0 || visual == null)
            {
                return;
            }

            float freq = mode == 2 ? 96f : 62f;
            float ampPos = mode == 2 ? 0.0048f : 0.0024f;
            float ampRot = mode == 2 ? 5.2f : 2.6f;

            buzzPhase += dt * freq;
            float sx = Mathf.Sin(buzzPhase * 6.283185f);
            float sz = Mathf.Cos(buzzPhase * 5.71f);
            float sy = Mathf.Sin(buzzPhase * 11.3f);

            visual.localPosition = new Vector3(sx * ampPos, sy * ampPos * 0.45f, sz * ampPos);
            visual.localRotation = Quaternion.Euler(sx * ampRot, sy * ampRot * 0.6f, sz * ampRot);

            float pulse = 0.75f + 0.25f * Mathf.Sin(Time.time * (mode == 2 ? 18f : 8f));
            if (ledMat != null)
            {
                ledMat.color = mode == 2
                    ? new Color(1.0f, 0.12f, 0.55f, 1f) * pulse
                    : new Color(1.0f, 0.42f, 0.75f, 1f) * pulse;
            }

            if (ledLight != null)
            {
                ledLight.intensity = (mode == 2 ? 1.15f : 0.65f) * pulse;
            }

            // Louder rattle when vibrating directly on a table/floor/car surface; softer hum in your hand.
            if (buzzSource != null)
            {
                float targetVol = mode == 2 ? (isHeld ? 0.52f : 0.78f) : (isHeld ? 0.34f : 0.52f);
                buzzSource.volume = Mathf.Lerp(buzzSource.volume, targetVol, dt * 8f);
            }

            // Physically rattle, spin, and scoot across surfaces when resting free!
            if (!isHeld && body != null && !body.isKinematic)
            {
                scootTimer -= dt;
                if (scootTimer <= 0f)
                {
                    scootTimer = mode == 2 ? 0.045f : 0.08f;
                    float kick = mode == 2 ? 0.24f : 0.095f;
                    float spin = mode == 2 ? 0.18f : 0.065f;
                    body.WakeUp();
                    body.AddForce(
                        new Vector3(
                            UnityEngine.Random.Range(-kick, kick),
                            UnityEngine.Random.Range(0.02f, kick * 0.75f),
                            UnityEngine.Random.Range(-kick, kick)),
                        ForceMode.Impulse);
                    body.AddTorque(
                        new Vector3(
                            UnityEngine.Random.Range(-spin, spin),
                            UnityEngine.Random.Range(-spin * 1.6f, spin * 1.6f),
                            UnityEngine.Random.Range(-spin, spin)),
                        ForceMode.Impulse);
                }
            }
        }

        private bool IsPlayerLookingAtProp(Transform localPlayer)
        {
            Camera cam = localPlayer.GetComponentInChildren<Camera>();
            if (cam == null || !cam.enabled) cam = Camera.main;
            if (cam == null) return false;

            if ((root.transform.position - cam.transform.position).sqrMagnitude > (InteractRange + 0.6f) * (InteractRange + 0.6f))
            {
                return false;
            }

            RaycastHit[] hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, InteractRange);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i].collider;
                if (col == null) continue;
                if (col.transform == root.transform || col.transform.IsChildOf(root.transform))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryFindSpawnPoint(out Vector3 pos)
        {
            for (int i = 0; i < SpawnAnchors.Length; i++)
            {
                GameObject anchor = GameObject.Find(SpawnAnchors[i]);
                if (anchor == null) continue;

                Collider col = anchor.GetComponent<Collider>();
                if (col != null)
                {
                    Bounds b = col.bounds;
                    pos = new Vector3(b.center.x, b.max.y + 0.02f, b.center.z);
                    return true;
                }

                Renderer rend = anchor.GetComponent<Renderer>();
                if (rend != null)
                {
                    Bounds b = rend.bounds;
                    pos = new Vector3(b.center.x, b.max.y + 0.02f, b.center.z);
                    return true;
                }
            }

            pos = Vector3.zero;
            return false;
        }

        private static Material CreatePinkSiliconeMaterial()
        {
            Shader sh = Shader.Find("Specular") ?? Shader.Find("Diffuse") ?? MeshBundle.UnlitShader;
            var mat = new Material(sh);
            mat.color = new Color(0.99f, 0.30f, 0.62f, 1f);
            if (mat.HasProperty("_SpecColor"))
            {
                mat.SetColor("_SpecColor", new Color(1.0f, 0.86f, 0.93f, 1f));
            }
            if (mat.HasProperty("_Shininess"))
            {
                mat.SetFloat("_Shininess", 0.68f);
            }

            return mat;
        }

        private static Mesh BuildRevolvedMesh()
        {
            // Smooth contoured profile (height in meters, radius in meters) from flared base to rounded tip.
            float[] ys =
            {
                0.000f, 0.004f, 0.012f, 0.022f, 0.032f, 0.048f, 0.068f, 0.090f,
                0.112f, 0.134f, 0.156f, 0.174f, 0.184f, 0.190f, 0.198f, 0.208f,
                0.218f, 0.226f, 0.233f, 0.238f, 0.241f, 0.242f,
            };
            float[] rs =
            {
                0.032f, 0.033f, 0.031f, 0.024f, 0.0185f, 0.0195f, 0.0205f, 0.0200f,
                0.0208f, 0.0202f, 0.0206f, 0.0192f, 0.0186f, 0.0222f, 0.0230f, 0.0218f,
                0.0192f, 0.0152f, 0.0102f, 0.0052f, 0.0018f, 0.0000f,
            };

            const int segs = 24;
            int rings = ys.Length;
            var verts = new Vector3[rings * segs + 1];
            var uvs = new Vector2[verts.Length];
            var tris = new int[(rings - 1) * segs * 6 + segs * 3];

            for (int r = 0; r < rings; r++)
            {
                float vCoord = ys[r] / 0.242f;
                // Gentle natural slight curve along +Z near the upper half.
                float curveZ = r > 6 ? Mathf.Sin(((r - 6f) / (rings - 7f)) * Mathf.PI * 0.75f) * 0.0085f : 0f;
                for (int s = 0; s < segs; s++)
                {
                    float ang = (s / (float)segs) * Mathf.PI * 2f;
                    int idx = r * segs + s;
                    verts[idx] = new Vector3(
                        Mathf.Cos(ang) * rs[r],
                        ys[r],
                        Mathf.Sin(ang) * rs[r] + curveZ);
                    uvs[idx] = new Vector2(s / (float)segs, vCoord);
                }
            }

            // Bottom cap center vertex
            int bottomCenter = rings * segs;
            verts[bottomCenter] = Vector3.zero;
            uvs[bottomCenter] = new Vector2(0.5f, 0f);

            int t = 0;
            for (int r = 0; r < rings - 1; r++)
            {
                for (int s = 0; s < segs; s++)
                {
                    int next = (s + 1) % segs;
                    int a = r * segs + s;
                    int b = r * segs + next;
                    int c = (r + 1) * segs + s;
                    int d = (r + 1) * segs + next;

                    tris[t++] = a;
                    tris[t++] = c;
                    tris[t++] = b;

                    tris[t++] = b;
                    tris[t++] = c;
                    tris[t++] = d;
                }
            }

            for (int s = 0; s < segs; s++)
            {
                int next = (s + 1) % segs;
                tris[t++] = bottomCenter;
                tris[t++] = s;
                tris[t++] = next;
            }

            var mesh = new Mesh();
            mesh.name = "SSPinkVibratorMesh";
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static AudioClip BuildBuzzClip()
        {
            const int sampleRate = 22050;
            const int length = sampleRate; // Exactly 1.0 s for a seamless loop
            var data = new float[length];
            for (int i = 0; i < length; i++)
            {
                float t = i / (float)sampleRate;
                // Integer harmonic frequencies so start and end align seamlessly with zero click.
                float mod = 0.84f + 0.16f * Mathf.Sin(2f * Mathf.PI * 19f * t);
                float motor =
                    0.50f * Mathf.Sin(2f * Mathf.PI * 114f * t) +
                    0.28f * Mathf.Sin(2f * Mathf.PI * 228f * t + 0.4f) +
                    0.14f * Mathf.Sin(2f * Mathf.PI * 342f * t + 1.1f) +
                    0.08f * Mathf.Sin(2f * Mathf.PI * 456f * t);
                data[i] = Mathf.Clamp(motor * mod * 0.72f, -1f, 1f);
            }

            AudioClip clip = AudioClip.Create("ss_vibrator_buzz", length, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        public void OnGUI()
        {
            if (!lookingOrHolding || Cursor.visible || root == null)
            {
                return;
            }

            if (hudDarkTex == null)
            {
                hudDarkTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                hudDarkTex.SetPixel(0, 0, new Color(0.06f, 0.06f, 0.08f, 0.78f));
                hudDarkTex.Apply();

                promptStyle = new GUIStyle(GUI.skin.label);
                promptStyle.fontSize = 13;
                promptStyle.fontStyle = FontStyle.Bold;
                promptStyle.alignment = TextAnchor.MiddleCenter;
                promptStyle.normal.textColor = new Color(1.0f, 0.62f, 0.82f);
            }

            string label;
            if (mode == 0) label = isHeld ? "[F] TURN VIBRATOR ON" : "[F] TURN VIBRATOR ON   |   [LMB] PICK UP";
            else if (mode == 1) label = isHeld ? "[F] VIBRATOR: ON  (PRESS F FOR TURBO)" : "[F] VIBRATOR: ON (TURBO)   |   [LMB] PICK UP";
            else label = isHeld ? "[F] VIBRATOR: TURBO  (PRESS F TO TURN OFF)" : "[F] VIBRATOR: TURBO (OFF)   |   [LMB] PICK UP";

            float w = 340f;
            float h = 28f;
            var rect = new Rect((Screen.width - w) * 0.5f, Screen.height * 0.62f, w, h);
            GUI.DrawTexture(rect, hudDarkTex);
            GUI.Label(rect, label, promptStyle);
        }

        private void SyncTallies()
        {
            TallyReplication tallies = manager.Tallies;
            if (tallies == currentTallies) return;
            if (currentTallies != null) currentTallies.StateWanted -= OnTallyState;
            currentTallies = tallies;
            if (currentTallies != null) currentTallies.StateWanted += OnTallyState;
        }

        private void OnTallyState(string key, int[] values)
        {
            if (key != TallyKey || values == null || values.Length < 2)
            {
                return;
            }

            if (values[1] > toggleSeq)
            {
                toggleSeq = values[1];
                mode = Mathf.Clamp(values[0], 0, 2);
                ApplyModeVisualsAndAudio();
            }
        }

        private void DestroyProp()
        {
            if (root != null)
            {
                UnityEngine.Object.Destroy(root);
                root = null;
            }

            visual = null;
            body = null;
            buzzSource = null;
            ledRenderer = null;
            ledLight = null;
            if (ledMat != null) { UnityEngine.Object.Destroy(ledMat); ledMat = null; }
            if (buzzClip != null) { UnityEngine.Object.Destroy(buzzClip); buzzClip = null; }
        }

        public void Dispose()
        {
            if (currentTallies != null)
            {
                currentTallies.StateWanted -= OnTallyState;
                currentTallies = null;
            }

            DestroyProp();
            if (hudDarkTex != null) { UnityEngine.Object.Destroy(hudDarkTex); hudDarkTex = null; }
        }
    }
}
