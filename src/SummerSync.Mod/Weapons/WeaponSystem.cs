using System;
using System.Collections.Generic;
using System.Globalization;
using HutongGames.PlayMaker;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.Weapons;
using SummerSync.Core.World;
using SummerSync.Unity.Assets;
using SummerSync.Unity.Players;
using SummerSync.Unity.Vehicles;
using UnityEngine;

namespace SummerSync.Unity.Weapons
{
    /// <summary>
    /// Full MSC-styled animated weapons system:
    /// - 5 Blender-modeled guns: Pistol, SMG, Pump Shotgun, RK-62 Rifle, RPG-7 Launcher
    /// - Loaded magazine count with infinite reserve ammo (R to reload, auto-reload on empty click)
    /// - Raycast bullet ballistics with tracers, sparks, physics impulses + flying RPG-7 rockets & explosions
    /// - Multiplayer sync via TallyReplication ("gun/&lt;playerId&gt;") so everyone sees &amp; hears each other's guns
    /// </summary>
    internal sealed class WeaponSystem
    {
        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly PlayerPresenter players;
        private readonly VehiclePresenter vehicles;
        private readonly WeaponLoadout loadout = new WeaponLoadout();
        private readonly WeaponDestruction destruction = new WeaponDestruction();
        private Transform currentLocalPlayer;

        private readonly List<TracerFx> tracers = new List<TracerFx>();
        private readonly List<RocketProjectile> rockets = new List<RocketProjectile>();
        private readonly List<ExplosionFx> explosions = new List<ExplosionFx>();
        private readonly Dictionary<byte, RemoteGun> remoteGuns = new Dictionary<byte, RemoteGun>();
        private readonly Dictionary<byte, WeaponWireState> remoteStates = new Dictionary<byte, WeaponWireState>();
        private readonly List<byte> staleRemotes = new List<byte>();

        private TallyReplication currentTallies;
        private WeaponRig localRig;
        private Camera attachedCamera;
        private float savedBaseFov;
        private bool fovModified;
        private AudioSource localAudio;
        private AudioSource vapeInhaleAudio;
        private Vector3 lastPlayerPos;
        private bool hasLastPlayerPos;
        private double nextNetworkPublish;
        private WeaponId lastPublishedWeapon = WeaponId.None;
        private int lastPublishedShot = -1;
        private bool lastPublishedReload;
        private bool lastPublishedInhale;
        private float dryFireBannerTimer;
        private string statusBanner;
        private float statusBannerTimer;

        // Vape puff & continuous exhale plume state
        private bool vapeInhaling;
        private float vapeInhaleTime;
        private float vapeTipWispTimer;
        private float vapeExhaleRemaining;
        private float vapeExhaleDuration;
        private float vapeExhaleStrength;
        private float vapeExhalePuffTimer;
        private bool vapeBlinkerLocked;

        private GUIStyle hudBoxStyle;
        private GUIStyle hudTitleStyle;
        private GUIStyle hudAmmoStyle;
        private GUIStyle hudSubStyle;
        private GUIStyle hudSlotStyle;
        private GUIStyle hudSlotActiveStyle;
        private Texture2D darkTex;
        private Texture2D amberTex;
        private Texture2D whiteTex;

        private sealed class TracerFx
        {
            public GameObject Go;
            public float Age;
            public float Life;
        }

        private sealed class RocketProjectile
        {
            public GameObject Go;
            public Vector3 Velocity;
            public float Age;
            public bool DealsPhysics;
            public float SmokeTimer;
        }

        private sealed class ExplosionFx
        {
            public GameObject Sphere;
            public Light Light;
            public float Age;
            public float Duration;
        }

        private sealed class RemoteGun
        {
            public WeaponRig Rig;
            public AudioSource Audio;
            public int LastShotSeq;
            public float ReloadTimer;
            public float ReloadDuration;
            public float VapeExhaleRemaining;
            public float VapeExhaleDuration;
            public float VapeExhaleTick;
        }

        public WeaponSystem(Logger log, NetworkManager manager, PlayerPresenter players, VehiclePresenter vehicles)
        {
            this.log = log;
            this.manager = manager;
            this.players = players;
            this.vehicles = vehicles;
            ModRuntime.DestructionRepairRequested += OnRepairRequested;
        }

        private void OnRepairRequested()
        {
            destruction.RepairAll();
        }

