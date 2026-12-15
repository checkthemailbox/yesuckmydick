using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using SummerSync.Unity.Assets;
using SummerSync.Unity.Players;
using SummerSync.Unity.World;
using UnityEngine;

namespace SummerSync.Unity.Weapons
{
    /// <summary>
    /// Realistic soft billboard particle VFX (wispy fading barrel smoke, spiky additive sparks,
    /// billowing explosion fire &amp; smoke clouds, blood mist, realistic bullet holes) and full RPG-7
    /// world destruction (cars break into pieces, house/buildings/props shatter into MSC-textured
    /// debris, ground blasts create sculpted dirt craters).
    /// Native &amp; roaming NPCs never drop items/groceries into the world and play hi.mp3 on death.
    /// </summary>
    internal sealed class WeaponDestruction
    {
        private const int MaxBulletHoles = 180;
        private const int MaxDebrisChunks = 90;
        private const int MaxCraters = 32;
        private const int MaxPuffs = 480;
        private const int MaxWorldFires = 36;
        private const int MaxBurnMarks = 96;

        private readonly Queue<GameObject> bulletHoles = new Queue<GameObject>();
        private readonly Queue<GameObject> burnMarks = new Queue<GameObject>();
        private readonly Queue<GameObject> craters = new Queue<GameObject>();
        private readonly List<DebrisPiece> debris = new List<DebrisPiece>();
        private readonly List<BillboardPuff> puffs = new List<BillboardPuff>();
        private readonly List<FireEmitter> fires = new List<FireEmitter>();
        private readonly List<DisabledTarget> disabledTargets = new List<DisabledTarget>();
        private readonly Dictionary<int, float> nativeNpcHp = new Dictionary<int, float>();
        private readonly Dictionary<int, float> nativeNpcRespawn = new Dictionary<int, float>();
        private readonly List<DownedNativeNpc> downedNativeNpcs = new List<DownedNativeNpc>();

        public static WeaponDestruction Active { get; private set; }

        private sealed class DownedNativeNpc
        {
            public Transform Root;
            public Vector3 SavedPos;
            public Quaternion SavedRot;
            public float RespawnAt;
        }

        private Shader alphaParticleShader;
        private Shader additiveParticleShader;
        private Texture2D bulletHoleTex;
        private Texture2D softCloudTex;
        private Texture2D sparkTex;
        private Texture2D bloodMistTex;
        private Texture2D[] vapeSmokeTex;
        private Material bulletHoleMat;
        private Material burnMarkMat;
        private Material craterPitMat;
        private Material craterRimMat;
        private Material dirtMat;
        private Mesh craterMesh;
        private Mesh craterRimMesh;
        private Mesh particleQuadMesh;
        private int vapeStepCounter;

        public float CameraShake { get; private set; }

        public void AddCameraShake(float amount)
        {
            CameraShake = Mathf.Max(CameraShake, Mathf.Clamp01(amount));
        }

        private sealed class DebrisPiece
        {
            public GameObject Go;
            public float Age;
            public float Life;
        }

        private sealed class BillboardPuff
        {
            public GameObject Go;
            public Material Mat;
            public Color BaseColor;
            public Vector3 Velocity;
            public Vector3 CurlAxis;
            public float CurlAmp;
            public float CurlFreq;
            public float CurlPhase;
            public float Gravity;
            public float Drag;
            public float FadeIn;
            public float Age;
            public float Life;
            public float StartScale;
            public float EndScale;
            public float Roll;
            public float RollSpeed;
            public string ColorProp;
        }

        private sealed class FireEmitter
        {
            public Transform Anchor;
            public Vector3 LocalOffset;
            public Vector3 WorldPos;
            public float Radius;
            public float Remaining;
            public float BurnElapsed;
            public float NextPuff;
            public float NextDamage;
            public float NextSpread;
            public bool DealsDamage;
            public bool IsGround;
            public bool IsCar;
            public bool IsDestructible;
            public bool DestroyedByFire;
            public Collider TargetCollider;
            public RoamingNpcHitbox Roamer;
            public Transform NativeNpc;
            public GameObject LightObj;
            public Light Light;
        }

        private struct DisabledTarget
        {
            public Renderer Renderer;
            public Collider Collider;
        }

        public void Update(float dt)
        {
            Active = this;
            if (dt <= 0f) return;

            // Recover downed native MSC NPCs after ~60 s so they return upright cleanly.
            for (int i = downedNativeNpcs.Count - 1; i >= 0; i--)
            {
                DownedNativeNpc dn = downedNativeNpcs[i];
                if (dn.Root == null)
                {
                    downedNativeNpcs.RemoveAt(i);
                    continue;
                }

                if (Time.time >= dn.RespawnAt)
                {
                    Rigidbody rb = dn.Root.GetComponent<Rigidbody>();
                    if (rb != null && !rb.isKinematic)
                    {
                        rb.velocity = Vector3.zero;
                        rb.angularVelocity = Vector3.zero;
                    }

                    dn.Root.position = dn.SavedPos;
                    dn.Root.rotation = dn.SavedRot;
                    downedNativeNpcs.RemoveAt(i);
                }
            }

            if (CameraShake > 0f)
            {
                CameraShake = Mathf.MoveTowards(CameraShake, 0f, dt * 2.5f);
            }

            Camera cam = Camera.main;
            Vector3 camPos = cam != null ? cam.transform.position : Vector3.zero;
            Quaternion camRot = cam != null ? cam.transform.rotation : Quaternion.identity;

            for (int i = puffs.Count - 1; i >= 0; i--)
            {
                BillboardPuff p = puffs[i];
                p.Age += dt;
                if (p.Go == null || p.Age >= p.Life)
                {
                    if (p.Go != null) UnityEngine.Object.Destroy(p.Go);
                    if (p.Mat != null) UnityEngine.Object.Destroy(p.Mat);
                    puffs.RemoveAt(i);
                    continue;
                }

                float u = p.Age / p.Life;
                p.Velocity.y -= p.Gravity * dt;
                Vector3 drift = Vector3.zero;
                if (p.CurlAmp > 0.001f)
                {
                    float phase = p.Age * p.CurlFreq + p.CurlPhase;
                    drift = p.CurlAxis * (Mathf.Sin(phase) * p.CurlAmp * (0.35f + 0.65f * u));
                    drift.y += Mathf.Cos(phase * 0.73f) * p.CurlAmp * 0.25f;
                }
                p.Go.transform.position += (p.Velocity + drift) * dt;
                p.Velocity *= Mathf.Exp(-dt * p.Drag);

                float sc = Mathf.Lerp(p.StartScale, p.EndScale, Mathf.Sqrt(u));
                p.Go.transform.localScale = new Vector3(sc, sc, 1f);

                p.Roll += p.RollSpeed * dt;
                if (cam != null)
                {
                    p.Go.transform.rotation = camRot * Quaternion.Euler(0f, 0f, p.Roll);
                }

                if (p.Mat != null)
                {
                    float fadeIn = p.FadeIn > 0.001f ? Mathf.Clamp01(p.Age / p.FadeIn) : 1f;
                    float rem = Mathf.Clamp01(1f - u);
                    float fadeOut = p.CurlAmp > 0.001f ? (rem * Mathf.Sqrt(rem)) : (rem * rem);
                    Color c = p.BaseColor;
                    c.a *= fadeIn * fadeOut;
                    p.Mat.SetColor(p.ColorProp, c);
                }
            }

            for (int i = debris.Count - 1; i >= 0; i--)
            {
                DebrisPiece d = debris[i];
                d.Age += dt;
                if (d.Go == null || d.Age >= d.Life)
                {
                    if (d.Go != null) UnityEngine.Object.Destroy(d.Go);
                    debris.RemoveAt(i);
                }
            }

            for (int i = fires.Count - 1; i >= 0; i--)
            {
                FireEmitter f = fires[i];
                f.Remaining -= dt;
                f.BurnElapsed += dt;
                bool anchorLost = !f.IsGround && f.Anchor == null;
                if (anchorLost || f.Remaining <= 0f)
                {
                    if (f.LightObj != null) UnityEngine.Object.Destroy(f.LightObj);
                    fires.RemoveAt(i);
                    continue;
                }

                Vector3 pos = (!f.IsGround && f.Anchor != null)
                    ? f.Anchor.TransformPoint(f.LocalOffset)
                    : f.WorldPos;
                f.WorldPos = pos;

                if (f.LightObj != null)
                {
                    f.LightObj.transform.position = pos + Vector3.up * 0.45f;
                    if (f.Light != null)
                    {
                        float fade = Mathf.Clamp01(f.Remaining * 0.6f);
                        float flicker = 0.78f + 0.32f * Mathf.Sin(Time.time * 23f + i * 2.1f) * Mathf.Cos(Time.time * 13.7f + i);
                        f.Light.intensity = (f.IsCar ? 3.8f : 2.3f) * flicker * fade;
                    }
                }

                f.NextPuff -= dt;
                if (f.NextPuff <= 0f)
                {
                    f.NextPuff = f.IsCar ? 0.085f : 0.095f;
                    float rad = f.Radius > 0.05f ? f.Radius : 0.42f;
                    Vector3 at = pos + new Vector3(
                        UnityEngine.Random.Range(-rad, rad),
                        UnityEngine.Random.Range(0.02f, rad * 0.65f),
                        UnityEngine.Random.Range(-rad, rad));

                    // Hot bright inner flame core (yellow-orange additive)
                    SpawnBillboard(
                        at,
                        Vector3.up * UnityEngine.Random.Range(1.25f, 2.55f) + UnityEngine.Random.insideUnitSphere * 0.35f,
                        -0.65f,
                        1.8f,
                        0.22f + rad * 0.45f,
                        0.52f + rad * 0.95f,
                        UnityEngine.Random.Range(0.30f, 0.52f),
                        new Color(1.0f, UnityEngine.Random.Range(0.36f, 0.68f), 0.06f, 0.92f),
                        true,
                        softCloudTex);

                    // Rolling dark fire smoke + occasional glowing rising embers
                    if (UnityEngine.Random.value < 0.62f)
                    {
                        SpawnBillboard(
                            at + Vector3.up * 0.25f,
                            Vector3.up * UnityEngine.Random.Range(1.6f, 3.1f) + UnityEngine.Random.insideUnitSphere * 0.45f,
                            -0.22f,
                            1.25f,
                            0.36f + rad * 0.45f,
                            1.55f + rad * 1.45f,
                            UnityEngine.Random.Range(1.4f, 2.4f),
                            new Color(0.11f, 0.10f, 0.10f, 0.58f),
                            false,
                            softCloudTex);
                    }
                    if (UnityEngine.Random.value < 0.30f)
                    {
                        SpawnBillboard(
                            at + Vector3.up * 0.12f,
                            Vector3.up * UnityEngine.Random.Range(2.2f, 4.4f) + UnityEngine.Random.insideUnitSphere * 1.1f,
                            0.5f,
                            1.2f,
                            0.06f,
                            0.015f,
                            UnityEngine.Random.Range(0.45f, 0.95f),
                            new Color(1.0f, 0.72f, 0.16f, 0.95f),
                            true,
                            sparkTex);
                    }
                }

                // Continuous fire burn damage on NPCs, cars, and destructible house/prop pieces!
                if (f.DealsDamage)
                {
                    f.NextDamage -= dt;
                    if (f.NextDamage <= 0f)
                    {
                        f.NextDamage = 0.40f;
                        if (f.Roamer != null)
                        {
                            f.Roamer.TakeBullet(pos, Vector3.up, 18f, 8f);
                        }
                        else if (f.NativeNpc != null)
                        {
                            DamageNativeNpc(f.NativeNpc, pos, Vector3.up, 18f, 8f);
                        }
                        else if (f.IsCar && !f.DestroyedByFire && f.BurnElapsed >= 4.5f && f.Anchor != null)
                        {
                            f.DestroyedByFire = true;
                            Transform ws = f.Anchor.Find("Windshield");
                            if (ws != null)
                            {
                                PlayMakerFSM[] fsms = ws.GetComponents<PlayMakerFSM>();
                                for (int m = 0; m < fsms.Length; m++)
                                {
                                    FsmBool damaged = fsms[m].FsmVariables.FindFsmBool("Damaged");
                                    if (damaged != null) damaged.Value = true;
                                    fsms[m].SendEvent("BREAK");
                                }
                            }
                            SpawnSparks(pos + Vector3.up * 0.3f, Vector3.up, 10);
                        }
                        else if (f.IsDestructible && !f.DestroyedByFire && f.BurnElapsed >= 4.2f && f.TargetCollider != null)
                        {
                            f.DestroyedByFire = true;
                            BurnDownDestructiblePiece(f.TargetCollider, pos);
                        }
                    }

                    // Spread fire to nearby flammable props/trees/cars/NPCs!
                    f.NextSpread -= dt;
                    if (f.NextSpread <= 0f && fires.Count < MaxWorldFires)
                    {
                        f.NextSpread = 2.6f;
                        TrySpreadFireFrom(f, pos);
                    }
                }
            }

            // Avoid unused warning if cam is null.
            if (camPos.sqrMagnitude < -1f) CameraShake = 0f;
        }