        public void LateUpdate(double now, Transform localPlayer, bool blockInput)
        {
            SyncTallySubscription();

            float dt = Time.deltaTime;
            currentLocalPlayer = localPlayer;
            UpdateTracers(dt);
            UpdateRockets(dt);
            UpdateExplosions(dt);
            destruction.Update(dt);
            if (dryFireBannerTimer > 0f) dryFireBannerTimer -= dt;
            if (statusBannerTimer > 0f) statusBannerTimer -= dt;

            if (localPlayer == null)
            {
                DestroyLocalRig();
                DestroyRemoteGuns();
                hasLastPlayerPos = false;
                return;
            }

            bool gunsAllowed = ModRuntime.GunsEnabled;
            bool inVehicle = IsDriving(localPlayer);
            if (!gunsAllowed || inVehicle)
            {
                if (loadout.IsEquipped)
                {
                    loadout.Select(WeaponId.None);
                    PublishLocalState(now, Vector3.forward, true);
                }
            }

            Camera cam = FindFirstPersonCamera(localPlayer);
            EnsureLocalRig(cam);

            if (gunsAllowed && !inVehicle && !blockInput && !Cursor.visible)
            {
                HandleLocalInput(now, cam, dt);
            }
            else if (vapeInhaling)
            {
                StopVapeInhaleAudio();
                vapeInhaling = false;
                vapeInhaleTime = 0f;
            }

            TickLocalVapeExhale(dt, cam);

            bool reloadFinished = loadout.Tick(dt);
            if (reloadFinished)
            {
                PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
            }

            float moveSpeed = 0f;
            if (hasLastPlayerPos && dt > 0.0001f)
            {
                Vector3 delta = localPlayer.position - lastPlayerPos;
                delta.y = 0f;
                moveSpeed = delta.magnitude / dt;
            }
            lastPlayerPos = localPlayer.position;
            hasLastPlayerPos = true;

            if (localRig != null && localRig.IsAlive)
            {
                localRig.SetWeapon(loadout.Active);
                bool isVape = loadout.Active == WeaponId.Vape;
                bool aiming = isVape
                    ? vapeInhaling
                    : (loadout.IsEquipped && !blockInput && !Cursor.visible && Input.GetMouseButton(1));
                localRig.UpdateAnimation(
                    dt,
                    loadout.ActiveSpec,
                    aiming,
                    loadout.IsReloading,
                    loadout.ReloadProgress,
                    loadout.LoadedAmmo,
                    moveSpeed,
                    Input.GetAxisRaw("Mouse X"),
                    Input.GetAxisRaw("Mouse Y"),
                    localAudio);
                UpdateAdsFov(cam, loadout.ActiveSpec, isVape ? 0f : localRig.AdsBlend);
                if (cam != null && destruction.CameraShake > 0.01f)
                {
                    float s = destruction.CameraShake * 0.045f;
                    localRig.Root.localPosition = new Vector3(
                        UnityEngine.Random.Range(-s, s),
                        UnityEngine.Random.Range(-s, s),
                        0f);
                }
                else
                {
                    localRig.Root.localPosition = Vector3.zero;
                }
            }
            else
            {
                RestoreAdsFov();
            }

            if (now >= nextNetworkPublish)
            {
                PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, false);
            }

            UpdateRemoteGuns(dt);
        }

        private void HandleLocalInput(double now, Camera cam, float dt)
        {
            if (ModRuntime.GunToggleKey != null && ModRuntime.GunToggleKey.GetKeybindDown())
            {
                ResetVapeInhale();
                loadout.ToggleEquip();
                ShowBanner(loadout.IsEquipped ? loadout.ActiveSpec.Name : "Holstered");
                PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
            }

            if (ModRuntime.GunCycleKey != null && ModRuntime.GunCycleKey.GetKeybindDown())
            {
                ResetVapeInhale();
                loadout.Cycle(1);
                if (loadout.ActiveSpec != null) ShowBanner(loadout.ActiveSpec.Name);
                PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
            }

            if (Input.GetKeyDown(KeyCode.Alpha5)) { SelectAndAnnounce(WeaponId.Pistol, now, cam); }
            else if (Input.GetKeyDown(KeyCode.Alpha6)) { SelectAndAnnounce(WeaponId.Smg, now, cam); }
            else if (Input.GetKeyDown(KeyCode.Alpha7)) { SelectAndAnnounce(WeaponId.Shotgun, now, cam); }
            else if (Input.GetKeyDown(KeyCode.Alpha8)) { SelectAndAnnounce(WeaponId.Rifle, now, cam); }
            else if (Input.GetKeyDown(KeyCode.Alpha9)) { SelectAndAnnounce(WeaponId.Rpg, now, cam); }
            else if (Input.GetKeyDown(KeyCode.Alpha0)) { SelectAndAnnounce(WeaponId.Vape, now, cam); }

            if (!loadout.IsEquipped)
            {
                ResetVapeInhale();
                return;
            }

            float wheel = Input.GetAxis("Mouse ScrollWheel");
            if (wheel > 0.05f)
            {
                ResetVapeInhale();
                loadout.Cycle(1);
                if (loadout.ActiveSpec != null) ShowBanner(loadout.ActiveSpec.Name);
                PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
            }
            else if (wheel < -0.05f)
            {
                ResetVapeInhale();
                loadout.Cycle(-1);
                if (loadout.ActiveSpec != null) ShowBanner(loadout.ActiveSpec.Name);
                PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
            }

            if (ModRuntime.GunReloadKey != null && ModRuntime.GunReloadKey.GetKeybindDown())
            {
                ResetVapeInhale();
                if (loadout.StartReload())
                {
                    PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                }
            }

            if (loadout.Active == WeaponId.Vape)
            {
                HandleVapeInput(now, cam, dt);
                return;
            }

            ResetVapeInhale();

            bool down = Input.GetMouseButtonDown(0);
            bool held = Input.GetMouseButton(0);
            WeaponFireOutcome outcome = loadout.TryFire(held, down);
            if (outcome == WeaponFireOutcome.Fired)
            {
                FireLocalWeapon(now, cam);
            }
            else if (outcome == WeaponFireOutcome.DryFire)
            {
                if (localAudio != null)
                {
                    localAudio.PlayOneShot(WeaponAudio.DryClick, 0.8f);
                }

                dryFireBannerTimer = 1.1f;
                // Auto-start reload when pulling the trigger on an empty mag.
                if (loadout.StartReload())
                {
                    PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                }
            }
        }

        private void SelectAndAnnounce(WeaponId id, double now, Camera cam)
        {
            ResetVapeInhale();
            if (loadout.Active == id)
            {
                loadout.Select(WeaponId.None);
                ShowBanner("Holstered");
            }
            else
            {
                loadout.Select(id);
                if (loadout.ActiveSpec != null) ShowBanner(loadout.ActiveSpec.Name);
            }

            PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
        }

        private void HandleVapeInput(double now, Camera cam, float dt)
        {
            const float MaxBlinkerSeconds = 3.8f;

            bool held = Input.GetMouseButton(0);
            if (!held)
            {
                vapeBlinkerLocked = false;
            }

            if (loadout.IsReloading)
            {
                ResetVapeInhale();
                return;
            }

            if (held && !vapeBlinkerLocked)
            {
                if (loadout.LoadedAmmo <= 0)
                {
                    if (localAudio != null) localAudio.PlayOneShot(WeaponAudio.DryClick, 0.7f);
                    if (loadout.StartReload())
                    {
                        ShowBanner("Swapping Fresh Pod...");
                        PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                    }
                    ResetVapeInhale();
                    return;
                }

                if (!vapeInhaling)
                {
                    vapeInhaling = true;
                    vapeInhaleTime = 0f;
                    vapeTipWispTimer = 0.08f;
                    StartVapeInhaleAudio();
                    PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                }

                vapeInhaleTime += dt;
                vapeTipWispTimer -= dt;
                if (vapeTipWispTimer <= 0f && localRig != null)
                {
                    vapeTipWispTimer = 0.16f;
                    destruction.SpawnVapeTipWisp(localRig.MuzzleWorldPosition);
                }

                // Auto-trigger a huge BLINKER exhale once max pull time is reached!
                if (vapeInhaleTime >= MaxBlinkerSeconds)
                {
                    vapeBlinkerLocked = true;
                    TriggerVapeExhale(now, cam, true);
                }
            }
            else if (vapeInhaling)
            {
                if (vapeInhaleTime >= 0.16f)
                {
                    TriggerVapeExhale(now, cam, false);
                }
                else
                {
                    ResetVapeInhale();
                    PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                }
            }
        }

        private void TriggerVapeExhale(double now, Camera cam, bool blinker)
        {
            float strength = Mathf.Clamp(vapeInhaleTime / 3.2f, 0.30f, 1.0f);
            int juiceUsed = Mathf.Clamp(Mathf.RoundToInt(vapeInhaleTime * 4.5f), 2, 16);

            StopVapeInhaleAudio();
            vapeInhaling = false;
            vapeInhaleTime = 0f;

            loadout.RecordVapePuff(juiceUsed);

            // Relieve MSC's PlayerStress just like smoking!
            FsmFloat stress = FsmVariables.GlobalVariables.FindFsmFloat("PlayerStress");
            if (stress != null && stress.Value > 0f)
            {
                stress.Value = Mathf.Max(0f, stress.Value - (6f + strength * 18f));
            }

            if (localAudio != null)
            {
                localAudio.pitch = UnityEngine.Random.Range(0.94f, 1.05f);
                localAudio.PlayOneShot(WeaponAudio.VapeExhale, 0.52f + 0.42f * strength);
            }

            vapeExhaleDuration = 0.80f + 1.05f * strength;
            vapeExhaleRemaining = vapeExhaleDuration;
            vapeExhaleStrength = strength;
            vapeExhalePuffTimer = 0f;

            if (blinker)
            {
                ShowBanner("BLINKER! (-STRESS)");
                destruction.AddCameraShake(0.10f);
            }

            PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
        }

        private void TickLocalVapeExhale(float dt, Camera cam)
        {
            if (vapeExhaleRemaining <= 0f || dt <= 0f) return;

            vapeExhaleRemaining -= dt;
            vapeExhalePuffTimer -= dt;
            if (vapeExhalePuffTimer > 0f || cam == null) return;

            vapeExhalePuffTimer = 0.036f;
            float progress = vapeExhaleDuration > 0.01f
                ? Mathf.Clamp01(1f - (vapeExhaleRemaining / vapeExhaleDuration))
                : 1f;
            Vector3 fwd = cam.transform.forward;
            Vector3 right = cam.transform.right;
            Vector3 up = cam.transform.up;
            Vector3 mouth = cam.transform.position + fwd * 0.34f - up * 0.085f;
            destruction.SpawnVapeExhaleStep(mouth, fwd, right, up, vapeExhaleStrength, progress);
        }

        private void StartVapeInhaleAudio()
        {
            if (vapeInhaleAudio == null) return;
            vapeInhaleAudio.clip = WeaponAudio.VapeInhale;
            vapeInhaleAudio.loop = true;
            vapeInhaleAudio.volume = 0.58f;
            vapeInhaleAudio.pitch = UnityEngine.Random.Range(0.96f, 1.04f);
            if (!vapeInhaleAudio.isPlaying)
            {
                vapeInhaleAudio.Play();
            }
        }

        private void StopVapeInhaleAudio()
        {
            if (vapeInhaleAudio != null && vapeInhaleAudio.isPlaying)
            {
                vapeInhaleAudio.Stop();
            }
        }

        private void ResetVapeInhale()
        {
            StopVapeInhaleAudio();
            vapeInhaling = false;
            vapeInhaleTime = 0f;
        }

        private void FireLocalWeapon(double now, Camera cam)
        {
            WeaponSpec spec = loadout.ActiveSpec;
            if (spec == null) return;

            if (localRig != null)
            {
                localRig.TriggerShot(spec);
            }

            if (localAudio != null)
            {
                localAudio.pitch = UnityEngine.Random.Range(0.95f, 1.05f);
                localAudio.PlayOneShot(WeaponAudio.ShotFor(spec.Id), spec.IsExplosive ? 1.0f : 0.85f);
            }

            Vector3 aimOrigin = cam != null ? cam.transform.position : (localRig != null ? localRig.MuzzleWorldPosition : Vector3.zero);
            Vector3 aimDir = cam != null ? cam.transform.forward : (localRig != null ? localRig.MuzzleWorldForward : Vector3.forward);
            Vector3 muzzle = localRig != null ? localRig.MuzzleWorldPosition : (aimOrigin + aimDir * 0.4f);

            destruction.SpawnMuzzleSmoke(muzzle, aimDir, spec.IsExplosive);

            if (spec.IsExplosive)
            {
                SpawnRocket(muzzle + aimDir * 0.25f, aimDir, spec, true);
            }
            else
            {
                float adsFactor = localRig != null ? localRig.AdsBlend : 0f;
                FireRaycastPellets(aimOrigin, aimDir, muzzle, spec, true, adsFactor);
            }

            PublishLocalState(now, aimDir, true);
        }