        public void SpawnMuzzleSmoke(Vector3 muzzlePos, Vector3 forward, bool isRpg)
        {
            EnsureAssets();
            // Subtle, translucent wispy gun smoke drifting gently out of the barrel (never an opaque block!).
            int wisps = isRpg ? 4 : 2;
            for (int i = 0; i < wisps; i++)
            {
                Vector3 vel = forward * UnityEngine.Random.Range(isRpg ? 1.8f : 0.45f, isRpg ? 3.5f : 1.15f)
                    + Vector3.up * UnityEngine.Random.Range(0.28f, 0.65f)
                    + UnityEngine.Random.insideUnitSphere * 0.18f;
                SpawnBillboard(
                    muzzlePos + forward * (0.08f + i * 0.05f),
                    vel,
                    -0.15f,
                    3.2f,
                    isRpg ? 0.22f : 0.07f,
                    isRpg ? 1.35f : 0.36f,
                    isRpg ? 0.95f : 0.42f,
                    new Color(0.76f, 0.76f, 0.74f, isRpg ? 0.45f : 0.22f),
                    false,
                    softCloudTex);
            }

            if (isRpg)
            {
                // RPG-7 rear backblast flash & smoke plume!
                Vector3 rear = muzzlePos - forward * 1.1f;
                SpawnBillboard(rear, -forward * 4.5f, 0f, 4.0f, 0.45f, 1.35f, 0.22f, new Color(1f, 0.62f, 0.16f, 0.85f), true, sparkTex);
                for (int i = 0; i < 4; i++)
                {
                    Vector3 bv = -forward * UnityEngine.Random.Range(4.0f, 7.5f) + UnityEngine.Random.insideUnitSphere * 1.1f;
                    SpawnBillboard(rear, bv, -0.25f, 2.6f, 0.35f, 1.65f, 0.85f, new Color(0.55f, 0.54f, 0.52f, 0.48f), false, softCloudTex);
                }
            }
        }

        public void SpawnRocketTrailSmoke(Vector3 pos)
        {
            EnsureAssets();
            SpawnBillboard(
                pos,
                Vector3.up * UnityEngine.Random.Range(0.2f, 0.6f) + UnityEngine.Random.insideUnitSphere * 0.25f,
                -0.1f,
                2.5f,
                0.18f,
                0.85f,
                0.55f,
                new Color(0.72f, 0.71f, 0.69f, 0.42f),
                false,
                softCloudTex);
        }

        /// <summary>Visible curling vapor wisps rising softly off the vape drip tip while inhaling.</summary>
        public void SpawnVapeTipWisp(Vector3 tipPos)
        {
            EnsureAssets();
            for (int i = 0; i < 2; i++)
            {
                Texture2D tex = vapeSmokeTex[UnityEngine.Random.Range(0, vapeSmokeTex.Length)];
                SpawnVapeBillboard(
                    tipPos + UnityEngine.Random.insideUnitSphere * 0.016f,
                    Vector3.up * UnityEngine.Random.Range(0.24f, 0.48f) + UnityEngine.Random.insideUnitSphere * 0.11f,
                    -0.12f,
                    1.45f,
                    0.055f,
                    UnityEngine.Random.Range(0.28f, 0.42f),
                    UnityEngine.Random.Range(1.25f, 1.95f),
                    0.08f,
                    UnityEngine.Random.Range(0.16f, 0.28f),
                    0.26f,
                    tex);
            }
        }

        /// <summary>
        /// Emits dense, multi-layered curling domain-warped fBM vapor clouds (mouth jet core +
        /// billowing volumetric body + lingering hotbox tendrils) that stream realistically out of the
        /// player's mouth, swirl with gentle 3D turbulence, rise buoyantly, and slowly dissolve with zero blocky edges.
        /// </summary>
        public void SpawnVapeExhaleStep(Vector3 mouthPos, Vector3 forward, Vector3 right, Vector3 up, float strength, float progress)
        {
            EnsureAssets();
            vapeStepCounter++;
            float clampedStr = Mathf.Clamp(strength, 0.28f, 1.0f);
            float jetScale = Mathf.Lerp(1.05f, 0.42f, progress);
            float baseSpeed = Mathf.Lerp(1.95f, 3.55f, clampedStr) * jetScale;

            // Layer 1: Dense creamy volumetric core jet pouring from the mouth
            Texture2D coreTex = vapeSmokeTex[UnityEngine.Random.Range(0, vapeSmokeTex.Length)];
            Vector3 spread1 = right * UnityEngine.Random.Range(-0.18f, 0.18f)
                + up * UnityEngine.Random.Range(-0.12f, 0.14f);
            Vector3 vel1 = (forward + spread1).normalized * (baseSpeed * UnityEngine.Random.Range(0.85f, 1.15f))
                + Vector3.up * UnityEngine.Random.Range(0.08f, 0.22f);
            float coreAlpha = Mathf.Lerp(0.32f, 0.50f, clampedStr) * Mathf.Lerp(1.0f, 0.62f, progress);
            SpawnVapeBillboard(
                mouthPos + spread1 * 0.08f,
                vel1,
                -UnityEngine.Random.Range(0.12f, 0.22f),
                UnityEngine.Random.Range(1.55f, 2.10f),
                Mathf.Lerp(0.14f, 0.22f, clampedStr),
                Mathf.Lerp(1.05f, 1.85f, clampedStr) * UnityEngine.Random.Range(0.88f, 1.18f),
                Mathf.Lerp(4.6f, 6.8f, clampedStr) * UnityEngine.Random.Range(0.88f, 1.15f),
                0.09f,
                UnityEngine.Random.Range(0.24f, 0.46f),
                coreAlpha,
                coreTex);

            // Layer 2: Wide billowing swirling outer cloud body
            Texture2D wispTex = vapeSmokeTex[UnityEngine.Random.Range(0, vapeSmokeTex.Length)];
            Vector3 spread2 = right * UnityEngine.Random.Range(-0.38f, 0.38f)
                + up * UnityEngine.Random.Range(-0.22f, 0.28f);
            Vector3 vel2 = (forward + spread2).normalized * (baseSpeed * UnityEngine.Random.Range(0.58f, 0.92f))
                + Vector3.up * UnityEngine.Random.Range(0.14f, 0.32f);
            float wispAlpha = Mathf.Lerp(0.20f, 0.34f, clampedStr) * Mathf.Lerp(1.0f, 0.55f, progress);
            SpawnVapeBillboard(
                mouthPos + spread2 * 0.15f,
                vel2,
                -UnityEngine.Random.Range(0.14f, 0.26f),
                UnityEngine.Random.Range(1.30f, 1.85f),
                Mathf.Lerp(0.20f, 0.30f, clampedStr),
                Mathf.Lerp(1.45f, 2.45f, clampedStr) * UnityEngine.Random.Range(0.88f, 1.22f),
                Mathf.Lerp(5.4f, 8.2f, clampedStr) * UnityEngine.Random.Range(0.88f, 1.18f),
                0.14f,
                UnityEngine.Random.Range(0.34f, 0.62f),
                wispAlpha,
                wispTex);

            // Layer 3: Lingering slow-drifting hotbox mist tendrils (every other step)
            if ((vapeStepCounter & 1) == 0)
            {
                Texture2D mistTex = vapeSmokeTex[UnityEngine.Random.Range(0, vapeSmokeTex.Length)];
                Vector3 spread3 = right * UnityEngine.Random.Range(-0.52f, 0.52f)
                    + up * UnityEngine.Random.Range(-0.28f, 0.36f);
                Vector3 vel3 = (forward + spread3).normalized * (baseSpeed * UnityEngine.Random.Range(0.35f, 0.65f))
                    + Vector3.up * UnityEngine.Random.Range(0.18f, 0.38f);
                float mistAlpha = Mathf.Lerp(0.13f, 0.22f, clampedStr) * Mathf.Lerp(1.0f, 0.60f, progress);
                SpawnVapeBillboard(
                    mouthPos + spread3 * 0.22f,
                    vel3,
                    -UnityEngine.Random.Range(0.10f, 0.20f),
                    UnityEngine.Random.Range(1.10f, 1.55f),
                    Mathf.Lerp(0.28f, 0.40f, clampedStr),
                    Mathf.Lerp(1.95f, 3.05f, clampedStr) * UnityEngine.Random.Range(0.88f, 1.22f),
                    Mathf.Lerp(6.8f, 9.6f, clampedStr) * UnityEngine.Random.Range(0.90f, 1.15f),
                    0.22f,
                    UnityEngine.Random.Range(0.40f, 0.72f),
                    mistAlpha,
                    mistTex);
            }
        }