        private void FireRaycastPellets(Vector3 origin, Vector3 dir, Vector3 muzzle, WeaponSpec spec, bool applyPhysics, float adsBlend)
        {
            int pellets = Math.Max(1, spec.Pellets);
            float spread = spec.SpreadDegrees * Mathf.Lerp(1f, 0.32f, adsBlend);
            for (int i = 0; i < pellets; i++)
            {
                Vector3 shotDir = ApplySpread(dir, spread);
                Vector3 end = origin + shotDir * spec.Range;

                RaycastHit hit;
                if (Physics.Raycast(origin + shotDir * 0.28f, shotDir, out hit, spec.Range))
                {
                    end = hit.point;
                    float damage = DamageFor(spec.Id);
                    float holeSize = spec.RedShell ? 0.042f : (spec.Id == WeaponId.Rifle ? 0.075f : 0.056f);
                    destruction.HandleBulletImpact(hit, shotDir, damage, spec.HitImpulse, holeSize, applyPhysics);
                    if (applyPhysics && hit.rigidbody != null && !hit.rigidbody.isKinematic)
                    {
                        hit.rigidbody.AddForceAtPosition(shotDir * spec.HitImpulse, hit.point, ForceMode.Impulse);
                    }
                }

                SpawnTracer(muzzle, end, spec.RedShell);
            }
        }

        private static float DamageFor(WeaponId id)
        {
            switch (id)
            {
                case WeaponId.Pistol: return 38f;
                case WeaponId.Smg: return 26f;
                case WeaponId.Shotgun: return 24f;
                case WeaponId.Rifle: return 44f;
                default: return 35f;
            }
        }

        private static Vector3 ApplySpread(Vector3 forward, float spreadDegrees)
        {
            if (spreadDegrees <= 0.001f) return forward.normalized;
            float yaw = UnityEngine.Random.Range(-spreadDegrees, spreadDegrees);
            float pitch = UnityEngine.Random.Range(-spreadDegrees, spreadDegrees);
            return (Quaternion.Euler(pitch, yaw, 0f) * forward).normalized;
        }

        private void SpawnTracer(Vector3 start, Vector3 end, bool shotgunPellet)
        {
            Vector3 diff = end - start;
            float dist = diff.magnitude;
            if (dist < 0.2f) return;

            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "BulletTracer";
            Collider col = go.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);

            float len = Mathf.Min(dist, shotgunPellet ? 4.5f : 11f);
            go.transform.position = start + diff.normalized * (len * 0.5f + 0.15f);
            go.transform.rotation = Quaternion.LookRotation(diff.normalized);
            go.transform.localScale = new Vector3(0.005f, 0.005f, len);