        private static Color SampleAmbientVaporColor(float alpha, bool usesTintColor)
        {
            Color amb = RenderSettings.ambientLight;
            float ambAvg = (amb.r + amb.g + amb.b) * 0.333f;
            if (usesTintColor)
            {
                // Particles/Alpha Blended multiplies RGB & Alpha by 2x -> 0.46..0.54 renders as crisp bright natural white vapor.
                float lum = Mathf.Clamp(0.42f + ambAvg * 0.24f, 0.36f, 0.56f);
                return new Color(lum * 0.97f, lum * 0.99f, lum * 1.03f, Mathf.Clamp(alpha, 0.04f, 0.52f));
            }
            else
            {
                // Standard 1x alpha shader fallback (_Color) -> keep bright white and scale alpha up accordingly.
                float lum = Mathf.Clamp(0.76f + ambAvg * 0.30f, 0.68f, 0.98f);
                return new Color(lum * 0.97f, lum * 0.99f, lum * 1.02f, Mathf.Clamp(alpha * 1.85f, 0.08f, 0.92f));
            }
        }

        private void SpawnVapeBillboard(
            Vector3 pos,
            Vector3 vel,
            float gravity,
            float drag,
            float startScale,
            float endScale,
            float life,
            float fadeIn,
            float curlAmp,
            float rawAlpha,
            Texture2D tex)
        {
            while (puffs.Count >= MaxPuffs)
            {
                if (puffs[0].Go != null) UnityEngine.Object.Destroy(puffs[0].Go);
                if (puffs[0].Mat != null) UnityEngine.Object.Destroy(puffs[0].Mat);
                puffs.RemoveAt(0);
            }

            var go = new GameObject("SSVapeSmoke");
            go.transform.position = pos;
            go.transform.localScale = new Vector3(startScale, startScale, 1f);
            Camera cam = Camera.main;
            float roll = UnityEngine.Random.Range(0f, 360f);
            if (cam != null)
            {
                go.transform.rotation = cam.transform.rotation * Quaternion.Euler(0f, 0f, roll);
            }

            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = particleQuadMesh;

            var mat = new Material(alphaParticleShader);
            mat.mainTexture = tex;
            bool usesTint = mat.HasProperty("_TintColor");
            string prop = usesTint ? "_TintColor" : "_Color";
            Color color = SampleAmbientVaporColor(rawAlpha, usesTint);
            Color initColor = color;
            initColor.a = color.a * 0.25f;
            mat.SetColor(prop, initColor);

            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;

            float angle = UnityEngine.Random.Range(0f, 6.283185f);
            puffs.Add(new BillboardPuff
            {
                Go = go,
                Mat = mat,
                BaseColor = color,
                Velocity = vel,
                CurlAxis = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)),
                CurlAmp = curlAmp,
                CurlFreq = UnityEngine.Random.Range(0.95f, 1.85f),
                CurlPhase = UnityEngine.Random.Range(0f, 6.283185f),
                Gravity = gravity,
                Drag = drag,
                FadeIn = fadeIn,
                Age = 0f,
                Life = life,
                StartScale = startScale,
                EndScale = endScale,
                Roll = roll,
                RollSpeed = UnityEngine.Random.Range(-22f, 22f),
                ColorProp = prop,
            });
        }

        /// <summary>Roaring pressurized flamethrower fire stream (hot yellow core + orange flames + smoke + embers).</summary>
        public void SpawnFlameJet(Vector3 nozzlePos, Vector3 forward, Vector3 right, Vector3 up)
        {
            EnsureAssets();
            // Hot bright yellow-white inner flame tongue
            Vector3 spread = right * UnityEngine.Random.Range(-0.08f, 0.08f) + up * UnityEngine.Random.Range(-0.06f, 0.08f);
            Vector3 dir1 = (forward + spread).normalized;
            SpawnBillboard(
                nozzlePos + forward * 0.12f,
                dir1 * UnityEngine.Random.Range(11.5f, 15.0f) + Vector3.up * 0.6f,
                -2.6f,
                2.5f,
                0.16f,
                1.05f,
                UnityEngine.Random.Range(0.32f, 0.46f),
                new Color(1.0f, 0.82f, 0.28f, 0.92f),
                true,
                softCloudTex);

            // Outer turbulent orange-crimson flame billow
            Vector3 spread2 = right * UnityEngine.Random.Range(-0.16f, 0.16f) + up * UnityEngine.Random.Range(-0.12f, 0.16f);
            Vector3 dir2 = (forward + spread2).normalized;
            SpawnBillboard(
                nozzlePos + forward * 0.24f,
                dir2 * UnityEngine.Random.Range(9.0f, 13.0f) + Vector3.up * 0.9f,
                -3.2f,
                2.2f,
                0.22f,
                1.48f,
                UnityEngine.Random.Range(0.42f, 0.64f),
                new Color(1.0f, UnityEngine.Random.Range(0.28f, 0.48f), 0.04f, 0.86f),
                true,
                softCloudTex);

            // Trailing soot smoke + flying glowing embers
            if (UnityEngine.Random.value < 0.48f)
            {
                SpawnBillboard(
                    nozzlePos + forward * 0.45f,
                    dir2 * UnityEngine.Random.Range(5.5f, 8.5f) + Vector3.up * 1.4f,
                    -0.45f,
                    1.8f,
                    0.28f,
                    1.65f,
                    UnityEngine.Random.Range(0.95f, 1.55f),
                    new Color(0.14f, 0.13f, 0.12f, 0.42f),
                    false,
                    softCloudTex);
            }
            if (UnityEngine.Random.value < 0.35f)
            {
                SpawnBillboard(
                    nozzlePos + forward * 0.20f,
                    dir2 * UnityEngine.Random.Range(12.0f, 16.5f) + UnityEngine.Random.insideUnitSphere * 1.4f,
                    2.5f,
                    1.6f,
                    0.075f,
                    0.015f,
                    UnityEngine.Random.Range(0.28f, 0.55f),
                    new Color(1.0f, 0.78f, 0.24f, 0.96f),
                    true,
                    sparkTex);
            }
        }

        /// <summary>Ignites cars, houses, walls, trees, props, ground, and NPCs with persistent spreading world fires!</summary>
        public void IgniteSurface(RaycastHit hit, Vector3 flameDir, Transform localPlayer, bool dealsDamage)
        {
            EnsureAssets();
            Collider col = hit.collider;
            if (col == null) return;
            Transform t = col.transform;
            if (localPlayer != null && t.IsChildOf(localPlayer)) return;

            // Leave a realistic dark scorch mark on solid surfaces (not characters)
            RoamingNpcHitbox roamer = col.GetComponent<RoamingNpcHitbox>() ?? col.GetComponentInParent<RoamingNpcHitbox>();
            bool isNativeNpc = roamer == null && IsNativeNpc(t);
            if (roamer == null && !isNativeNpc)
            {
                SpawnBurnMark(hit.point, hit.normal, t, UnityEngine.Random.Range(0.55f, 1.15f));
            }

            // 1. Roaming MSC NPC -> catch on fire!
            if (roamer != null)
            {
                if (dealsDamage) roamer.TakeBullet(hit.point, flameDir, 10f, 6f);
                AttachWorldFire(roamer.transform, Vector3.up * 0.75f, hit.point, 0.42f, 10.5f, dealsDamage, false, false, false, null, roamer, null);
                return;
            }

            // 2. Native MSC NPC -> catch on fire!
            if (isNativeNpc)
            {
                Transform npcRoot = FindNativeNpcRoot(t);
                if (dealsDamage) DamageNativeNpc(t, hit.point, flameDir, 10f, 6f);
                AttachWorldFire(npcRoot, Vector3.up * 0.75f, hit.point, 0.42f, 10.5f, dealsDamage, false, false, false, null, null, npcRoot);
                return;
            }

            // 3. Vehicles -> engulf car in roaring flames & thick smoke!
            Drivetrain dt = col.GetComponentInParent<Drivetrain>();
            CarDynamics cd = dt == null ? col.GetComponentInParent<CarDynamics>() : null;
            Transform carRoot = dt != null ? dt.transform : (cd != null ? cd.transform : null);
            if (carRoot != null)
            {
                Vector3 localOff = carRoot.InverseTransformPoint(hit.point + hit.normal * 0.12f);
                AttachWorldFire(carRoot, localOff, hit.point, 0.65f, 24f, dealsDamage, false, true, false, col, null, null);
                return;
            }

            // 4. Ground / grass / road -> burning napalm ground patch!
            if (IsGroundOrRoad(t, hit.normal))
            {
                AttachWorldFire(null, Vector3.zero, hit.point + Vector3.up * 0.05f, 0.55f, UnityEngine.Random.Range(11f, 16f), dealsDamage, true, false, false, null, null, null);
                return;
            }

            // 5. House walls, roofs, trees, furniture, items, props!
            bool protectedObj = IsProtectedSystemObject(t) || t.name.StartsWith("SS", StringComparison.Ordinal) || t.name.IndexOf("dildo", StringComparison.OrdinalIgnoreCase) >= 0;
            Vector3 anchorLocal = t.InverseTransformPoint(hit.point + hit.normal * 0.08f);
            AttachWorldFire(t, anchorLocal, hit.point, 0.48f, UnityEngine.Random.Range(14f, 22f), dealsDamage, false, false, !protectedObj, col, null, null);
        }

        private void AttachWorldFire(
            Transform anchor,
            Vector3 localOffset,
            Vector3 worldPos,
            float radius,
            float duration,
            bool dealsDamage,
            bool isGround,
            bool isCar,
            bool isDestructible,
            Collider targetCol,
            RoamingNpcHitbox roamer,
            Transform nativeNpc)
        {
            // Avoid stacking multiple fires right on top of the exact same spot; refresh remaining burn time instead!
            float mergeDistSq = isCar ? 0.85f : 0.72f;
            for (int i = 0; i < fires.Count; i++)
            {
                FireEmitter existing = fires[i];
                bool sameNpc = (roamer != null && existing.Roamer == roamer) || (nativeNpc != null && existing.NativeNpc == nativeNpc);
                if (sameNpc || (existing.WorldPos - worldPos).sqrMagnitude < mergeDistSq)
                {
                    existing.Remaining = Mathf.Max(existing.Remaining, duration);
                    return;
                }
            }

            while (fires.Count >= MaxWorldFires)
            {
                if (fires[0].LightObj != null) UnityEngine.Object.Destroy(fires[0].LightObj);
                fires.RemoveAt(0);
            }

            // Attach flickering orange point light on the first 10 simultaneous fires so burning houses/cars glow dramatically!
            GameObject lightObj = null;
            Light light = null;
            int activeLights = 0;
            for (int i = 0; i < fires.Count; i++)
            {
                if (fires[i].LightObj != null) activeLights++;
            }
            if (activeLights < 10)
            {
                lightObj = new GameObject("SSFireLight");
                lightObj.transform.position = worldPos + Vector3.up * 0.45f;
                light = lightObj.AddComponent<Light>();
                light.type = LightType.Point;
                light.color = new Color(1.0f, 0.46f, 0.10f);
                light.intensity = isCar ? 3.5f : 2.2f;
                light.range = isCar ? 11f : 7.5f;
            }

            fires.Add(new FireEmitter
            {
                Anchor = anchor,
                LocalOffset = localOffset,
                WorldPos = worldPos,
                Radius = radius,
                Remaining = duration,
                BurnElapsed = 0f,
                NextPuff = 0f,
                NextDamage = 0.35f,
                NextSpread = UnityEngine.Random.Range(2.0f, 3.5f),
                DealsDamage = dealsDamage,
                IsGround = isGround,
                IsCar = isCar,
                IsDestructible = isDestructible,
                DestroyedByFire = false,
                TargetCollider = targetCol,
                Roamer = roamer,
                NativeNpc = nativeNpc,
                LightObj = lightObj,
                Light = light,
            });
        }

        private void BurnDownDestructiblePiece(Collider col, Vector3 firePos)
        {
            if (col == null) return;
            GameObject target = ResolveDestructiblePiece(col);
            if (target == null) return;
            if (IsGroundOrRoad(target.transform, Vector3.up) || IsProtectedSystemObject(target.transform)) return;
            if (IsNativeNpc(target.transform) || target.GetComponentInParent<RoamingNpcHitbox>() != null) return;

            Renderer rend = target.GetComponent<Renderer>();
            if (rend is SkinnedMeshRenderer) return;

            Bounds b = rend != null ? rend.bounds : col.bounds;
            if (b.size.magnitude >= 24f) return;

            if (rend != null && rend.enabled) rend.enabled = false;
            Collider[] pieceCols = target.GetComponents<Collider>();
            for (int c = 0; c < pieceCols.Length; c++)
            {
                if (pieceCols[c] != null && pieceCols[c].enabled)
                {
                    pieceCols[c].enabled = false;
                    disabledTargets.Add(new DisabledTarget { Renderer = c == 0 ? rend : null, Collider = pieceCols[c] });
                }
            }
            if (pieceCols.Length == 0 && rend != null)
            {
                disabledTargets.Add(new DisabledTarget { Renderer = rend, Collider = null });
            }

            SpawnDebrisBurst(b.center, firePos - Vector3.up * 0.5f, 4, Mathf.Clamp(b.size.magnitude * 0.08f, 0.14f, 0.34f), craterPitMat ?? dirtMat);
        }

        private void TrySpreadFireFrom(FireEmitter source, Vector3 pos)
        {
            Collider[] nearby = Physics.OverlapSphere(pos, 2.3f);
            for (int i = 0; i < nearby.Length; i++)
            {
                Collider c = nearby[i];
                if (c == null || c.isTrigger || c == source.TargetCollider) continue;
                Transform t = c.transform;
                if (IsProtectedSystemObject(t) || IsGroundOrRoad(t, Vector3.up)) continue;
                if (t.name.StartsWith("SS", StringComparison.Ordinal)) continue;

                Vector3 pt = c.bounds.center;
                if ((pt - pos).sqrMagnitude < 0.65f) continue;

                RoamingNpcHitbox r = c.GetComponent<RoamingNpcHitbox>() ?? c.GetComponentInParent<RoamingNpcHitbox>();
                if (r != null)
                {
                    AttachWorldFire(r.transform, Vector3.up * 0.75f, pt, 0.42f, 9f, true, false, false, false, null, r, null);
                    return;
                }

                if (UnityEngine.Random.value < 0.38f)
                {
                    Drivetrain dt = c.GetComponentInParent<Drivetrain>();
                    Transform carRoot = dt != null ? dt.transform : null;
                    if (carRoot != null)
                    {
                        AttachWorldFire(carRoot, carRoot.InverseTransformPoint(pt), pt, 0.62f, 18f, true, false, true, false, c, null, null);
                    }
                    else
                    {
                        AttachWorldFire(t, Vector3.zero, pt, 0.46f, 12f, true, false, false, true, c, null, null);
                    }
                    return;
                }
            }
        }

        /// <summary>Crimson plasma impact VFX + scorch + full damage for the GTA 5 Widowmaker laser minigun.</summary>
        public void HandleLaserImpact(RaycastHit hit, Vector3 shotDir, float damage, float impulse, bool applyDamage)
        {
            EnsureAssets();
            Collider col = hit.collider;
            if (col == null) return;

            // Bright crimson-white plasma flash + sparks + rising heat wisp!
            SpawnBillboard(hit.point + hit.normal * 0.05f, Vector3.zero, 0f, 5f, 0.16f, 0.44f, 0.14f, new Color(1.0f, 0.22f, 0.14f, 0.96f), true, sparkTex);
            for (int i = 0; i < 4; i++)
            {
                Vector3 sv = (hit.normal + UnityEngine.Random.insideUnitSphere * 0.9f).normalized * UnityEngine.Random.Range(3.5f, 8.5f);
                SpawnBillboard(hit.point + hit.normal * 0.03f, sv, 7.5f, 2.0f, 0.075f, 0.015f, UnityEngine.Random.Range(0.14f, 0.28f), new Color(1.0f, 0.32f, 0.18f, 0.96f), true, sparkTex);
            }
            SpawnBillboard(hit.point + hit.normal * 0.05f, hit.normal * 0.6f + Vector3.up * 0.5f, -0.2f, 2.6f, 0.10f, 0.42f, 0.45f, new Color(0.28f, 0.26f, 0.26f, 0.36f), false, softCloudTex);

            RoamingNpcHitbox roamer = col.GetComponent<RoamingNpcHitbox>() ?? col.GetComponentInParent<RoamingNpcHitbox>();
            if (roamer != null)
            {
                SpawnBloodBurst(hit.point, hit.normal);
                if (applyDamage) roamer.TakeBullet(hit.point, shotDir, damage, impulse);
                return;
            }

            if (IsNativeNpc(col.transform))
            {
                SpawnBloodBurst(hit.point, hit.normal);
                if (applyDamage) DamageNativeNpc(col.transform, hit.point, shotDir, damage, impulse);
                return;
            }

            SpawnBurnMark(hit.point, hit.normal, col.transform, 0.18f);
        }

        /// <summary>Electric cyan plasma spark burst for the Garry's Mod Physics Gun grab/freeze.</summary>
        public void SpawnPhysGunSparks(Vector3 pos, bool freezeBurst)
        {
            EnsureAssets();
            int count = freezeBurst ? 10 : 3;
            for (int i = 0; i < count; i++)
            {
                Vector3 v = UnityEngine.Random.insideUnitSphere * (freezeBurst ? UnityEngine.Random.Range(2.2f, 5.5f) : UnityEngine.Random.Range(0.8f, 2.2f));
                SpawnBillboard(
                    pos + UnityEngine.Random.insideUnitSphere * 0.06f,
                    v,
                    1.5f,
                    2.6f,
                    freezeBurst ? 0.14f : 0.09f,
                    0.02f,
                    freezeBurst ? UnityEngine.Random.Range(0.22f, 0.42f) : 0.16f,
                    new Color(0.18f, 0.86f, 1.0f, 0.96f),
                    true,
                    sparkTex);
            }
        }

        private void SpawnBurnMark(Vector3 point, Vector3 normal, Transform parent, float size)
        {
            if (burnMarkMat == null) return;
            var go = new GameObject("SSBurnMark");
            go.transform.position = point + normal * 0.008f;
            go.transform.rotation = Quaternion.LookRotation(-normal) * Quaternion.Euler(0f, 0f, UnityEngine.Random.Range(0f, 360f));
            go.transform.localScale = new Vector3(size, size, 1f);
            if (parent != null)
            {
                go.transform.SetParent(parent, true);
            }

            go.AddComponent<MeshFilter>().sharedMesh = particleQuadMesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = burnMarkMat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = true;

            burnMarks.Enqueue(go);
            while (burnMarks.Count > MaxBurnMarks)
            {
                GameObject old = burnMarks.Dequeue();
                if (old != null) UnityEngine.Object.Destroy(old);
            }
        }

        public void HandleBulletImpact(RaycastHit hit, Vector3 shotDir, float damage, float impulse, float holeSize, bool applyDamage)
        {
            EnsureAssets();
            Collider col = hit.collider;
            if (col == null) return;

            // 1. Roaming MSC NPCs
            RoamingNpcHitbox roamer = col.GetComponent<RoamingNpcHitbox>() ?? col.GetComponentInParent<RoamingNpcHitbox>();
            if (roamer != null)
            {
                SpawnBloodBurst(hit.point, hit.normal);
                if (applyDamage)
                {
                    roamer.TakeBullet(hit.point, shotDir, damage, impulse);
                }

                return;
            }

            // 2. Native MSC NPCs (never trigger MSC's grocery/bottle item-dropping FSMs!)
            if (IsNativeNpc(col.transform))
            {
                SpawnBloodBurst(hit.point, hit.normal);
                if (applyDamage)
                {
                    DamageNativeNpc(col.transform, hit.point, shotDir, damage, impulse);
                }

                return;
            }

            // 3. Solid surface hit: bullet hole decal + realistic particle impact!
            SpawnBulletHole(hit.point, hit.normal, col.transform, holeSize);

            bool isGround = IsGroundOrRoad(col.transform, hit.normal);
            bool isCar = col.GetComponentInParent<Drivetrain>() != null || col.GetComponentInParent<CarDynamics>() != null;

            if (isCar)
            {
                SpawnSparks(hit.point, hit.normal, 7);
                SpawnBillboard(hit.point + hit.normal * 0.04f, hit.normal * 0.8f + Vector3.up * 0.35f, -0.1f, 3.0f, 0.08f, 0.32f, 0.32f, new Color(0.72f, 0.72f, 0.70f, 0.28f), false, softCloudTex);
            }
            else if (isGround)
            {
                SpawnDirtPuff(hit.point + Vector3.up * 0.04f, hit.normal, 1.0f);
                SpawnDirtClods(hit.point + Vector3.up * 0.06f, hit.normal, 3, 3.6f, 0.055f);
            }
            else
            {
                // Wall / brick / wood / concrete dust & sparks!
                SpawnSparks(hit.point, hit.normal, 4);
                for (int i = 0; i < 2; i++)
                {
                    Vector3 v = (hit.normal + UnityEngine.Random.insideUnitSphere * 0.45f) * UnityEngine.Random.Range(0.5f, 1.3f) + Vector3.up * 0.3f;
                    SpawnBillboard(hit.point + hit.normal * 0.04f, v, 0.4f, 3.2f, 0.09f, 0.44f, 0.45f, new Color(0.68f, 0.65f, 0.60f, 0.36f), false, softCloudTex);
                }
            }
        }

        public void DetonateRpg(Vector3 center, Vector3 hitNormal, Collider directHit, float radius, float force, bool dealsPhysics, Transform localPlayer)
        {
            EnsureAssets();

            if (localPlayer != null)
            {
                float d = Vector3.Distance(localPlayer.position, center);
                if (d < 45f)
                {
                    CameraShake = Mathf.Max(CameraShake, Mathf.Clamp01(1f - (d / 45f)) * 1.15f);
                }
            }

            // Realistic multi-layered additive fireball flash + billowing soft smoke plumes + bright sparks!
            SpawnBillboard(center + Vector3.up * 0.25f, Vector3.up * 0.8f, 0f, 2.0f, 1.2f, 6.2f, 0.34f, new Color(1f, 0.88f, 0.55f, 0.95f), true, sparkTex);
            for (int i = 0; i < 4; i++)
            {
                Vector3 fv = UnityEngine.Random.insideUnitSphere * 2.8f + Vector3.up * UnityEngine.Random.Range(1.2f, 3.6f);
                SpawnBillboard(center + UnityEngine.Random.insideUnitSphere * 0.5f, fv, -0.3f, 1.8f, 0.9f, 4.4f, UnityEngine.Random.Range(0.38f, 0.62f), new Color(1f, 0.46f, 0.08f, 0.85f), true, softCloudTex);
            }
            for (int i = 0; i < 8; i++)
            {
                Vector3 sv = new Vector3(UnityEngine.Random.Range(-2.6f, 2.6f), UnityEngine.Random.Range(2.4f, 5.8f), UnityEngine.Random.Range(-2.6f, 2.6f));
                SpawnBillboard(center + UnityEngine.Random.insideUnitSphere * 0.9f, sv, -0.35f, 1.25f, 1.1f, 5.6f, UnityEngine.Random.Range(1.6f, 2.8f), new Color(0.16f, 0.16f, 0.15f, 0.62f), false, softCloudTex);
            }
            SpawnSparks(center + Vector3.up * 0.3f, Vector3.up, 18);

            // 1. Ground crater / dirt hole
            RaycastHit groundHit;
            if (TryFindGroundUnder(center, out groundHit, localPlayer))
            {
                SpawnGroundCrater(groundHit.point, groundHit.normal);
                SpawnDirtPuff(groundHit.point + Vector3.up * 0.2f, groundHit.normal, 3.6f);
                SpawnDirtClods(groundHit.point + Vector3.up * 0.25f, groundHit.normal, 12, 11.0f, 0.16f);
            }

            if (!dealsPhysics) return;

            // 2. Scan everything in blast radius
            Collider[] cols = Physics.OverlapSphere(center, radius);
            var pushedBodies = new HashSet<Rigidbody>();
            var wreckedCars = new HashSet<Transform>();
            var shatteredObjects = new HashSet<GameObject>();
            var blastedRoamers = new HashSet<int>();
            var blastedNativeNpcs = new HashSet<int>();
            int shatterBudget = 16;

            if (directHit != null)
            {
                TryShatterOrWreck(directHit, center, radius, force, localPlayer, wreckedCars, shatteredObjects, blastedRoamers, blastedNativeNpcs, ref shatterBudget);
            }

            for (int i = 0; i < cols.Length; i++)
            {
                Collider col = cols[i];
                if (col == null) continue;
                if (localPlayer != null && col.transform.IsChildOf(localPlayer)) continue;

                TryShatterOrWreck(col, center, radius, force, localPlayer, wreckedCars, shatteredObjects, blastedRoamers, blastedNativeNpcs, ref shatterBudget);

                Rigidbody rb = col.attachedRigidbody;
                if (rb != null && !rb.isKinematic && pushedBodies.Add(rb))
                {
                    rb.AddExplosionForce(force, center, radius, 1.85f, ForceMode.Impulse);
                }
            }
        }

        private void TryShatterOrWreck(
            Collider col,
            Vector3 center,
            float radius,
            float force,
            Transform localPlayer,
            HashSet<Transform> wreckedCars,
            HashSet<GameObject> shatteredObjects,
            HashSet<int> blastedRoamers,
            HashSet<int> blastedNativeNpcs,
            ref int shatterBudget)
        {
            if (col == null) return;
            Transform t = col.transform;
            if (localPlayer != null && t.IsChildOf(localPlayer)) return;
            if (t.name.StartsWith("SS", StringComparison.Ordinal) || t.name.IndexOf("dildo", StringComparison.OrdinalIgnoreCase) >= 0) return;

            // A. Roaming MSC NPCs (never shatter bodymesh into debris cubes!)
            RoamingNpcHitbox roamer = col.GetComponent<RoamingNpcHitbox>() ?? col.GetComponentInParent<RoamingNpcHitbox>();
            if (roamer != null)
            {
                if (blastedRoamers.Add(roamer.SlotIndex))
                {
                    SpawnBloodBurst(t.position + Vector3.up * 0.9f, Vector3.up);
                    roamer.TakeExplosion(center, radius, force);
                }

                return;
            }

            // B. Native MSC NPCs (never shatter bodymesh into shirt-textured cubes and never trigger item-drop FSMs!)
            if (IsNativeNpc(t))
            {
                Transform npcRoot = FindNativeNpcRoot(t);
                int id = npcRoot.GetInstanceID();
                if (blastedNativeNpcs.Add(id))
                {
                    SpawnBloodBurst(t.position + Vector3.up * 0.9f, Vector3.up);
                    Vector3 away = (t.position - center).normalized;
                    DamageNativeNpc(t, t.position, away, 400f, force * 0.08f);
                }

                return;
            }

            // C. Vehicles -> Break into pieces!
            Drivetrain dt = col.GetComponentInParent<Drivetrain>();
            CarDynamics cd = dt == null ? col.GetComponentInParent<CarDynamics>() : null;
            Transform carRoot = dt != null ? dt.transform : (cd != null ? cd.transform : null);
            if (carRoot != null)
            {
                if (wreckedCars.Add(carRoot))
                {
                    BreakCarIntoPieces(carRoot, center, radius, force, localPlayer);
                }

                return;
            }

            // D. Buildings, Player House, Walls, Roofs, Doors, Furniture, Trees, Props!
            if (shatterBudget <= 0) return;
            if (IsGroundOrRoad(t, Vector3.up) || IsProtectedSystemObject(t)) return;

            GameObject target = ResolveDestructiblePiece(col);
            if (target == null || !shatteredObjects.Add(target)) return;
            if (IsNativeNpc(target.transform) || target.GetComponentInParent<RoamingNpcHitbox>() != null) return;

            Renderer rend = target.GetComponent<Renderer>();
            if (rend is SkinnedMeshRenderer) return; // Never turn character/NPC skinned meshes into blocks!

            float distToBlast = Vector3.Distance(col.bounds.center, center);
            if (distToBlast > radius * 0.78f) return;

            Bounds b = rend != null ? rend.bounds : col.bounds;
            float sizeMag = b.size.magnitude;
            Material pieceMat = rend != null ? rend.sharedMaterial : FindObjectMaterial(target.transform);

            if (sizeMag < 28f)
            {
                if (rend != null && rend.enabled)
                {
                    rend.enabled = false;
                }

                Collider[] pieceCols = target.GetComponents<Collider>();
                for (int c = 0; c < pieceCols.Length; c++)
                {
                    if (pieceCols[c] != null && pieceCols[c].enabled)
                    {
                        pieceCols[c].enabled = false;
                        disabledTargets.Add(new DisabledTarget { Renderer = c == 0 ? rend : null, Collider = pieceCols[c] });
                    }
                }
                if (pieceCols.Length == 0 && rend != null)
                {
                    disabledTargets.Add(new DisabledTarget { Renderer = rend, Collider = null });
                }

                int chunkCount = Mathf.Clamp((int)(sizeMag * 1.1f), 4, 8);
                SpawnDebrisBurst(b.center, center, chunkCount, Mathf.Clamp(sizeMag * 0.10f, 0.14f, 0.42f), pieceMat ?? dirtMat);
                shatterBudget--;
            }
            else
            {
                SpawnDebrisBurst(center + Vector3.up * 0.4f, center, 8, 0.28f, pieceMat ?? dirtMat);
                shatterBudget -= 2;
            }
        }

        private void BreakCarIntoPieces(Transform carRoot, Vector3 center, float radius, float force, Transform localPlayer)
        {
            bool localInside = localPlayer != null && localPlayer.IsChildOf(carRoot);

            if (!localInside)
            {
                Joint[] joints = carRoot.GetComponentsInChildren<Joint>(false);
                int snapped = 0;
                for (int i = 0; i < joints.Length && snapped < 18; i++)
                {
                    Joint j = joints[i];
                    if (j == null) continue;
                    if (j.transform.name.IndexOf("wheel", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    Rigidbody jrb = j.GetComponent<Rigidbody>();
                    UnityEngine.Object.Destroy(j);
                    if (jrb != null)
                    {
                        jrb.isKinematic = false;
                        jrb.transform.parent = null;
                        jrb.AddExplosionForce(force * 0.35f, center, radius, 2.2f, ForceMode.Impulse);
                        jrb.AddTorque(UnityEngine.Random.insideUnitSphere * 65f, ForceMode.Impulse);
                    }

                    snapped++;
                }
            }

            Transform windshield = carRoot.Find("Windshield");
            if (windshield != null)
            {
                PlayMakerFSM[] fsms = windshield.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < fsms.Length; i++)
                {
                    FsmBool damaged = fsms[i].FsmVariables.FindFsmBool("Damaged");
                    if (damaged != null) damaged.Value = true;
                    fsms[i].SendEvent("BREAK");
                }
            }

            Material carMat = FindObjectMaterial(carRoot) ?? dirtMat;
            SpawnDebrisBurst(carRoot.position + Vector3.up * 0.7f, center, 10, 0.28f, carMat);

            Rigidbody carRb = carRoot.GetComponent<Rigidbody>();
            if (carRb != null && !carRb.isKinematic)
            {
                carRb.AddExplosionForce(force * 1.15f, center, radius, 2.1f, ForceMode.Impulse);
                carRb.AddTorque(UnityEngine.Random.insideUnitSphere * 350f, ForceMode.Impulse);
            }

            fires.Add(new FireEmitter
            {
                Anchor = carRoot,
                LocalOffset = Vector3.up * 0.45f,
                WorldPos = carRoot.position + Vector3.up * 0.45f,
                Radius = 0.65f,
                Remaining = 22f,
                NextPuff = 0f,
                IsCar = true,
                DealsDamage = false,
            });
        }

        private void DamageNativeNpc(Transform hitTransform, Vector3 hitPoint, Vector3 shotDir, float damage, float impulse)
        {
            Transform root = FindNativeNpcRoot(hitTransform);
            int id = root.GetInstanceID();

            float cooldownUntil;
            if (nativeNpcRespawn.TryGetValue(id, out cooldownUntil) && Time.time < cooldownUntil)
            {
                return;
            }

            float hp;
            if (!nativeNpcHp.TryGetValue(id, out hp))
            {
                hp = 100f;
            }

            hp -= damage;
            nativeNpcHp[id] = hp;

            Rigidbody rb = hitTransform.GetComponentInParent<Rigidbody>();
            if (rb != null && !rb.isKinematic)
            {
                rb.AddForce((shotDir + Vector3.up * 0.35f) * Mathf.Clamp(impulse * 0.35f, 35f, 260f), ForceMode.Impulse);
            }

            if (hp <= 0f)
            {
                nativeNpcHp[id] = 100f;
                nativeNpcRespawn[id] = Time.time + 60f;

                // Record original upright pose so this native MSC NPC recovers cleanly after ~60 seconds.
                downedNativeNpcs.Add(new DownedNativeNpc
                {
                    Root = root,
                    SavedPos = root.position,
                    SavedRot = root.rotation,
                    RespawnAt = Time.time + 60f,
                });

                // Play embedded hi.mp3 death sound!
                AudioClip deathClip = WeaponAudio.NpcDeath;
                if (deathClip != null)
                {
                    AudioSource.PlayClipAtPoint(deathClip, hitPoint + Vector3.up * 0.4f, 1.0f);
                }

                // Do NOT send MSC's KNOCKOUT/HIT FSM events that drop shopping bags/milk/beer into the yard!
                // Instead, collapse the NPC cleanly in place via tilt/impulse while stripping any carried drop-items.
                StripCarriedDropItems(root);
                if (rb != null && !rb.isKinematic)
                {
                    rb.AddTorque(UnityEngine.Random.insideUnitSphere * 45f, ForceMode.Impulse);
                }
            }
        }

        private static void StripCarriedDropItems(Transform npcRoot)
        {
            Transform[] children = npcRoot.GetComponentsInChildren<Transform>(true);
            for (int i = children.Length - 1; i >= 0; i--)
            {
                Transform c = children[i];
                if (c == null || c == npcRoot) continue;
                string n = c.name.ToLowerInvariant();
                if (n.Contains("itemx") || n.Contains("shopping") || n.Contains("bag")
                    || n.Contains("bottle") || n.Contains("booze") || n.Contains("beer")
                    || n.Contains("milk") || n.Contains("kilju"))
                {
                    c.gameObject.SetActive(false);
                }
            }
        }

        private static Transform FindNativeNpcRoot(Transform t)
        {
            Transform cur = t;
            Transform best = t;
            while (cur != null)
            {
                string n = cur.name;
                if (n == "HUMANS" || n == "Walkers" || n == "Randomizer" || n == "JOBS" || n == "YARD")
                {
                    return best;
                }

                best = cur;
                cur = cur.parent;
            }

            return best;
        }

        private void SpawnBulletHole(Vector3 point, Vector3 normal, Transform parent, float size)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = "SSBulletHole";
            Collider c = go.GetComponent<Collider>();
            if (c != null) UnityEngine.Object.Destroy(c);

            go.transform.position = point + normal * 0.006f;
            go.transform.rotation = Quaternion.LookRotation(-normal) * Quaternion.Euler(0f, 0f, UnityEngine.Random.Range(0f, 360f));
            go.transform.localScale = new Vector3(size, size, 1f);
            if (parent != null)
            {
                go.transform.SetParent(parent, true);
            }

            Renderer r = go.GetComponent<Renderer>();
            if (r != null)
            {
                r.sharedMaterial = bulletHoleMat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = true;
            }

            bulletHoles.Enqueue(go);
            while (bulletHoles.Count > MaxBulletHoles)
            {
                GameObject old = bulletHoles.Dequeue();
                if (old != null) UnityEngine.Object.Destroy(old);
            }
        }

        private void SpawnGroundCrater(Vector3 point, Vector3 normal)
        {
            EnsureCraterMeshes();
            var root = new GameObject("SSCrater");
            root.transform.position = point + normal * 0.02f;
            root.transform.rotation = Quaternion.FromToRotation(Vector3.up, normal) * Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f);

            var pit = new GameObject("CraterPit");
            pit.transform.parent = root.transform;
            pit.transform.localPosition = Vector3.zero;
            pit.transform.localRotation = Quaternion.identity;
            pit.AddComponent<MeshFilter>().sharedMesh = craterMesh;
            MeshRenderer pitR = pit.AddComponent<MeshRenderer>();
            pitR.sharedMaterial = craterPitMat;
            pitR.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            pitR.receiveShadows = true;

            var rim = new GameObject("CraterRim");
            rim.transform.parent = root.transform;
            rim.transform.localPosition = Vector3.zero;
            rim.transform.localRotation = Quaternion.identity;
            rim.AddComponent<MeshFilter>().sharedMesh = craterRimMesh;
            MeshRenderer rimR = rim.AddComponent<MeshRenderer>();
            rimR.sharedMaterial = craterRimMat;
            rimR.receiveShadows = true;
            MeshCollider rimCol = rim.AddComponent<MeshCollider>();
            rimCol.sharedMesh = craterRimMesh;

            craters.Enqueue(root);
            while (craters.Count > MaxCraters)
            {
                GameObject old = craters.Dequeue();
                if (old != null) UnityEngine.Object.Destroy(old);
            }
        }

        private void SpawnDebrisBurst(Vector3 origin, Vector3 blastCenter, int count, float baseScale, Material mat)
        {
            for (int i = 0; i < count; i++)
            {
                if (debris.Count >= MaxDebrisChunks)
                {
                    if (debris[0].Go != null) UnityEngine.Object.Destroy(debris[0].Go);
                    debris.RemoveAt(0);
                }

                GameObject chunk = GameObject.CreatePrimitive(PrimitiveType.Cube);
                chunk.name = "SSDebris";
                chunk.transform.position = origin + UnityEngine.Random.insideUnitSphere * 0.65f;
                chunk.transform.rotation = UnityEngine.Random.rotation;
                // Flat irregular splinter/plank/shard proportions (never bulky solid cubes!)
                chunk.transform.localScale = new Vector3(
                    baseScale * UnityEngine.Random.Range(0.70f, 1.65f),
                    baseScale * UnityEngine.Random.Range(0.12f, 0.32f),
                    baseScale * UnityEngine.Random.Range(0.35f, 0.95f));

                Renderer r = chunk.GetComponent<Renderer>();
                if (r != null && mat != null)
                {
                    r.sharedMaterial = mat;
                }

                Rigidbody rb = chunk.AddComponent<Rigidbody>();
                rb.mass = Mathf.Clamp(baseScale * 22f, 1.5f, 18f);
                Vector3 dir = (chunk.transform.position - blastCenter);
                if (dir.sqrMagnitude < 0.05f) dir = Vector3.up;
                dir = (dir.normalized + Vector3.up * UnityEngine.Random.Range(0.45f, 1.15f)).normalized;
                rb.velocity = dir * UnityEngine.Random.Range(7f, 17f);
                rb.angularVelocity = UnityEngine.Random.insideUnitSphere * 12f;

                debris.Add(new DebrisPiece { Go = chunk, Age = 0f, Life = UnityEngine.Random.Range(7f, 12f) });
            }
        }

        private void SpawnDirtClods(Vector3 origin, Vector3 normal, int count, float speed, float scale)
        {
            for (int i = 0; i < count; i++)
            {
                if (debris.Count >= MaxDebrisChunks)
                {
                    if (debris[0].Go != null) UnityEngine.Object.Destroy(debris[0].Go);
                    debris.RemoveAt(0);
                }

                GameObject clod = GameObject.CreatePrimitive(PrimitiveType.Cube);
                clod.name = "SSDebrisDirt";
                Collider col = clod.GetComponent<Collider>();
                if (col != null) UnityEngine.Object.Destroy(col);

                clod.transform.position = origin + UnityEngine.Random.insideUnitSphere * 0.30f;
                clod.transform.rotation = UnityEngine.Random.rotation;
                clod.transform.localScale = new Vector3(
                    scale * UnityEngine.Random.Range(0.5f, 1.3f),
                    scale * UnityEngine.Random.Range(0.3f, 0.8f),
                    scale * UnityEngine.Random.Range(0.5f, 1.3f));
                clod.GetComponent<Renderer>().sharedMaterial = dirtMat;

                Rigidbody rb = clod.AddComponent<Rigidbody>();
                rb.mass = 1.0f;
                Vector3 dir = (normal + UnityEngine.Random.insideUnitSphere * 0.7f + Vector3.up * 0.65f).normalized;
                rb.velocity = dir * UnityEngine.Random.Range(speed * 0.55f, speed * 1.1f);
                rb.angularVelocity = UnityEngine.Random.insideUnitSphere * 14f;

                debris.Add(new DebrisPiece { Go = clod, Age = 0f, Life = UnityEngine.Random.Range(2.2f, 4.5f) });
            }
        }

        private void SpawnDirtPuff(Vector3 origin, Vector3 normal, float scaleMult)
        {
            for (int i = 0; i < 3; i++)
            {
                Vector3 vel = (normal + UnityEngine.Random.insideUnitSphere * 0.55f) * UnityEngine.Random.Range(0.8f, 2.2f) * scaleMult + Vector3.up * (0.9f * scaleMult);
                SpawnBillboard(
                    origin + UnityEngine.Random.insideUnitSphere * (0.15f * scaleMult),
                    vel,
                    1.2f,
                    2.6f,
                    0.18f * scaleMult,
                    0.85f * scaleMult,
                    0.55f + 0.15f * scaleMult,
                    new Color(0.45f, 0.35f, 0.24f, 0.52f),
                    false,
                    softCloudTex);
            }
        }

        private void SpawnSparks(Vector3 origin, Vector3 normal, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Vector3 vel = (normal + UnityEngine.Random.insideUnitSphere * 0.85f).normalized * UnityEngine.Random.Range(3.2f, 9.2f);
                SpawnBillboard(
                    origin + normal * 0.02f,
                    vel,
                    9.81f,
                    1.8f,
                    0.075f,
                    0.015f,
                    UnityEngine.Random.Range(0.12f, 0.26f),
                    new Color(1.0f, 0.84f, 0.32f, 0.95f),
                    true,
                    sparkTex);
            }
        }

        private void SpawnBloodBurst(Vector3 origin, Vector3 normal)
        {
            for (int i = 0; i < 5; i++)
            {
                Vector3 vel = (normal + UnityEngine.Random.insideUnitSphere * 0.65f).normalized * UnityEngine.Random.Range(1.0f, 3.2f);
                SpawnBillboard(
                    origin + UnityEngine.Random.insideUnitSphere * 0.06f,
                    vel,
                    3.2f,
                    3.0f,
                    0.12f,
                    0.42f,
                    UnityEngine.Random.Range(0.28f, 0.52f),
                    new Color(0.55f, 0.03f, 0.03f, 0.78f),
                    false,
                    bloodMistTex);
            }
        }

        private void SpawnBillboard(
            Vector3 pos,
            Vector3 vel,
            float gravity,
            float drag,
            float startScale,
            float endScale,
            float life,
            Color color,
            bool additive,
            Texture2D tex)
        {
            while (puffs.Count >= MaxPuffs)
            {
                if (puffs[0].Go != null) UnityEngine.Object.Destroy(puffs[0].Go);
                if (puffs[0].Mat != null) UnityEngine.Object.Destroy(puffs[0].Mat);
                puffs.RemoveAt(0);
            }

            var go = new GameObject("SSParticle");
            go.transform.position = pos;
            go.transform.localScale = new Vector3(startScale, startScale, 1f);
            Camera cam = Camera.main;
            float roll = UnityEngine.Random.Range(0f, 360f);
            if (cam != null)
            {
                go.transform.rotation = cam.transform.rotation * Quaternion.Euler(0f, 0f, roll);
            }

            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = particleQuadMesh;

            Shader sh = additive ? additiveParticleShader : alphaParticleShader;
            var mat = new Material(sh);
            mat.mainTexture = tex ?? softCloudTex;
            string prop = mat.HasProperty("_TintColor") ? "_TintColor" : "_Color";
            mat.SetColor(prop, color);

            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;

            puffs.Add(new BillboardPuff
            {
                Go = go,
                Mat = mat,
                BaseColor = color,
                Velocity = vel,
                Gravity = gravity,
                Drag = drag,
                Age = 0f,
                Life = life,
                StartScale = startScale,
                EndScale = endScale,
                Roll = roll,
                RollSpeed = UnityEngine.Random.Range(-70f, 70f),
                ColorProp = prop,
            });
        }

        public void RepairAll()
        {
            for (int i = 0; i < disabledTargets.Count; i++)
            {
                if (disabledTargets[i].Renderer != null) disabledTargets[i].Renderer.enabled = true;
                if (disabledTargets[i].Collider != null) disabledTargets[i].Collider.enabled = true;
            }
            disabledTargets.Clear();

            while (craters.Count > 0)
            {
                GameObject c = craters.Dequeue();
                if (c != null) UnityEngine.Object.Destroy(c);
            }

            while (bulletHoles.Count > 0)
            {
                GameObject h = bulletHoles.Dequeue();
                if (h != null) UnityEngine.Object.Destroy(h);
            }

            while (burnMarks.Count > 0)
            {
                GameObject bm = burnMarks.Dequeue();
                if (bm != null) UnityEngine.Object.Destroy(bm);
            }

            for (int i = 0; i < debris.Count; i++)
            {
                if (debris[i].Go != null) UnityEngine.Object.Destroy(debris[i].Go);
            }
            debris.Clear();
            for (int i = 0; i < fires.Count; i++)
            {
                if (fires[i].LightObj != null) UnityEngine.Object.Destroy(fires[i].LightObj);
            }
            fires.Clear();
        }

        private static bool TryFindGroundUnder(Vector3 center, out RaycastHit bestHit, Transform localPlayer)
        {
            bestHit = default(RaycastHit);
            RaycastHit[] hits = Physics.RaycastAll(center + Vector3.up * 1.8f, Vector3.down, 4.2f);
            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i].collider;
                if (c == null || c.isTrigger) continue;
                if (localPlayer != null && c.transform.IsChildOf(localPlayer)) continue;
                if (c.transform.name.StartsWith("SS", StringComparison.Ordinal)) continue;
                if (hits[i].normal.y < 0.55f) continue;
                if (IsGroundOrRoad(c.transform, hits[i].normal) && hits[i].distance < bestDist)
                {
                    bestDist = hits[i].distance;
                    bestHit = hits[i];
                    found = true;
                }
            }

            return found;
        }

        private static bool IsGroundOrRoad(Transform t, Vector3 normal)
        {
            if (t == null) return false;
            Transform cur = t;
            while (cur != null)
            {
                string n = cur.name;
                if (n.IndexOf("TERRAIN", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("ROAD", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("GROUND", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("ASPHALT", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.IndexOf("LAKE", StringComparison.OrdinalIgnoreCase) >= 0
                    || n.Equals("MAP", StringComparison.OrdinalIgnoreCase)
                    || (n.Equals("Colliders", StringComparison.OrdinalIgnoreCase) && cur.parent != null && cur.parent.name == "MAP"))
                {
                    return true;
                }

                cur = cur.parent;
            }

            Collider col = t.GetComponent<Collider>();
            if (col != null && normal.y > 0.65f && (col.bounds.size.x > 35f || col.bounds.size.z > 35f))
            {
                return true;
            }

            return false;
        }

        private static bool IsProtectedSystemObject(Transform t)
        {
            Transform cur = t;
            while (cur != null)
            {
                string n = cur.name;
                if (n == "PLAYER" || n == "Systems" || n == "SummerSync" || n == "MasterAudio" || n == "RadioChannels")
                {
                    return true;
                }

                cur = cur.parent;
            }

            return false;
        }

        private static bool IsNativeNpc(Transform t)
        {
            Transform cur = t;
            while (cur != null)
            {
                string n = cur.name;
                if (n == "HUMANS" || n == "KILJUGUY" || n == "UncleWalking" || n == "ChurchGrandma"
                    || n == "FIGHTER" || n == "FighterPub" || n == "Teimo" || n == "Fleetari"
                    || n == "bodymesh" || n == "Char" || n == "skeleton"
                    || n.IndexOf("Hiker", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }

                cur = cur.parent;
            }

            return false;
        }

        private static GameObject ResolveDestructiblePiece(Collider col)
        {
            if (col.GetComponent<Renderer>() != null) return col.gameObject;
            Transform p = col.transform.parent;
            if (p != null && p.GetComponent<Renderer>() != null) return p.gameObject;
            Renderer child = col.GetComponentInChildren<Renderer>();
            return child != null ? child.gameObject : col.gameObject;
        }

        private static Material FindObjectMaterial(Transform t)
        {
            if (t == null) return null;
            Renderer r = t.GetComponent<Renderer>() ?? t.GetComponentInChildren<Renderer>();
            return r != null ? r.sharedMaterial : null;
        }

        private void EnsureAssets()
        {
            if (bulletHoleMat != null) return;

            particleQuadMesh = BuildParticleQuadMesh();

            // Prefer MSC's own verified BreathSmoke particle shader so smoke renders identically on Windows & Proton/DXVK.
            Shader nativeSmokeShader = null;
            PlayerActions actions = PlayerActions.Current;
            if (actions != null && actions.Breath != null)
            {
                Renderer br = actions.Breath.GetComponent<Renderer>();
                if (br != null && br.sharedMaterial != null)
                {
                    nativeSmokeShader = br.sharedMaterial.shader;
                }
            }

            alphaParticleShader = nativeSmokeShader
                ?? Shader.Find("Particles/Alpha Blended")
                ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended")
                ?? Shader.Find("Transparent/Diffuse")
                ?? Shader.Find("Legacy Shaders/Transparent/Diffuse")
                ?? MeshBundle.DiffuseShader;

            additiveParticleShader = Shader.Find("Particles/Additive")
                ?? Shader.Find("Legacy Shaders/Particles/Additive")
                ?? alphaParticleShader;

            Shader transparent = Shader.Find("Legacy Shaders/Transparent/Diffuse")
                ?? Shader.Find("Transparent/Diffuse")
                ?? alphaParticleShader;

            bulletHoleTex = MakeBulletHoleTexture();
            bulletHoleMat = new Material(transparent);
            bulletHoleMat.mainTexture = bulletHoleTex;
            bulletHoleMat.color = Color.white;

            burnMarkMat = new Material(transparent);
            burnMarkMat.mainTexture = MakeSoftCloudTexture();
            burnMarkMat.color = new Color(0.05f, 0.04f, 0.04f, 0.78f);

            softCloudTex = MakeSoftCloudTexture();
            sparkTex = MakeSparkStarTexture();
            bloodMistTex = MakeBloodMistTexture();
            vapeSmokeTex = new[]
            {
                MakeVapeCloudTexture(101),
                MakeVapeCloudTexture(307),
                MakeVapeCloudTexture(733),
            };

            Texture2D dirtTex = FindGameTexture("car_rust", "asphalt_detail", "charred_wood");
            dirtMat = new Material(MeshBundle.DiffuseShader);
            if (dirtTex != null) dirtMat.mainTexture = dirtTex;
            dirtMat.color = new Color(0.42f, 0.30f, 0.19f, 1f);

            craterPitMat = new Material(MeshBundle.DiffuseShader);
            Texture2D charTex = FindGameTexture("charred_wood", "car_rust", "asphalt_detail");
            if (charTex != null) craterPitMat.mainTexture = charTex;
            craterPitMat.color = new Color(0.16f, 0.12f, 0.09f, 1f);

            craterRimMat = new Material(MeshBundle.DiffuseShader);
            if (dirtTex != null) craterRimMat.mainTexture = dirtTex;
            craterRimMat.color = new Color(0.46f, 0.34f, 0.22f, 1f);
        }

        private void EnsureCraterMeshes()
        {
            if (craterMesh != null) return;

            const int segs = 16;
            const float rInner = 1.65f;
            const float rPeak = 2.25f;
            const float rOuter = 3.15f;

            var pitVerts = new Vector3[segs + 1];
            var pitUvs = new Vector2[segs + 1];
            var pitTris = new int[segs * 3];
            pitVerts[0] = new Vector3(0f, -0.10f, 0f);
            pitUvs[0] = new Vector2(0.5f, 0.5f);
            for (int i = 0; i < segs; i++)
            {
                float a = i * (6.283185f / segs);
                float jag = 0.90f + 0.18f * Mathf.Sin(i * 3.7f);
                pitVerts[i + 1] = new Vector3(Mathf.Cos(a) * rInner * jag, 0.04f, Mathf.Sin(a) * rInner * jag);
                pitUvs[i + 1] = new Vector2(0.5f + Mathf.Cos(a) * 0.5f, 0.5f + Mathf.Sin(a) * 0.5f);
                int next = (i + 1) % segs;
                pitTris[i * 3] = 0;
                pitTris[i * 3 + 1] = next + 1;
                pitTris[i * 3 + 2] = i + 1;
            }

            craterMesh = new Mesh { name = "SSCraterPit", vertices = pitVerts, uv = pitUvs, triangles = pitTris };
            craterMesh.RecalculateNormals();
            craterMesh.RecalculateBounds();

            var rimVerts = new Vector3[segs * 3];
            var rimUvs = new Vector2[segs * 3];
            var rimTris = new int[segs * 12];
            for (int i = 0; i < segs; i++)
            {
                float a = i * (6.283185f / segs);
                float jag = 0.90f + 0.18f * Mathf.Sin(i * 3.7f);
                float ca = Mathf.Cos(a);
                float sa = Mathf.Sin(a);
                rimVerts[i * 3 + 0] = new Vector3(ca * rInner * jag, 0.02f, sa * rInner * jag);
                rimVerts[i * 3 + 1] = new Vector3(ca * rPeak * jag, 0.26f + 0.07f * Mathf.Cos(i * 2.9f), sa * rPeak * jag);
                rimVerts[i * 3 + 2] = new Vector3(ca * rOuter * jag, -0.04f, sa * rOuter * jag);
                rimUvs[i * 3 + 0] = new Vector2(i / (float)segs * 3f, 0f);
                rimUvs[i * 3 + 1] = new Vector2(i / (float)segs * 3f, 0.5f);
                rimUvs[i * 3 + 2] = new Vector2(i / (float)segs * 3f, 1f);

                int ni = (i + 1) % segs;
                int b0 = i * 3;
                int b1 = ni * 3;
                int t = i * 12;
                rimTris[t + 0] = b0 + 0; rimTris[t + 1] = b1 + 1; rimTris[t + 2] = b0 + 1;
                rimTris[t + 3] = b0 + 0; rimTris[t + 4] = b1 + 0; rimTris[t + 5] = b1 + 1;
                rimTris[t + 6] = b0 + 1; rimTris[t + 7] = b1 + 2; rimTris[t + 8] = b0 + 2;
                rimTris[t + 9] = b0 + 1; rimTris[t + 10] = b1 + 1; rimTris[t + 11] = b1 + 2;
            }

            craterRimMesh = new Mesh { name = "SSCraterRim", vertices = rimVerts, uv = rimUvs, triangles = rimTris };
            craterRimMesh.RecalculateNormals();
            craterRimMesh.RecalculateBounds();
        }

        private static Texture2D FindGameTexture(params string[] names)
        {
            Texture2D[] all = Resources.FindObjectsOfTypeAll<Texture2D>();
            for (int n = 0; n < names.Length; n++)
            {
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && string.Equals(all[i].name, names[n], StringComparison.OrdinalIgnoreCase))
                    {
                        return all[i];
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Builds a unit billboard quad with EXPLICIT opaque white vertex colors on all 4 vertices.
        /// Unity 5's Particles/Alpha Blended shader multiplies by vertex COLOR; CreatePrimitive(Quad)
        /// omits the vertex color stream, which can sample as (0,0,0,0) under Proton/DXVK and hide particles!
        /// </summary>
        public static Mesh BuildParticleQuadMesh()
        {
            var mesh = new Mesh();
            mesh.name = "SSParticleQuad";
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f),
            };
            mesh.normals = new[]
            {
                Vector3.back,
                Vector3.back,
                Vector3.back,
                Vector3.back,
            };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(0f, 1f),
                new Vector2(1f, 1f),
            };
            mesh.colors32 = new[]
            {
                new Color32(255, 255, 255, 255),
                new Color32(255, 255, 255, 255),
                new Color32(255, 255, 255, 255),
                new Color32(255, 255, 255, 255),
            };
            mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Texture2D MakeVapeCloudTexture(int seed)
        {
            // 128x128 4-octave domain-warped fBM volumetric cloud puff with rich creamy core and smooth
            // zero-alpha edge falloff well inside the quad border (ZERO blocky edges!).
            const int size = 128;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var px = new Color32[size * size];

            for (int y = 0; y < size; y++)
            {
                float ny = (y / (float)(size - 1)) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float nx = (x / (float)(size - 1)) * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    if (r >= 0.94f)
                    {
                        px[y * size + x] = new Color32(255, 255, 255, 0);
                        continue;
                    }

                    // Smooth radial falloff reaching exact 0 well inside the quad edge.
                    float edge = Mathf.Clamp01(1f - (r / 0.93f));
                    float radial = edge * edge * (3f - 2f * edge);
                    radial = Mathf.Pow(radial, 1.12f);

                    // Domain-warped 4-octave smooth fBM noise for realistic curling vapor tendrils.
                    float u = (x / (float)size) * 3.5f;
                    float v = (y / (float)size) * 3.5f;
                    float wx = ValueFbm(u + 1.7f, v + 9.2f, seed + 17) - 0.5f;
                    float wy = ValueFbm(u + 8.3f, v + 2.8f, seed + 53) - 0.5f;
                    float n = ValueFbm(u + wx * 0.90f, v + wy * 0.90f, seed);

                    // Creamy inner body + organically curling wispy edges.
                    float innerCore = Mathf.SmoothStep(0.55f, 0.0f, r) * 0.42f;
                    float density = Mathf.Clamp01(radial * (Mathf.Lerp(0.45f, 1.0f, Mathf.SmoothStep(0.15f, 0.80f, n)) + innerCore));
                    byte shade = (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(226f, 255f, n * 0.60f + radial * 0.40f)), 210, 255);
                    byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(density * 255f), 0, 255);
                    px[y * size + x] = new Color32(shade, shade, 255, a);
                }
            }

            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        private static float ValueFbm(float x, float y, int seed)
        {
            float sum = 0f;
            float amp = 0.52f;
            float freq = 1.0f;
            float norm = 0f;
            for (int oct = 0; oct < 4; oct++)
            {
                sum += SmoothValueNoise(x * freq, y * freq, seed + oct * 97) * amp;
                norm += amp;
                freq *= 2.05f;
                amp *= 0.48f;
            }

            return sum / norm;
        }

        private static float SmoothValueNoise(float x, float y, int seed)
        {
            int ix = Mathf.FloorToInt(x);
            int iy = Mathf.FloorToInt(y);
            float fx = x - ix;
            float fy = y - iy;
            float sx = fx * fx * (3f - 2f * fx);
            float sy = fy * fy * (3f - 2f * fy);

            float v00 = Hash2D(ix, iy, seed);
            float v10 = Hash2D(ix + 1, iy, seed);
            float v01 = Hash2D(ix, iy + 1, seed);
            float v11 = Hash2D(ix + 1, iy + 1, seed);

            float a = v00 + (v10 - v00) * sx;
            float b = v01 + (v11 - v01) * sx;
            return a + (b - a) * sy;
        }

        private static float Hash2D(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= (h >> 16);
                return (h & 0x00FFFFFFu) / 16777215f;
            }
        }

        private static Texture2D MakeSoftCloudTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - 31.5f) / 31.5f;
                    float dy = (y - 31.5f) / 31.5f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = Mathf.Atan2(dy, dx);
                    float puff = 0.88f + 0.14f * Mathf.Sin(ang * 3f + 0.5f) + 0.08f * Mathf.Cos(ang * 5f - 1.1f);
                    float d = r / puff;
                    float alpha = Mathf.Clamp01(1f - d);
                    alpha = alpha * alpha * (3f - 2f * alpha);
                    byte a = (byte)(alpha * 255f);
                    px[y * size + x] = new Color32(255, 255, 255, a);
                }
            }

            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        public static Texture2D MakeSparkStarTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - 31.5f) / 31.5f;
                    float dy = (y - 31.5f) / 31.5f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = Mathf.Atan2(dy, dx);
                    float rays = Mathf.Pow(Mathf.Abs(Mathf.Cos(ang * 3f)), 5f) * 0.55f
                        + Mathf.Pow(Mathf.Abs(Mathf.Sin(ang * 5f + 0.6f)), 6f) * 0.45f;
                    float core = Mathf.Exp(-r * r * 11f);
                    float star = Mathf.Clamp01(1f - r) * rays * Mathf.Exp(-r * 2.2f);
                    float val = Mathf.Clamp01(core + star);
                    byte a = (byte)(val * 255f);
                    px[y * size + x] = new Color32(255, 245, 200, a);
                }
            }

            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        private static Texture2D MakeBloodMistTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - 31.5f) / 31.5f;
                    float dy = (y - 31.5f) / 31.5f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = Mathf.Atan2(dy, dx);
                    float splat = 0.72f + 0.25f * Mathf.Sin(ang * 7f) * Mathf.Cos(ang * 3f + 0.8f);
                    float alpha = Mathf.Clamp01((splat - r) * 2.8f);
                    byte a = (byte)(alpha * 255f);
                    px[y * size + x] = new Color32(255, 255, 255, a);
                }
            }

            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        private static Texture2D MakeBulletHoleTexture()
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true);
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x - 31.5f) / 31.5f;
                    float dy = (y - 31.5f) / 31.5f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = Mathf.Atan2(dy, dx);
                    float jag = 0.08f * Mathf.Sin(ang * 7f) + 0.05f * Mathf.Cos(ang * 13f);
                    float rr = r + jag;

                    if (rr < 0.34f)
                    {
                        px[y * size + x] = new Color32(10, 10, 12, 245);
                    }
                    else if (rr < 0.56f)
                    {
                        float u = (rr - 0.34f) / 0.22f;
                        byte v = (byte)Mathf.Lerp(32f, 95f, u);
                        byte a = (byte)Mathf.Lerp(230f, 150f, u);
                        px[y * size + x] = new Color32(v, (byte)(v * 0.95f), (byte)(v * 0.90f), a);
                    }
                    else if (rr < 0.88f)
                    {
                        float u = (rr - 0.56f) / 0.32f;
                        float crack = Mathf.Pow(Mathf.Abs(Mathf.Sin(ang * 5f + 0.4f)), 8f) * (1f - u);
                        byte a = (byte)(Mathf.Clamp01((1f - u) * 0.42f + crack * 0.45f) * 255f);
                        px[y * size + x] = new Color32(28, 26, 24, a);
                    }
                    else
                    {
                        px[y * size + x] = new Color32(0, 0, 0, 0);
                    }
                }
            }

            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        public void Dispose()
        {
            if (Active == this) Active = null;
            downedNativeNpcs.Clear();
            RepairAll();
            for (int i = 0; i < puffs.Count; i++)
            {
                if (puffs[i].Go != null) UnityEngine.Object.Destroy(puffs[i].Go);
                if (puffs[i].Mat != null) UnityEngine.Object.Destroy(puffs[i].Mat);
            }
            puffs.Clear();
            if (particleQuadMesh != null) { UnityEngine.Object.Destroy(particleQuadMesh); particleQuadMesh = null; }
        }
    }
}