            Shader addSh = Shader.Find("Particles/Additive") ?? MeshBundle.UnlitShader;
            var mat = new Material(addSh);
            string cp = mat.HasProperty("_TintColor") ? "_TintColor" : "_Color";
            mat.SetColor(cp, new Color(1.0f, 0.85f, 0.42f, 0.72f));
            Renderer r = go.GetComponent<Renderer>();
            r.material = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            tracers.Add(new TracerFx { Go = go, Age = 0f, Life = 0.045f });
        }

        private void SpawnRocket(Vector3 start, Vector3 dir, WeaponSpec spec, bool dealsPhysics)
        {
            var go = new GameObject("RpgRocket");
            go.transform.position = start;
            go.transform.rotation = Quaternion.LookRotation(dir.normalized);

            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Collider c1 = body.GetComponent<Collider>();
            if (c1 != null) UnityEngine.Object.Destroy(c1);
            body.transform.parent = go.transform;
            body.transform.localPosition = Vector3.zero;
            body.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            body.transform.localScale = new Vector3(0.085f, 0.24f, 0.085f);
            body.GetComponent<Renderer>().material = MeshBundle.CreateMaterial(SsmMaterialKind.MatteMetal, new Color32(72, 86, 56, 255));

            GameObject flame = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Collider c2 = flame.GetComponent<Collider>();
            if (c2 != null) UnityEngine.Object.Destroy(c2);
            flame.transform.parent = go.transform;
            flame.transform.localPosition = new Vector3(0f, 0f, -0.26f);
            flame.transform.localScale = new Vector3(0.11f, 0.11f, 0.22f);
            flame.GetComponent<Renderer>().material = MeshBundle.CreateMaterial(SsmMaterialKind.EmissiveFlash, new Color32(255, 175, 55, 255));

            rockets.Add(new RocketProjectile
            {
                Go = go,
                Velocity = dir.normalized * spec.ProjectileSpeed,
                Age = 0f,
                DealsPhysics = dealsPhysics,
                SmokeTimer = 0f,
            });
        }

        private void UpdateTracers(float dt)
        {
            for (int i = tracers.Count - 1; i >= 0; i--)
            {
                TracerFx t = tracers[i];
                t.Age += dt;
                if (t.Go == null || t.Age >= t.Life)
                {
                    if (t.Go != null) UnityEngine.Object.Destroy(t.Go);
                    tracers.RemoveAt(i);
                }
            }
        }

        private void UpdateRockets(float dt)
        {
            WeaponSpec rpg = WeaponCatalog.Get(WeaponId.Rpg);
            for (int i = rockets.Count - 1; i >= 0; i--)
            {
                RocketProjectile r = rockets[i];
                r.Age += dt;
                if (r.Go == null || r.Age > 6.5f)
                {
                    if (r.Go != null) UnityEngine.Object.Destroy(r.Go);
                    rockets.RemoveAt(i);
                    continue;
                }

                Vector3 pos = r.Go.transform.position;
                r.Velocity.y -= 2.2f * dt;
                Vector3 step = r.Velocity * dt;
                float dist = step.magnitude;

                RaycastHit hit;
                if (dist > 0.001f && Physics.Raycast(pos, step / dist, out hit, dist + 0.15f))
                {
                    DetonateRocket(hit.point, hit.normal, hit.collider, rpg, r.DealsPhysics);
                    UnityEngine.Object.Destroy(r.Go);
                    rockets.RemoveAt(i);
                    continue;
                }

                r.Go.transform.position = pos + step;
                if (r.Velocity.sqrMagnitude > 0.1f)
                {
                    r.Go.transform.rotation = Quaternion.LookRotation(r.Velocity.normalized);
                }

                r.SmokeTimer -= dt;
                if (r.SmokeTimer <= 0f)
                {
                    r.SmokeTimer = 0.025f;
                    SpawnSmokePuff(pos);
                }
            }
        }

        private void SpawnSmokePuff(Vector3 at)
        {
            destruction.SpawnRocketTrailSmoke(at);
        }

        private void DetonateRocket(Vector3 center, Vector3 normal, Collider directHit, WeaponSpec rpg, bool dealsPhysics)
        {
            AudioSource.PlayClipAtPoint(WeaponAudio.Explosion, center, 1.0f);

            var lightObj = new GameObject("RpgExplosionLight");
            lightObj.transform.position = center + Vector3.up * 0.4f;
            Light light = lightObj.AddComponent<Light>();
            light.type = LightType.Point;
            light.color = new Color(1f, 0.58f, 0.16f);
            light.intensity = 7.5f;
            light.range = 26f;

            explosions.Add(new ExplosionFx { Sphere = lightObj, Light = light, Age = 0f, Duration = 0.45f });

            if (rpg != null)
            {
                destruction.DetonateRpg(center, normal, directHit, rpg.BlastRadius, rpg.BlastForce, dealsPhysics, currentLocalPlayer);
            }
        }

        private void UpdateExplosions(float dt)
        {
            for (int i = explosions.Count - 1; i >= 0; i--)
            {
                ExplosionFx fx = explosions[i];
                fx.Age += dt;
                if (fx.Sphere == null || fx.Age >= fx.Duration)
                {
                    if (fx.Sphere != null) UnityEngine.Object.Destroy(fx.Sphere);
                    explosions.RemoveAt(i);
                    continue;
                }

                float u = fx.Age / fx.Duration;
                float radius = Mathf.Lerp(1.0f, 5.8f, Mathf.Sqrt(u));
                fx.Sphere.transform.localScale = Vector3.one * radius;
                if (fx.Light != null)
                {
                    fx.Light.intensity = Mathf.Lerp(6f, 0f, u);
                }
            }
        }

        private void SyncTallySubscription()
        {
            TallyReplication tallies = manager.Tallies;
            if (tallies == currentTallies) return;

            if (currentTallies != null)
            {
                currentTallies.StateWanted -= OnTallyState;
            }

            currentTallies = tallies;
            remoteStates.Clear();
            DestroyRemoteGuns();
            lastPublishedShot = -1;
            lastPublishedWeapon = WeaponId.None;

            if (currentTallies != null)
            {
                currentTallies.StateWanted += OnTallyState;
            }
        }

        private void OnTallyState(string key, int[] values)
        {
            byte playerId;
            if (!WeaponWire.TryParseKey(key, out playerId)) return;
            if (manager.Session != null && playerId == manager.Session.LocalPlayerId) return;

            WeaponWireState state;
            if (!WeaponWire.TryDecode(values, out state)) return;
            ApplyRemoteState(playerId, state, currentTallies != null && currentTallies.CatchingUp);
        }

        private void ApplyRemoteState(byte playerId, WeaponWireState state, bool silent)
        {
            remoteStates[playerId] = state;

            RemoteGun gun;
            if (silent && remoteGuns.TryGetValue(playerId, out gun))
            {
                gun.LastShotSeq = state.ShotSequence;
            }
        }

        private void PublishLocalState(double now, Vector3 aimDir, bool force)
        {
            if (currentTallies == null || manager.Session == null || manager.Session.State != SessionState.Connected)
            {
                return;
            }

            bool changed = force
                || loadout.Active != lastPublishedWeapon
                || loadout.ShotSequence != lastPublishedShot
                || loadout.IsReloading != lastPublishedReload
                || vapeInhaling != lastPublishedInhale;

            if (!changed)
            {
                return;
            }

            lastPublishedWeapon = loadout.Active;
            lastPublishedShot = loadout.ShotSequence;
            lastPublishedReload = loadout.IsReloading;
            lastPublishedInhale = vapeInhaling;
            nextNetworkPublish = now + 0.08;

            Vector3 dir = aimDir.sqrMagnitude > 0.0001f ? aimDir.normalized : Vector3.forward;
            int[] encoded = WeaponWire.Encode(new WeaponWireState
            {
                Weapon = loadout.Active,
                ShotSequence = loadout.ShotSequence,
                Reloading = loadout.IsReloading,
                Inhaling = vapeInhaling,
                AimX = dir.x,
                AimY = dir.y,
                AimZ = dir.z,
            });

            string key = WeaponWire.KeyFor(manager.Session.LocalPlayerId);
            currentTallies.Set(key, encoded);
        }

        private void UpdateRemoteGuns(float dt)
        {
            staleRemotes.Clear();
            foreach (KeyValuePair<byte, RemoteGun> pair in remoteGuns)
            {
                if (!remoteStates.ContainsKey(pair.Key))
                {
                    staleRemotes.Add(pair.Key);
                }
            }

            for (int i = 0; i < staleRemotes.Count; i++)
            {
                byte id = staleRemotes[i];
                RemoteGun gun = remoteGuns[id];
                if (gun.Rig != null) gun.Rig.Destroy();
                remoteGuns.Remove(id);
            }

            foreach (KeyValuePair<byte, WeaponWireState> pair in remoteStates)
            {
                byte playerId = pair.Key;
                WeaponWireState state = pair.Value;

                PlayerAvatar avatar;
                if (players == null || !players.TryGetAvatar(playerId, out avatar) || avatar == null || !avatar.IsAlive || !avatar.IsShown)
                {
                    continue;
                }

                RemoteGun gun;
                if (!remoteGuns.TryGetValue(playerId, out gun) || gun.Rig == null || !gun.Rig.IsAlive)
                {
                    Transform mount = avatar.HeadTransform;
                    if (mount == null) continue;

                    var rig = new WeaponRig(mount, "RemoteWeapon_" + playerId, false);
                    AudioSource src = rig.Root.gameObject.AddComponent<AudioSource>();
                    src.playOnAwake = false;
                    src.loop = false;
                    src.spatialBlend = 1f;
                    src.dopplerLevel = 0f;
                    src.rolloffMode = AudioRolloffMode.Linear;
                    src.minDistance = 4f;
                    src.maxDistance = 120f;

                    gun = new RemoteGun
                    {
                        Rig = rig,
                        Audio = src,
                        LastShotSeq = state.ShotSequence,
                    };
                    remoteGuns[playerId] = gun;
                }

                gun.Rig.SetWeapon(state.Weapon);
                WeaponSpec spec = WeaponCatalog.Get(state.Weapon);

                if (spec != null && state.ShotSequence > gun.LastShotSeq)
                {
                    gun.LastShotSeq = state.ShotSequence;
                    if (spec.IsVape)
                    {
                        if (gun.Audio != null)
                        {
                            gun.Audio.pitch = UnityEngine.Random.Range(0.94f, 1.06f);
                            gun.Audio.PlayOneShot(WeaponAudio.VapeExhale, 0.75f);
                        }
                        gun.VapeExhaleDuration = 1.45f;
                        gun.VapeExhaleRemaining = 1.45f;
                        gun.VapeExhaleTick = 0f;
                    }
                    else
                    {
                        gun.Rig.TriggerShot(spec);
                        if (gun.Audio != null)
                        {
                            gun.Audio.pitch = UnityEngine.Random.Range(0.94f, 1.06f);
                            gun.Audio.PlayOneShot(WeaponAudio.ShotFor(spec.Id), spec.IsExplosive ? 1.0f : 0.85f);
                        }

                        Vector3 aim = new Vector3(state.AimX, state.AimY, state.AimZ);
                        if (aim.sqrMagnitude < 0.01f) aim = gun.Rig.MuzzleWorldForward;
                        aim.Normalize();
                        Vector3 muzzle = gun.Rig.MuzzleWorldPosition;

                        if (spec.IsExplosive)
                        {
                            SpawnRocket(muzzle + aim * 0.25f, aim, spec, false);
                        }
                        else
                        {
                            FireRaycastPellets(muzzle, aim, muzzle, spec, false, 0f);
                        }
                    }
                }

                if (gun.VapeExhaleRemaining > 0f && avatar.HeadTransform != null)
                {
                    gun.VapeExhaleRemaining -= dt;
                    gun.VapeExhaleTick -= dt;
                    if (gun.VapeExhaleTick <= 0f)
                    {
                        gun.VapeExhaleTick = 0.045f;
                        float prog = gun.VapeExhaleDuration > 0.01f
                            ? Mathf.Clamp01(1f - (gun.VapeExhaleRemaining / gun.VapeExhaleDuration))
                            : 1f;
                        Transform ht = avatar.HeadTransform;
                        Vector3 mouth = ht.position + ht.forward * 0.16f - ht.up * 0.08f;
                        destruction.SpawnVapeExhaleStep(mouth, ht.forward, ht.right, ht.up, 0.85f, prog);
                    }
                }

                if (state.Reloading && spec != null)
                {
                    if (gun.ReloadDuration <= 0f)
                    {
                        gun.ReloadDuration = spec.ReloadDuration;
                        gun.ReloadTimer = 0f;
                    }
                    gun.ReloadTimer += dt;
                }
                else
                {
                    gun.ReloadDuration = 0f;
                    gun.ReloadTimer = 0f;
                }

                float reloadP = gun.ReloadDuration > 0f ? Mathf.Clamp01(gun.ReloadTimer / gun.ReloadDuration) : 0f;
                bool remoteAim = spec != null && spec.IsVape && state.Inhaling;
                gun.Rig.UpdateAnimation(dt, spec, remoteAim, state.Reloading, reloadP, 1, 0f, 0f, 0f, gun.Audio);
            }
        }

        private void EnsureLocalRig(Camera cam)
        {
            if (cam == null)
            {
                DestroyLocalRig();
                return;
            }

            if (localRig != null && localRig.IsAlive && attachedCamera == cam)
            {
                return;
            }

            DestroyLocalRig();
            attachedCamera = cam;
            localRig = new WeaponRig(cam.transform, "SummerSyncLocalWeapon", true);
            localAudio = localRig.Root.gameObject.AddComponent<AudioSource>();
            localAudio.playOnAwake = false;
            localAudio.loop = false;
            localAudio.spatialBlend = 0f;

            vapeInhaleAudio = localRig.Root.gameObject.AddComponent<AudioSource>();
            vapeInhaleAudio.playOnAwake = false;
            vapeInhaleAudio.loop = true;
            vapeInhaleAudio.spatialBlend = 0f;
        }

        private void DestroyLocalRig()
        {
            ResetVapeInhale();
            RestoreAdsFov();
            if (localRig != null)
            {
                localRig.Destroy();
                localRig = null;
            }

            attachedCamera = null;
            localAudio = null;
            vapeInhaleAudio = null;
        }

        private void UpdateAdsFov(Camera cam, WeaponSpec spec, float adsBlend)
        {
            if (cam == null) return;

            if (spec == null || adsBlend <= 0.001f)
            {
                if (fovModified)
                {
                    cam.fieldOfView = savedBaseFov;
                    fovModified = false;
                }
                else
                {
                    savedBaseFov = cam.fieldOfView;
                }

                return;
            }

            if (!fovModified)
            {
                savedBaseFov = cam.fieldOfView;
                fovModified = true;
            }

            float zoomDelta;
            switch (spec.Id)
            {
                case WeaponId.Rpg: zoomDelta = 26f; break;
                case WeaponId.Rifle: zoomDelta = 20f; break;
                case WeaponId.Smg: zoomDelta = 14f; break;
                default: zoomDelta = 12f; break;
            }

            float targetFov = Mathf.Max(28f, savedBaseFov - zoomDelta);
            cam.fieldOfView = Mathf.Lerp(savedBaseFov, targetFov, adsBlend);
        }

        private void RestoreAdsFov()
        {
            if (fovModified && attachedCamera != null && savedBaseFov > 10f)
            {
                attachedCamera.fieldOfView = savedBaseFov;
            }

            fovModified = false;
        }

        private void DestroyRemoteGuns()
        {
            foreach (KeyValuePair<byte, RemoteGun> pair in remoteGuns)
            {
                if (pair.Value.Rig != null) pair.Value.Rig.Destroy();
            }

            remoteGuns.Clear();
        }

        private bool IsDriving(Transform localPlayer)
        {
            if (vehicles != null)
            {
                Vector3 driven;
                float speed;
                if (vehicles.TryGetDriven(out driven, out speed))
                {
                    return true;
                }
            }

            return localPlayer.parent != null && localPlayer.parent.name.IndexOf("Pivot", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static Camera FindFirstPersonCamera(Transform localPlayer)
        {
            if (localPlayer != null)
            {
                Camera childCam = localPlayer.GetComponentInChildren<Camera>();
                if (childCam != null && childCam.enabled)
                {
                    return childCam;
                }
            }

            return Camera.main;
        }

        private void ShowBanner(string text)
        {
            statusBanner = text;
            statusBannerTimer = 1.8f;
            if (log != null)
            {
                log.Debug(LogCategory.Player, "Weapon: " + text);
            }
        }

        public void OnGUI()
        {
            if (!ModRuntime.GunsEnabled || (!loadout.IsEquipped && statusBannerTimer <= 0f))
            {
                return;
            }

            EnsureHudStyles();

            if (loadout.IsEquipped && !Cursor.visible)
            {
                if (loadout.Active != WeaponId.Vape)
                {
                    DrawCrosshair();
                }
                DrawAmmoHud();
            }

            if (statusBannerTimer > 0f && !string.IsNullOrEmpty(statusBanner))
            {
                float w = 220f;
                float h = 28f;
                var rect = new Rect((Screen.width - w) * 0.5f, Screen.height - 130f, w, h);
                GUI.DrawTexture(rect, darkTex);
                GUI.Label(rect, statusBanner, hudTitleStyle);
            }
        }

        private void DrawCrosshair()
        {
            float ads = localRig != null ? localRig.AdsBlend : 0f;
            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;

            // When aiming down sights, fade out the wide hipfire crosshair (draw a crisp center dot or RPG rangefinder!).
            if (ads > 0.7f)
            {
                if (loadout.Active == WeaponId.Rpg)
                {
                    GUI.DrawTexture(new Rect(cx - 18f, cy, 36f, 1.5f), amberTex);
                    GUI.DrawTexture(new Rect(cx, cy - 12f, 1.5f, 28f), amberTex);
                    GUI.DrawTexture(new Rect(cx - 10f, cy + 8f, 20f, 1.5f), amberTex);
                    GUI.DrawTexture(new Rect(cx - 6f, cy + 15f, 12f, 1.5f), amberTex);
                }
                else
                {
                    GUI.DrawTexture(new Rect(cx - 1f, cy - 1f, 2f, 2f), whiteTex);
                }

                return;
            }

            float gap = Mathf.Lerp(8f, 3f, ads);
            float len = 7f;
            GUI.DrawTexture(new Rect(cx - gap - len, cy - 1f, len, 2f), whiteTex);
            GUI.DrawTexture(new Rect(cx + gap, cy - 1f, len, 2f), whiteTex);
            GUI.DrawTexture(new Rect(cx - 1f, cy - gap - len, 2f, len), whiteTex);
            GUI.DrawTexture(new Rect(cx - 1f, cy + gap, 2f, len), whiteTex);
        }

        private void DrawAmmoHud()
        {
            WeaponSpec spec = loadout.ActiveSpec;
            if (spec == null) return;

            float panelW = 294f;
            float panelH = 92f;
            float x = Screen.width - panelW - 18f;
            float y = Screen.height - panelH - 18f;

            GUI.Box(new Rect(x, y, panelW, panelH), GUIContent.none, hudBoxStyle);
            GUI.DrawTexture(new Rect(x, y, panelW, 3f), amberTex);

            GUI.Label(new Rect(x + 10f, y + 6f, panelW - 20f, 20f), spec.Name.ToUpperInvariant(), hudTitleStyle);

            if (spec.IsVape)
            {
                string vapeText = loadout.IsReloading
                    ? "NEW POD..."
                    : (vapeInhaling ? "PUFFING..." : (vapeExhaleRemaining > 0f ? "EXHALING..." : (loadout.LoadedAmmo.ToString(CultureInfo.InvariantCulture) + "% POD")));
                GUI.Label(new Rect(x + 10f, y + 24f, panelW - 20f, 32f), vapeText, hudAmmoStyle);

                if (loadout.IsReloading)
                {
                    GUI.DrawTexture(new Rect(x + 10f, y + 57f, (panelW - 20f) * loadout.ReloadProgress, 5f), amberTex);
                }
                else if (vapeInhaling)
                {
                    float puffBar = Mathf.Clamp01(vapeInhaleTime / 3.8f);
                    GUI.DrawTexture(new Rect(x + 10f, y + 57f, (panelW - 20f) * puffBar, 5f), amberTex);
                }
                else
                {
                    GUI.Label(new Rect(x + 10f, y + 54f, panelW - 20f, 16f), "HOLD LMB TO HIT  |  R NEW POD  |  G PUT AWAY", hudSubStyle);
                }
            }
            else
            {
                string ammoText = loadout.IsReloading
                    ? "RELOADING..."
                    : (loadout.LoadedAmmo.ToString(CultureInfo.InvariantCulture) + " / \u221E");
                GUI.Label(new Rect(x + 10f, y + 24f, panelW - 20f, 32f), ammoText, hudAmmoStyle);

                if (loadout.IsReloading)
                {
                    GUI.DrawTexture(new Rect(x + 10f, y + 57f, (panelW - 20f) * loadout.ReloadProgress, 5f), amberTex);
                }
                else if (dryFireBannerTimer > 0f || loadout.LoadedAmmo == 0)
                {
                    GUI.Label(new Rect(x + 10f, y + 54f, panelW - 20f, 16f), "PRESS R TO RELOAD", hudSubStyle);
                }
                else
                {
                    GUI.Label(new Rect(x + 10f, y + 54f, panelW - 20f, 16f), "LMB FIRE  |  RMB ADS  |  R RELOAD  |  G HOLSTER", hudSubStyle);
                }
            }

            // 6-slot weapon strip (keys 5..9, 0 or Tab/Scroll).
            float slotW = (panelW - 16f) / WeaponCatalog.All.Length;
            for (int i = 0; i < WeaponCatalog.All.Length; i++)
            {
                WeaponSpec s = WeaponCatalog.All[i];
                bool selected = s.Id == loadout.Active;
                var slotRect = new Rect(x + 8f + i * slotW, y + panelH - 21f, slotW - 2f, 17f);
                string keyLabel = i == 5 ? "0" : (i + 5).ToString(CultureInfo.InvariantCulture);
                GUI.Label(slotRect, keyLabel + ":" + s.ShortName, selected ? hudSlotActiveStyle : hudSlotStyle);
            }
        }

        private void EnsureHudStyles()
        {
            if (darkTex == null)
            {
                darkTex = MakeSolid(new Color(0.08f, 0.08f, 0.09f, 0.80f));
                amberTex = MakeSolid(new Color(0.92f, 0.72f, 0.14f, 0.95f));
                whiteTex = MakeSolid(new Color(1f, 1f, 1f, 0.78f));
            }

            if (hudBoxStyle == null)
            {
                hudBoxStyle = new GUIStyle();
                hudBoxStyle.normal.background = darkTex;

                hudTitleStyle = new GUIStyle(GUI.skin.label);
                hudTitleStyle.fontSize = 12;
                hudTitleStyle.fontStyle = FontStyle.Bold;
                hudTitleStyle.alignment = TextAnchor.MiddleCenter;
                hudTitleStyle.normal.textColor = new Color(0.96f, 0.82f, 0.25f);

                hudAmmoStyle = new GUIStyle(GUI.skin.label);
                hudAmmoStyle.fontSize = 24;
                hudAmmoStyle.fontStyle = FontStyle.Bold;
                hudAmmoStyle.alignment = TextAnchor.MiddleLeft;
                hudAmmoStyle.normal.textColor = Color.white;

                hudSubStyle = new GUIStyle(GUI.skin.label);
                hudSubStyle.fontSize = 9;
                hudSubStyle.alignment = TextAnchor.MiddleLeft;
                hudSubStyle.normal.textColor = new Color(0.78f, 0.78f, 0.78f);

                hudSlotStyle = new GUIStyle(GUI.skin.label);
                hudSlotStyle.fontSize = 9;
                hudSlotStyle.alignment = TextAnchor.MiddleCenter;
                hudSlotStyle.normal.textColor = new Color(0.65f, 0.65f, 0.65f);

                hudSlotActiveStyle = new GUIStyle(hudSlotStyle);
                hudSlotActiveStyle.fontStyle = FontStyle.Bold;
                hudSlotActiveStyle.normal.textColor = new Color(0.98f, 0.84f, 0.25f);
            }
        }

        private static Texture2D MakeSolid(Color color)
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }

        public void Dispose()
        {
            ModRuntime.DestructionRepairRequested -= OnRepairRequested;
            if (currentTallies != null)
            {
                currentTallies.StateWanted -= OnTallyState;
                currentTallies = null;
            }

            destruction.Dispose();
            DestroyLocalRig();
            DestroyRemoteGuns();
            for (int i = 0; i < tracers.Count; i++) if (tracers[i].Go != null) UnityEngine.Object.Destroy(tracers[i].Go);
            for (int i = 0; i < rockets.Count; i++) if (rockets[i].Go != null) UnityEngine.Object.Destroy(rockets[i].Go);
            for (int i = 0; i < explosions.Count; i++) if (explosions[i].Sphere != null) UnityEngine.Object.Destroy(explosions[i].Sphere);
            tracers.Clear();
            rockets.Clear();
            explosions.Clear();
        }
    }
}
