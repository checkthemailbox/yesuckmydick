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
using SummerSync.Unity.World;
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
        private readonly List<GrenadeProjectile> grenades = new List<GrenadeProjectile>();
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
        private AudioSource loopAudio;
        private AudioClip activeLoopClip;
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

        // Continuous firing state for Flamethrower / Widowmaker / PhysGun
        private bool flameFiring;
        private float flameJetTimer;
        private float flameIgniteTimer;
        private bool widowFiring;

        // Garry's Mod Physics Gun state
        private struct PhysBodyBackup
        {
            public bool UseGravity;
            public float Drag;
            public float AngularDrag;
        }

        private Rigidbody physGrabbedRb;
        private Vector3 physGrabLocalPoint;
        private float physGrabDist;
        private Quaternion physGrabRelRot;
        private float physSparkTimer;
        private Vector3 physLastTargetPos;
        private GameObject physBeamObj;
        private LineRenderer physBeamLine;
        private Material physBeamMat;
        private Light physTargetLight;
        private readonly List<Rigidbody> physFrozenBodies = new List<Rigidbody>();
        private readonly Dictionary<int, PhysBodyBackup> physOriginalStates = new Dictionary<int, PhysBodyBackup>();

        // Vape puff, continuous exhale plume & "smoke up" buzz state
        private bool vapeInhaling;
        private float vapeInhaleTime;
        private float vapeTipWispTimer;
        private float vapeExhaleRemaining;
        private float vapeExhaleDuration;
        private float vapeExhaleStrength;
        private float vapeExhalePuffTimer;
        private bool vapeBlinkerLocked;
        private float smokeBuzz;
        private float smokeVeilAlpha;
        private bool localInVehicle;

        private GUIStyle hudBoxStyle;
        private GUIStyle hudTitleStyle;
        private GUIStyle hudAmmoStyle;
        private GUIStyle hudSubStyle;
        private GUIStyle hudSlotStyle;
        private GUIStyle hudSlotActiveStyle;
        private Texture2D darkTex;
        private Texture2D amberTex;
        private Texture2D cyanTex;
        private Texture2D whiteTex;
        private Texture2D blackTex;
        private Texture2D smokeVeilTex;
        private Texture2D buzzVignetteTex;
        private Texture2D sniperScopeTex;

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

        private sealed class GrenadeProjectile
        {
            public GameObject Go;
            public Vector3 Velocity;
            public float Age;
            public float FuseLeft;
            public bool Bounced;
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
            public float RemoteFlameTick;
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
            UpdateGrenades(dt);
            UpdateExplosions(dt);
            destruction.Update(dt);
            if (dryFireBannerTimer > 0f) dryFireBannerTimer -= dt;
            if (statusBannerTimer > 0f) statusBannerTimer -= dt;

            if (localPlayer == null)
            {
                ReleasePhysGun(false);
                StopLoopAudio();
                DestroyLocalRig();
                DestroyRemoteGuns();
                hasLastPlayerPos = false;
                return;
            }

            bool gunsAllowed = ModRuntime.GunsEnabled;
            bool inVehicle = IsDriving(localPlayer);
            localInVehicle = inVehicle;
            if (!gunsAllowed)
            {
                if (loadout.IsEquipped)
                {
                    loadout.Select(WeaponId.None);
                    PublishLocalState(now, Vector3.forward, true);
                }
            }
            else if (inVehicle && loadout.IsEquipped && loadout.Active != WeaponId.Vape)
            {
                // Holster firearms while driving, but let the player keep / pull out the Vape to hotbox cars!
                loadout.Select(WeaponId.None);
                PublishLocalState(now, Vector3.forward, true);
            }

            Camera cam = FindFirstPersonCamera(localPlayer);
            EnsureLocalRig(cam);

            if (gunsAllowed && !blockInput && !Cursor.visible)
            {
                if (inVehicle)
                {
                    HandleVehicleVapeInput(now, cam, dt);
                }
                else
                {
                    HandleLocalInput(now, cam, dt);
                }
            }
            else
            {
                if (vapeInhaling)
                {
                    StopVapeInhaleAudio();
                    vapeInhaling = false;
                    vapeInhaleTime = 0f;
                }
                if (flameFiring)
                {
                    flameFiring = false;
                    StopLoopAudio();
                }
                widowFiring = false;
                if (physGrabbedRb != null)
                {
                    ReleasePhysGun(false);
                }
            }

            TickLocalVapeExhale(dt, cam);
            if (smokeBuzz > 0f)
            {
                smokeBuzz = Mathf.MoveTowards(smokeBuzz, 0f, dt / 62f);
            }
            if (smokeVeilAlpha > 0f && vapeExhaleRemaining <= 0f)
            {
                smokeVeilAlpha = Mathf.MoveTowards(smokeVeilAlpha, 0f, dt * 0.42f);
            }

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
                bool isSpecialActive = loadout.Active == WeaponId.Flamethrower
                    || loadout.Active == WeaponId.PhysicsGun
                    || loadout.Active == WeaponId.Widowmaker;
                bool aiming;
                if (isVape)
                {
                    aiming = vapeInhaling;
                }
                else if (loadout.Active == WeaponId.Flamethrower)
                {
                    aiming = flameFiring;
                }
                else if (loadout.Active == WeaponId.PhysicsGun)
                {
                    aiming = physGrabbedRb != null;
                }
                else if (loadout.Active == WeaponId.Widowmaker)
                {
                    aiming = widowFiring || (loadout.IsEquipped && !blockInput && !Cursor.visible && Input.GetMouseButton(1));
                }
                else
                {
                    aiming = loadout.IsEquipped && !blockInput && !Cursor.visible && Input.GetMouseButton(1);
                }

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

                // Hide first-person sniper model cleanly when zoomed into the fullscreen scope reticle!
                bool sniperScoped = loadout.Active == WeaponId.Sniper && !loadout.IsReloading && localRig.AdsBlend > 0.78f;
                localRig.SetMeshHiddenForScope(sniperScoped);

                float fovBlend = (isVape || isSpecialActive) ? 0f : localRig.AdsBlend;
                UpdateAdsFov(cam, loadout.ActiveSpec, fovBlend);
                if (cam != null && destruction.CameraShake > 0.01f)
                {
                    float s = destruction.CameraShake * 0.045f;
                    localRig.Root.localPosition = new Vector3(
                        UnityEngine.Random.Range(-s, s),
                        UnityEngine.Random.Range(-s, s),
                        0f);
                }
                else if (smokeBuzz > 0.12f)
                {
                    float sway = (smokeBuzz - 0.12f) * 0.014f;
                    localRig.Root.localPosition = new Vector3(
                        Mathf.Sin(Time.time * 1.15f) * sway,
                        Mathf.Cos(Time.time * 0.82f) * sway * 0.7f,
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
                ResetSpecialModes();
                loadout.ToggleEquip();
                ShowBanner(loadout.IsEquipped ? loadout.ActiveSpec.Name : "Holstered");
                PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
            }

            if (ModRuntime.GunCycleKey != null && ModRuntime.GunCycleKey.GetKeybindDown())
            {
                ResetSpecialModes();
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
            else if (Input.GetKeyDown(KeyCode.Minus)) { SelectAndAnnounce(WeaponId.Sniper, now, cam); }
            else if (Input.GetKeyDown(KeyCode.Equals)) { SelectAndAnnounce(WeaponId.GrenadeLauncher, now, cam); }
            else if (Input.GetKeyDown(KeyCode.LeftBracket)) { SelectAndAnnounce(WeaponId.Widowmaker, now, cam); }
            else if (Input.GetKeyDown(KeyCode.RightBracket)) { SelectAndAnnounce(WeaponId.Flamethrower, now, cam); }
            else if (Input.GetKeyDown(KeyCode.Backslash)) { SelectAndAnnounce(WeaponId.PhysicsGun, now, cam); }

            if (!loadout.IsEquipped)
            {
                ResetSpecialModes();
                return;
            }

            // When holding an object with the GMod Physics Gun, scroll wheel pushes/pulls it instead of switching weapons!
            float wheel = Input.GetAxis("Mouse ScrollWheel");
            if (physGrabbedRb == null)
            {
                if (wheel > 0.05f)
                {
                    ResetSpecialModes();
                    loadout.Cycle(1);
                    if (loadout.ActiveSpec != null) ShowBanner(loadout.ActiveSpec.Name);
                    PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                }
                else if (wheel < -0.05f)
                {
                    ResetSpecialModes();
                    loadout.Cycle(-1);
                    if (loadout.ActiveSpec != null) ShowBanner(loadout.ActiveSpec.Name);
                    PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                }
            }

            if (ModRuntime.GunReloadKey != null && ModRuntime.GunReloadKey.GetKeybindDown())
            {
                if (loadout.Active == WeaponId.PhysicsGun)
                {
                    UnfreezeAllPhysBodies();
                }
                else
                {
                    ResetSpecialModes();
                    if (loadout.StartReload())
                    {
                        PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                    }
                }
            }

            if (loadout.Active == WeaponId.Vape)
            {
                StopFlameAndPhys();
                HandleVapeInput(now, cam, dt);
                return;
            }

            ResetVapeInhale();

            if (loadout.Active == WeaponId.PhysicsGun)
            {
                flameFiring = false;
                widowFiring = false;
                HandlePhysicsGunInput(now, cam, dt, wheel);
                return;
            }

            if (physGrabbedRb != null)
            {
                ReleasePhysGun(false);
            }

            if (loadout.Active == WeaponId.Flamethrower)
            {
                widowFiring = false;
                HandleFlamethrowerInput(now, cam, dt);
                return;
            }

            if (flameFiring)
            {
                flameFiring = false;
                StopLoopAudio();
            }

            bool down = Input.GetMouseButtonDown(0);
            bool held = Input.GetMouseButton(0);
            widowFiring = loadout.Active == WeaponId.Widowmaker && held && !loadout.IsReloading && loadout.LoadedAmmo > 0;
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
            ResetSpecialModes();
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

        private void HandleVehicleVapeInput(double now, Camera cam, float dt)
        {
            // While sitting/driving inside a vehicle, allow pressing 0 (or holster key) to pull out / put away the Vape
            // and hold RMB to hit it so LMB stays completely free for dashboard switches & ignition!
            if (Input.GetKeyDown(KeyCode.Alpha0))
            {
                SelectAndAnnounce(WeaponId.Vape, now, cam);
            }
            else if (loadout.Active == WeaponId.Vape && ModRuntime.GunToggleKey != null && ModRuntime.GunToggleKey.GetKeybindDown())
            {
                ResetVapeInhale();
                loadout.Select(WeaponId.None);
                ShowBanner("Holstered");
                PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
            }

            if (loadout.Active != WeaponId.Vape)
            {
                ResetVapeInhale();
                return;
            }

            if (ModRuntime.GunReloadKey != null && ModRuntime.GunReloadKey.GetKeybindDown())
            {
                ResetVapeInhale();
                if (loadout.StartReload())
                {
                    PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                }
            }

            HandleVapeInput(now, cam, dt, true);
        }

        private void HandleVapeInput(double now, Camera cam, float dt)
        {
            HandleVapeInput(now, cam, dt, false);
        }

        private void HandleVapeInput(double now, Camera cam, float dt, bool inVehicle)
        {
            const float MaxBlinkerSeconds = 3.5f;

            // On foot: hold LMB or RMB to puff! Inside a vehicle: hold RMB so LMB stays free for car controls.
            bool held = inVehicle ? Input.GetMouseButton(1) : (Input.GetMouseButton(0) || Input.GetMouseButton(1));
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
                    vapeTipWispTimer = 0.04f;
                    StartVapeInhaleAudio();
                    PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                }

                vapeInhaleTime += dt;
                vapeTipWispTimer -= dt;
                if (vapeTipWispTimer <= 0f && localRig != null)
                {
                    vapeTipWispTimer = 0.11f;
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
                if (vapeInhaleTime >= 0.05f)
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
            float strength = Mathf.Clamp(vapeInhaleTime / 2.8f, 0.36f, 1.0f);
            int juiceUsed = Mathf.Clamp(Mathf.RoundToInt(vapeInhaleTime * 4.5f), 2, 16);

            StopVapeInhaleAudio();
            vapeInhaling = false;
            vapeInhaleTime = 0f;

            loadout.RecordVapePuff(juiceUsed);

            // Actually smoke up: build buzz, relieve MSC PlayerStress, and add slight cottonmouth/munchies!
            smokeBuzz = Mathf.Clamp01(smokeBuzz + (blinker ? 0.42f : (0.14f + strength * 0.24f)));
            smokeVeilAlpha = Mathf.Max(smokeVeilAlpha, 0.26f + strength * 0.34f);

            FsmFloat stress = FsmVariables.GlobalVariables.FindFsmFloat("PlayerStress");
            if (stress != null && stress.Value > 0f)
            {
                stress.Value = Mathf.Max(0f, stress.Value - (12f + strength * 26f));
            }
            FsmFloat thirst = FsmVariables.GlobalVariables.FindFsmFloat("PlayerThirst");
            if (thirst != null && thirst.Value < 92f)
            {
                thirst.Value = Mathf.Min(92f, thirst.Value + (0.7f + strength * 1.8f));
            }
            FsmFloat hunger = FsmVariables.GlobalVariables.FindFsmFloat("PlayerHunger");
            if (hunger != null && hunger.Value < 92f)
            {
                hunger.Value = Mathf.Min(92f, hunger.Value + (0.5f + strength * 1.3f));
            }

            if (localAudio != null)
            {
                localAudio.pitch = UnityEngine.Random.Range(0.92f, 1.05f);
                localAudio.PlayOneShot(WeaponAudio.VapeExhale, 0.62f + 0.38f * strength);
            }

            vapeExhaleDuration = 1.05f + 1.25f * strength;
            vapeExhaleRemaining = vapeExhaleDuration;
            vapeExhaleStrength = strength;
            vapeExhalePuffTimer = 0f;

            // Emit the initial dense cloud burst immediately on the release frame!
            if (cam != null)
            {
                Vector3 fwd = cam.transform.forward;
                Vector3 right = cam.transform.right;
                Vector3 up = cam.transform.up;
                Vector3 mouth = cam.transform.position + fwd * 0.42f - up * 0.08f;
                destruction.SpawnVapeExhaleStep(mouth, fwd, right, up, strength, 0f);
            }

            int buzzPct = Mathf.RoundToInt(smokeBuzz * 100f);
            if (blinker)
            {
                ShowBanner("BLINKER! SMOKED UP (" + buzzPct + "%)");
                destruction.AddCameraShake(0.14f);
            }
            else if (buzzPct >= 60)
            {
                ShowBanner(localInVehicle ? "HOTBOXING! (" + buzzPct + "%)" : "SMOKED UP (" + buzzPct + "%)");
            }

            PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
        }

        private void TickLocalVapeExhale(float dt, Camera cam)
        {
            if (vapeExhaleRemaining <= 0f || dt <= 0f) return;

            vapeExhaleRemaining -= dt;
            vapeExhalePuffTimer -= dt;
            if (vapeExhalePuffTimer > 0f || cam == null) return;

            vapeExhalePuffTimer = 0.032f;
            float progress = vapeExhaleDuration > 0.01f
                ? Mathf.Clamp01(1f - (vapeExhaleRemaining / vapeExhaleDuration))
                : 1f;
            Vector3 fwd = cam.transform.forward;
            Vector3 right = cam.transform.right;
            Vector3 up = cam.transform.up;
            Vector3 mouth = cam.transform.position + fwd * 0.42f - up * 0.085f;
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

        private void ResetSpecialModes()
        {
            ResetVapeInhale();
            StopFlameAndPhys();
            widowFiring = false;
        }

        private void StopFlameAndPhys()
        {
            if (flameFiring)
            {
                flameFiring = false;
                StopLoopAudio();
            }
            if (physGrabbedRb != null)
            {
                ReleasePhysGun(false);
            }
        }

        private void StartLoopAudio(AudioClip clip, float volume)
        {
            if (loopAudio == null || clip == null) return;
            if (activeLoopClip != clip)
            {
                loopAudio.Stop();
                loopAudio.clip = clip;
                activeLoopClip = clip;
            }
            loopAudio.loop = true;
            loopAudio.volume = volume;
            if (!loopAudio.isPlaying)
            {
                loopAudio.Play();
            }
        }

        private void StopLoopAudio()
        {
            if (loopAudio != null && loopAudio.isPlaying)
            {
                loopAudio.Stop();
            }
            activeLoopClip = null;
        }

        private void HandleFlamethrowerInput(double now, Camera cam, float dt)
        {
            bool held = Input.GetMouseButton(0);
            if (!held || loadout.IsReloading)
            {
                if (flameFiring)
                {
                    flameFiring = false;
                    StopLoopAudio();
                    PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                }
                return;
            }

            WeaponFireOutcome outcome = loadout.TryFire(true, Input.GetMouseButtonDown(0));
            if (outcome == WeaponFireOutcome.DryFire)
            {
                flameFiring = false;
                StopLoopAudio();
                if (localAudio != null) localAudio.PlayOneShot(WeaponAudio.DryClick, 0.8f);
                if (loadout.StartReload())
                {
                    ShowBanner("Swapping Fuel Tanks...");
                    PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
                }
                return;
            }

            if (loadout.LoadedAmmo <= 0)
            {
                flameFiring = false;
                StopLoopAudio();
                return;
            }

            if (!flameFiring)
            {
                flameFiring = true;
                flameJetTimer = 0f;
                flameIgniteTimer = 0f;
                PublishLocalState(now, cam != null ? cam.transform.forward : Vector3.forward, true);
            }

            StartLoopAudio(WeaponAudio.FlameLoop, 0.72f);

            Vector3 origin = cam != null ? cam.transform.position : Vector3.zero;
            Vector3 fwd = cam != null ? cam.transform.forward : Vector3.forward;
            Vector3 right = cam != null ? cam.transform.right : Vector3.right;
            Vector3 up = cam != null ? cam.transform.up : Vector3.up;
            Vector3 nozzle = localRig != null ? localRig.MuzzleWorldPosition : (origin + fwd * 0.55f);

            flameJetTimer -= dt;
            if (flameJetTimer <= 0f)
            {
                flameJetTimer = 0.028f;
                destruction.SpawnFlameJet(nozzle, fwd, right, up);
            }

            flameIgniteTimer -= dt;
            if (flameIgniteTimer <= 0f)
            {
                flameIgniteTimer = 0.085f;
                WeaponSpec spec = loadout.ActiveSpec;
                float range = spec != null ? spec.Range : 13.5f;
                RaycastHit hit;
                if (Physics.SphereCast(origin + fwd * 0.35f, 0.28f, fwd, out hit, range))
                {
                    destruction.IgniteSurface(hit, fwd, currentLocalPlayer, true);
                }
            }
        }

        private void HandlePhysicsGunInput(double now, Camera cam, float dt, float scrollWheel)
        {
            if (cam == null)
            {
                ReleasePhysGun(false);
                return;
            }

            bool held = Input.GetMouseButton(0);
            if (!held)
            {
                if (physGrabbedRb != null)
                {
                    ReleasePhysGun(false);
                    PublishLocalState(now, cam.transform.forward, true);
                }
                else
                {
                    HidePhysBeam();
                }
                return;
            }

            // Try to grab ANY Rigidbody under crosshair up to 45m!
            if (physGrabbedRb == null)
            {
                RaycastHit[] hits = Physics.RaycastAll(cam.transform.position + cam.transform.forward * 0.35f, cam.transform.forward, 45f);
                float bestDist = float.MaxValue;
                RaycastHit bestHit = default(RaycastHit);
                Rigidbody bestRb = null;
                for (int i = 0; i < hits.Length; i++)
                {
                    Collider c = hits[i].collider;
                    if (c == null || c.isTrigger) continue;
                    if (currentLocalPlayer != null && c.transform.IsChildOf(currentLocalPlayer)) continue;
                    Rigidbody rb = c.attachedRigidbody ?? c.GetComponentInParent<Rigidbody>();
                    if (rb == null) continue;
                    if (hits[i].distance < bestDist)
                    {
                        bestDist = hits[i].distance;
                        bestHit = hits[i];
                        bestRb = rb;
                    }
                }

                if (bestRb != null)
                {
                    int rbId = bestRb.GetInstanceID();
                    bool wasFrozen = physFrozenBodies.Remove(bestRb);
                    if (!physOriginalStates.ContainsKey(rbId))
                    {
                        physOriginalStates[rbId] = new PhysBodyBackup
                        {
                            // Frozen bodies had useGravity forced false by us; dynamic MSC items/cars use regular gravity.
                            UseGravity = wasFrozen ? true : (bestRb.useGravity || !bestRb.isKinematic),
                            Drag = bestRb.drag,
                            AngularDrag = bestRb.angularDrag,
                        };
                    }

                    physGrabbedRb = bestRb;
                    bestRb.isKinematic = false;
                    bestRb.useGravity = false;
                    bestRb.WakeUp();

                    physGrabLocalPoint = bestRb.transform.InverseTransformPoint(bestHit.point);
                    physGrabDist = Mathf.Clamp(bestHit.distance, 1.8f, 42f);
                    physGrabRelRot = Quaternion.Inverse(cam.transform.rotation) * bestRb.transform.rotation;
                    physLastTargetPos = bestHit.point;
                    physSparkTimer = 0f;

                    destruction.SpawnPhysGunSparks(bestHit.point, false);
                    StartLoopAudio(WeaponAudio.PhysGunLoop, 0.52f);
                    PublishLocalState(now, cam.transform.forward, true);
                }
                else
                {
                    // Draw idle cyan targeting beam straight out while holding LMB on empty air!
                    Vector3 muzzlePos = localRig != null ? localRig.MuzzleWorldPosition : (cam.transform.position + cam.transform.forward * 0.5f);
                    Vector3 aimEnd = cam.transform.position + cam.transform.forward * 14f;
                    UpdatePhysBeamVisual(muzzlePos, cam.transform.forward, aimEnd);
                    StartLoopAudio(WeaponAudio.PhysGunLoop, 0.25f);
                    return;
                }
            }

            if (physGrabbedRb == null)
            {
                ReleasePhysGun(false);
                return;
            }

            // Right-click while grabbing = FREEZE solid in mid-air (just like GMod)!
            if (Input.GetMouseButtonDown(1))
            {
                Vector3 freezePt = physGrabbedRb.transform.TransformPoint(physGrabLocalPoint);
                destruction.SpawnPhysGunSparks(freezePt, true);
                if (localAudio != null) localAudio.PlayOneShot(WeaponAudio.PhysGunFreeze, 0.85f);
                ShowBanner("FROZEN IN MID-AIR ([R] UNFREEZE ALL)");
                ReleasePhysGun(true);
                PublishLocalState(now, cam.transform.forward, true);
                return;
            }

            // Scroll wheel smoothly pushes farther / pulls closer!
            if (Mathf.Abs(scrollWheel) > 0.01f)
            {
                physGrabDist = Mathf.Clamp(physGrabDist + scrollWheel * 12f, 1.4f, 45f);
            }

            // Hold E while moving mouse to rotate the grabbed object in mid-air!
            if (Input.GetKey(KeyCode.E))
            {
                float rx = Input.GetAxisRaw("Mouse X") * 3.8f;
                float ry = Input.GetAxisRaw("Mouse Y") * 3.8f;
                physGrabRelRot = Quaternion.Euler(ry, -rx, 0f) * physGrabRelRot;
            }

            Vector3 targetPoint = cam.transform.position + cam.transform.forward * physGrabDist;
            Vector3 currentGrabWorld = physGrabbedRb.transform.TransformPoint(physGrabLocalPoint);
            Vector3 offset = targetPoint - currentGrabWorld;
            Vector3 desiredVel = offset * 12.5f;
            float maxSpeed = 38f;
            if (desiredVel.magnitude > maxSpeed)
            {
                desiredVel = desiredVel.normalized * maxSpeed;
            }

            physGrabbedRb.WakeUp();
            physGrabbedRb.velocity = Vector3.Lerp(physGrabbedRb.velocity, desiredVel, Mathf.Clamp01(dt * 16f));

            Quaternion targetRot = cam.transform.rotation * physGrabRelRot;
            Quaternion deltaRot = targetRot * Quaternion.Inverse(physGrabbedRb.transform.rotation);
            float angle;
            Vector3 axis;
            deltaRot.ToAngleAxis(out angle, out axis);
            if (angle > 180f) angle -= 360f;
            if (Mathf.Abs(angle) > 0.5f && axis.sqrMagnitude > 0.001f)
            {
                Vector3 angVel = axis.normalized * (angle * Mathf.Deg2Rad * 9.5f);
                if (angVel.magnitude > 16f) angVel = angVel.normalized * 16f;
                physGrabbedRb.angularVelocity = Vector3.Lerp(physGrabbedRb.angularVelocity, angVel, Mathf.Clamp01(dt * 14f));
            }
            else
            {
                physGrabbedRb.angularVelocity *= Mathf.Exp(-dt * 10f);
            }

            physLastTargetPos = targetPoint;
            Vector3 muzzle = localRig != null ? localRig.MuzzleWorldPosition : (cam.transform.position + cam.transform.forward * 0.5f);
            UpdatePhysBeamVisual(muzzle, cam.transform.forward, currentGrabWorld);

            physSparkTimer -= dt;
            if (physSparkTimer <= 0f)
            {
                physSparkTimer = 0.14f;
                destruction.SpawnPhysGunSparks(currentGrabWorld, false);
            }
        }

        private void ReleasePhysGun(bool freeze)
        {
            if (physGrabbedRb != null)
            {
                Rigidbody rb = physGrabbedRb;
                physGrabbedRb = null;
                int rbId = rb.GetInstanceID();
                PhysBodyBackup backup;
                bool hasBackup = physOriginalStates.TryGetValue(rbId, out backup);

                if (freeze)
                {
                    rb.velocity = Vector3.zero;
                    rb.angularVelocity = Vector3.zero;
                    rb.useGravity = false;
                    rb.isKinematic = true;
                    if (!physFrozenBodies.Contains(rb))
                    {
                        physFrozenBodies.Add(rb);
                    }
                }
                else
                {
                    rb.isKinematic = false;
                    rb.drag = hasBackup ? backup.Drag : rb.drag;
                    rb.angularDrag = hasBackup ? backup.AngularDrag : rb.angularDrag;
                    rb.useGravity = hasBackup ? backup.UseGravity : true;
                    rb.WakeUp();
                    physOriginalStates.Remove(rbId);
                }
            }

            HidePhysBeam();
            if (activeLoopClip == WeaponAudio.PhysGunLoop)
            {
                StopLoopAudio();
            }
        }

        private void UnfreezeAllPhysBodies()
        {
            int count = 0;
            for (int i = physFrozenBodies.Count - 1; i >= 0; i--)
            {
                Rigidbody rb = physFrozenBodies[i];
                if (rb != null)
                {
                    int rbId = rb.GetInstanceID();
                    PhysBodyBackup backup;
                    bool hasBackup = physOriginalStates.TryGetValue(rbId, out backup);
                    rb.isKinematic = false;
                    if (hasBackup)
                    {
                        rb.drag = backup.Drag;
                        rb.angularDrag = backup.AngularDrag;
                        rb.useGravity = backup.UseGravity;
                        physOriginalStates.Remove(rbId);
                    }
                    else
                    {
                        rb.useGravity = true;
                    }
                    rb.WakeUp();
                    destruction.SpawnPhysGunSparks(rb.worldCenterOfMass, false);
                    count++;
                }
            }
            physFrozenBodies.Clear();
            if (count > 0)
            {
                if (localAudio != null) localAudio.PlayOneShot(WeaponAudio.PhysGunFreeze, 0.7f);
                ShowBanner("UNFROZE " + count + " OBJECT" + (count == 1 ? "" : "S") + "!");
            }
            else
            {
                ShowBanner("NO FROZEN OBJECTS");
            }
        }

        private void UpdatePhysBeamVisual(Vector3 start, Vector3 barrelDir, Vector3 end)
        {
            if (physBeamObj == null)
            {
                physBeamObj = new GameObject("SSPhysGunBeam");
                physBeamLine = physBeamObj.AddComponent<LineRenderer>();
                physBeamLine.useWorldSpace = true;
                physBeamLine.SetVertexCount(16);
                physBeamLine.SetWidth(0.032f, 0.052f);
                physBeamLine.SetColors(new Color(0.18f, 0.90f, 1.0f, 0.95f), new Color(0.10f, 0.72f, 1.0f, 0.85f));
                Shader addSh = Shader.Find("Particles/Additive") ?? MeshBundle.UnlitShader;
                physBeamMat = new Material(addSh);
                string cp = physBeamMat.HasProperty("_TintColor") ? "_TintColor" : "_Color";
                physBeamMat.SetColor(cp, new Color(0.22f, 0.88f, 1.0f, 0.95f));
                physBeamLine.sharedMaterial = physBeamMat;
                physBeamLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                physBeamLine.receiveShadows = false;

                var lightGo = new GameObject("SSPhysBeamLight");
                lightGo.transform.parent = physBeamObj.transform;
                physTargetLight = lightGo.AddComponent<Light>();
                physTargetLight.type = LightType.Point;
                physTargetLight.color = new Color(0.14f, 0.86f, 1.0f);
                physTargetLight.range = 6.5f;
                physTargetLight.intensity = 2.6f;
            }

            if (!physBeamObj.activeSelf) physBeamObj.SetActive(true);
            float dist = Vector3.Distance(start, end);
            Vector3 ctrl = start + barrelDir.normalized * Mathf.Min(dist * 0.45f, 3.8f);
            float pulse = 0.026f + 0.010f * Mathf.Sin(Time.time * 32f);
            physBeamLine.SetWidth(pulse, pulse * 1.65f);
            for (int i = 0; i < 16; i++)
            {
                float t = i / 15f;
                float omt = 1f - t;
                Vector3 pt = (omt * omt) * start + (2f * omt * t) * ctrl + (t * t) * end;
                if (i > 0 && i < 15)
                {
                    float jitter = Mathf.Sin(Time.time * 38f + i * 1.3f) * 0.014f * Mathf.Sin(t * Mathf.PI);
                    pt += Vector3.up * jitter;
                }
                physBeamLine.SetPosition(i, pt);
            }

            if (physTargetLight != null)
            {
                physTargetLight.transform.position = end;
                physTargetLight.intensity = 2.2f + 0.8f * Mathf.Sin(Time.time * 28f);
            }
        }

        private void HidePhysBeam()
        {
            if (physBeamObj != null && physBeamObj.activeSelf)
            {
                physBeamObj.SetActive(false);
            }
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

            if (spec.IsGrenadeLauncher)
            {
                SpawnGrenade(muzzle + aimDir * 0.22f, aimDir, spec, true);
            }
            else if (spec.IsExplosive)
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
            float spread = spec.SpreadDegrees * Mathf.Lerp(1f, spec.IsSniper ? 0.05f : 0.32f, adsBlend);
            for (int i = 0; i < pellets; i++)
            {
                Vector3 shotDir = ApplySpread(dir, spread);
                Vector3 end = origin + shotDir * spec.Range;

                RaycastHit hit;
                if (Physics.Raycast(origin + shotDir * 0.28f, shotDir, out hit, spec.Range))
                {
                    end = hit.point;
                    float damage = DamageFor(spec.Id);
                    if (spec.IsWidowmaker)
                    {
                        destruction.HandleLaserImpact(hit, shotDir, damage, spec.HitImpulse, applyPhysics);
                    }
                    else
                    {
                        float holeSize = spec.RedShell ? 0.042f : (spec.IsSniper ? 0.095f : (spec.Id == WeaponId.Rifle ? 0.075f : 0.056f));
                        destruction.HandleBulletImpact(hit, shotDir, damage, spec.HitImpulse, holeSize, applyPhysics);
                    }
                    if (applyPhysics && hit.rigidbody != null && !hit.rigidbody.isKinematic)
                    {
                        hit.rigidbody.AddForceAtPosition(shotDir * spec.HitImpulse, hit.point, ForceMode.Impulse);
                    }
                }

                if (spec.IsWidowmaker)
                {
                    SpawnLaserBeam(muzzle, end);
                }
                else
                {
                    SpawnTracer(muzzle, end, spec.RedShell);
                }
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
                case WeaponId.Sniper: return 165f;
                case WeaponId.Widowmaker: return 28f;
                default: return 35f;
            }
        }

        private void SpawnLaserBeam(Vector3 start, Vector3 end)
        {
            Vector3 diff = end - start;
            float dist = diff.magnitude;
            if (dist < 0.2f) return;

            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "WidowLaserBeam";
            Collider col = go.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);

            float len = Mathf.Min(dist, 95f);
            go.transform.position = start + diff.normalized * (len * 0.5f + 0.08f);
            go.transform.rotation = Quaternion.LookRotation(diff.normalized);
            go.transform.localScale = new Vector3(0.022f, 0.022f, len);

            Shader addSh = Shader.Find("Particles/Additive") ?? MeshBundle.UnlitShader;
            var mat = new Material(addSh);
            string cp = mat.HasProperty("_TintColor") ? "_TintColor" : "_Color";
            mat.SetColor(cp, new Color(1.0f, 0.14f, 0.10f, 0.96f));
            Renderer r = go.GetComponent<Renderer>();
            r.material = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            tracers.Add(new TracerFx { Go = go, Age = 0f, Life = 0.065f });
        }

        private void SpawnGrenade(Vector3 start, Vector3 dir, WeaponSpec spec, bool dealsPhysics)
        {
            var go = new GameObject("GL40Grenade");
            go.transform.position = start;
            go.transform.rotation = Quaternion.LookRotation(dir.normalized);

            GameObject shell = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            Collider col = shell.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);
            shell.transform.parent = go.transform;
            shell.transform.localPosition = Vector3.zero;
            shell.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            shell.transform.localScale = new Vector3(0.055f, 0.075f, 0.055f);
            shell.GetComponent<Renderer>().material = MeshBundle.CreateMaterial(SsmMaterialKind.Brass, new Color32(215, 165, 52, 255));

            Vector3 launchVel = (dir.normalized + Vector3.up * 0.14f).normalized * spec.ProjectileSpeed;
            grenades.Add(new GrenadeProjectile
            {
                Go = go,
                Velocity = launchVel,
                Age = 0f,
                FuseLeft = 2.6f,
                Bounced = false,
                DealsPhysics = dealsPhysics,
                SmokeTimer = 0f,
            });
        }

        private void UpdateGrenades(float dt)
        {
            WeaponSpec glSpec = WeaponCatalog.Get(WeaponId.GrenadeLauncher);
            for (int i = grenades.Count - 1; i >= 0; i--)
            {
                GrenadeProjectile g = grenades[i];
                g.Age += dt;
                g.FuseLeft -= dt;
                if (g.Go == null)
                {
                    grenades.RemoveAt(i);
                    continue;
                }

                if (g.FuseLeft <= 0f)
                {
                    DetonateRocket(g.Go.transform.position, Vector3.up, null, glSpec, g.DealsPhysics);
                    UnityEngine.Object.Destroy(g.Go);
                    grenades.RemoveAt(i);
                    continue;
                }

                Vector3 pos = g.Go.transform.position;
                g.Velocity.y -= 14.5f * dt;
                Vector3 step = g.Velocity * dt;
                float dist = step.magnitude;

                RaycastHit hit;
                if (dist > 0.001f && Physics.Raycast(pos, step / dist, out hit, dist + 0.12f))
                {
                    bool hitLiveTarget = hit.collider != null && (
                        hit.collider.GetComponentInParent<Drivetrain>() != null
                        || hit.collider.GetComponentInParent<RoamingNpcHitbox>() != null);
                    if (hitLiveTarget || g.Bounced)
                    {
                        DetonateRocket(hit.point, hit.normal, hit.collider, glSpec, g.DealsPhysics);
                        UnityEngine.Object.Destroy(g.Go);
                        grenades.RemoveAt(i);
                        continue;
                    }

                    // First bounce off ground/wall -> crisp metallic ricochet + short 0.38s fuse!
                    g.Bounced = true;
                    g.FuseLeft = Mathf.Min(g.FuseLeft, 0.38f);
                    g.Velocity = Vector3.Reflect(g.Velocity, hit.normal) * 0.46f;
                    g.Go.transform.position = hit.point + hit.normal * 0.08f;
                    continue;
                }

                g.Go.transform.position = pos + step;
                if (g.Velocity.sqrMagnitude > 0.1f)
                {
                    g.Go.transform.rotation = Quaternion.LookRotation(g.Velocity.normalized);
                }

                g.SmokeTimer -= dt;
                if (g.SmokeTimer <= 0f)
                {
                    g.SmokeTimer = 0.035f;
                    SpawnSmokePuff(pos);
                }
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

            bool activeSpecial = vapeInhaling || flameFiring || (physGrabbedRb != null) || widowFiring;
            bool changed = force
                || loadout.Active != lastPublishedWeapon
                || loadout.ShotSequence != lastPublishedShot
                || loadout.IsReloading != lastPublishedReload
                || activeSpecial != lastPublishedInhale;

            if (!changed)
            {
                return;
            }

            lastPublishedWeapon = loadout.Active;
            lastPublishedShot = loadout.ShotSequence;
            lastPublishedReload = loadout.IsReloading;
            lastPublishedInhale = activeSpecial;
            nextNetworkPublish = now + 0.08;

            Vector3 dir = aimDir.sqrMagnitude > 0.0001f ? aimDir.normalized : Vector3.forward;
            int[] encoded = WeaponWire.Encode(new WeaponWireState
            {
                Weapon = loadout.Active,
                ShotSequence = loadout.ShotSequence,
                Reloading = loadout.IsReloading,
                Inhaling = activeSpecial,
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

                        if (spec.IsGrenadeLauncher)
                        {
                            SpawnGrenade(muzzle + aim * 0.22f, aim, spec, false);
                        }
                        else if (spec.IsExplosive)
                        {
                            SpawnRocket(muzzle + aim * 0.25f, aim, spec, false);
                        }
                        else if (!spec.IsFlamethrower && !spec.IsPhysicsGun)
                        {
                            FireRaycastPellets(muzzle, aim, muzzle, spec, false, 0f);
                        }
                    }
                }

                // Remote player live Flamethrower fire stream!
                if (spec != null && spec.IsFlamethrower && state.Inhaling && avatar.HeadTransform != null)
                {
                    gun.RemoteFlameTick -= dt;
                    if (gun.RemoteFlameTick <= 0f)
                    {
                        gun.RemoteFlameTick = 0.04f;
                        Transform ht = avatar.HeadTransform;
                        Vector3 nozzle = gun.Rig.MuzzleWorldPosition;
                        destruction.SpawnFlameJet(nozzle, ht.forward, ht.right, ht.up);
                        RaycastHit fhit;
                        if (Physics.Raycast(nozzle, ht.forward, out fhit, 12f))
                        {
                            destruction.IgniteSurface(fhit, ht.forward, currentLocalPlayer, false);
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
                bool remoteAim = spec != null && state.Inhaling && (spec.IsVape || spec.IsWidowmaker || spec.IsFlamethrower || spec.IsPhysicsGun);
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

            loopAudio = localRig.Root.gameObject.AddComponent<AudioSource>();
            loopAudio.playOnAwake = false;
            loopAudio.loop = true;
            loopAudio.spatialBlend = 0f;
        }

        private void DestroyLocalRig()
        {
            ResetSpecialModes();
            RestoreAdsFov();
            if (localRig != null)
            {
                localRig.Destroy();
                localRig = null;
            }

            attachedCamera = null;
            localAudio = null;
            vapeInhaleAudio = null;
            loopAudio = null;
            activeLoopClip = null;
        }

        private void UpdateAdsFov(Camera cam, WeaponSpec spec, float adsBlend)
        {
            if (cam == null) return;

            float buzzFovWave = smokeBuzz > 0.18f
                ? (Mathf.Sin(Time.time * 0.95f) * 2.2f * ((smokeBuzz - 0.18f) / 0.82f))
                : 0f;

            if ((spec == null || adsBlend <= 0.001f) && Mathf.Abs(buzzFovWave) < 0.05f)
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

            if (spec == null || adsBlend <= 0.001f)
            {
                cam.fieldOfView = Mathf.Clamp(savedBaseFov + buzzFovWave, 35f, 105f);
                return;
            }

            float zoomDelta;
            float minFov = 28f;
            switch (spec.Id)
            {
                case WeaponId.Sniper: zoomDelta = 52f; minFov = 17f; break;
                case WeaponId.Rpg: zoomDelta = 26f; break;
                case WeaponId.GrenadeLauncher: zoomDelta = 16f; break;
                case WeaponId.Rifle: zoomDelta = 20f; break;
                case WeaponId.Smg: zoomDelta = 14f; break;
                default: zoomDelta = 12f; break;
            }

            float targetFov = Mathf.Max(minFov, savedBaseFov - zoomDelta);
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
            if (!ModRuntime.GunsEnabled)
            {
                return;
            }

            bool hasSmokeOverlay = !Cursor.visible && (smokeVeilAlpha > 0.01f || smokeBuzz > 0.15f);
            if (!loadout.IsEquipped && statusBannerTimer <= 0f && !hasSmokeOverlay)
            {
                return;
            }

            EnsureHudStyles();

            if (hasSmokeOverlay)
            {
                DrawSmokeUpOverlays();
            }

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
                float w = 260f;
                float h = 28f;
                var rect = new Rect((Screen.width - w) * 0.5f, Screen.height - 130f, w, h);
                GUI.DrawTexture(rect, darkTex);
                GUI.Label(rect, statusBanner, hudTitleStyle);
            }
        }

        private void DrawSmokeUpOverlays()
        {
            Color prev = GUI.color;
            // Rolling milky vapor mist washing gently across the lower screen when exhaling a huge cloud!
            if (smokeVeilAlpha > 0.01f && smokeVeilTex != null)
            {
                GUI.color = new Color(0.92f, 0.95f, 0.98f, Mathf.Clamp(smokeVeilAlpha * 0.55f, 0f, 0.40f));
                GUI.DrawTexture(new Rect(0f, Screen.height * 0.28f, Screen.width, Screen.height * 0.72f), smokeVeilTex);
            }

            // Warm dreamy smoked-up haze vignette around edges when buzzed (>15%).
            if (smokeBuzz > 0.15f && buzzVignetteTex != null)
            {
                float intensity = Mathf.Clamp01((smokeBuzz - 0.15f) / 0.85f);
                float pulse = 0.88f + 0.12f * Mathf.Sin(Time.time * 1.4f);
                GUI.color = new Color(0.95f, 0.72f, 0.42f, intensity * 0.34f * pulse);
                GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), buzzVignetteTex);
            }

            GUI.color = prev;
        }

        private void DrawCrosshair()
        {
            float ads = localRig != null ? localRig.AdsBlend : 0f;
            float cx = Screen.width * 0.5f;
            float cy = Screen.height * 0.5f;

            // Fullscreen magnified optical sniper scope with mildot crosshairs!
            if (loadout.Active == WeaponId.Sniper && !loadout.IsReloading && ads > 0.78f)
            {
                DrawSniperScopeOverlay(cx, cy);
                return;
            }

            // Crisp cyan center diamond for GMod Physics Gun
            if (loadout.Active == WeaponId.PhysicsGun)
            {
                GUI.DrawTexture(new Rect(cx - 5f, cy - 1f, 10f, 2f), cyanTex);
                GUI.DrawTexture(new Rect(cx - 1f, cy - 5f, 2f, 10f), cyanTex);
                return;
            }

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

        private void DrawSniperScopeOverlay(float cx, float cy)
        {
            float size = Mathf.Min(Screen.width, Screen.height);
            float left = cx - size * 0.5f;
            float top = cy - size * 0.5f;
            if (left > 0f)
            {
                GUI.DrawTexture(new Rect(0f, 0f, left + 1f, Screen.height), blackTex);
                GUI.DrawTexture(new Rect(left + size - 1f, 0f, Screen.width - (left + size) + 2f, Screen.height), blackTex);
            }
            if (top > 0f)
            {
                GUI.DrawTexture(new Rect(0f, 0f, Screen.width, top + 1f), blackTex);
                GUI.DrawTexture(new Rect(0f, top + size - 1f, Screen.width, Screen.height - (top + size) + 2f), blackTex);
            }
            if (sniperScopeTex != null)
            {
                GUI.DrawTexture(new Rect(left, top, size, size), sniperScopeTex);
            }
            // Fine mildot reticle hairs + rangefinder ticks
            GUI.DrawTexture(new Rect(left, cy - 0.75f, size, 1.5f), blackTex);
            GUI.DrawTexture(new Rect(cx - 0.75f, top, 1.5f, size), blackTex);
            float step = size * 0.055f;
            for (int k = 1; k <= 4; k++)
            {
                float d = k * step;
                GUI.DrawTexture(new Rect(cx - 6f, cy + d - 0.75f, 12f, 1.5f), blackTex);
                GUI.DrawTexture(new Rect(cx - 6f, cy - d - 0.75f, 12f, 1.5f), blackTex);
                GUI.DrawTexture(new Rect(cx + d - 0.75f, cy - 6f, 1.5f, 12f), blackTex);
                GUI.DrawTexture(new Rect(cx - d - 0.75f, cy - 6f, 1.5f, 12f), blackTex);
            }
            // Illuminated red center dot
            Color prev = GUI.color;
            GUI.color = new Color(1f, 0.15f, 0.12f, 0.92f);
            GUI.DrawTexture(new Rect(cx - 1.5f, cy - 1.5f, 3f, 3f), whiteTex);
            GUI.color = prev;
        }

        private void DrawAmmoHud()
        {
            WeaponSpec spec = loadout.ActiveSpec;
            if (spec == null) return;

            float panelW = 326f;
            float panelH = 110f;
            float x = Screen.width - panelW - 18f;
            float y = Screen.height - panelH - 18f;

            GUI.Box(new Rect(x, y, panelW, panelH), GUIContent.none, hudBoxStyle);
            GUI.DrawTexture(new Rect(x, y, panelW, 3f), spec.IsPhysicsGun ? cyanTex : amberTex);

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
                    float puffBar = Mathf.Clamp01(vapeInhaleTime / 3.5f);
                    GUI.DrawTexture(new Rect(x + 10f, y + 57f, (panelW - 20f) * puffBar, 5f), amberTex);
                }
                else if (smokeBuzz > 0.05f)
                {
                    string hitKey = localInVehicle ? "HOLD RMB" : "HOLD LMB/RMB";
                    int buzzPct = Mathf.RoundToInt(smokeBuzz * 100f);
                    GUI.Label(new Rect(x + 10f, y + 54f, panelW - 20f, 16f), "BUZZ " + buzzPct + "%  |  " + hitKey + " TO SMOKE UP", hudSubStyle);
                }
                else
                {
                    string hint = localInVehicle
                        ? "HOLD RMB TO HOTBOX  |  R NEW POD  |  0 PUT AWAY"
                        : "HOLD LMB/RMB TO HIT  |  R NEW POD  |  G PUT AWAY";
                    GUI.Label(new Rect(x + 10f, y + 54f, panelW - 20f, 16f), hint, hudSubStyle);
                }
            }
            else if (spec.IsPhysicsGun)
            {
                string pgText = physGrabbedRb != null
                    ? ("GRABBED (" + physGrabDist.ToString("0.0", CultureInfo.InvariantCulture) + "m)")
                    : ("READY  |  " + physFrozenBodies.Count + " FROZEN");
                GUI.Label(new Rect(x + 10f, y + 24f, panelW - 20f, 32f), pgText, hudAmmoStyle);
                string pgHint = physGrabbedRb != null
                    ? "SCROLL DIST  |  RMB FREEZE  |  HOLD E ROTATE"
                    : "HOLD LMB GRAB  |  R UNFREEZE ALL  |  G HOLSTER";
                GUI.Label(new Rect(x + 10f, y + 54f, panelW - 20f, 16f), pgHint, hudSubStyle);
            }
            else if (spec.IsFlamethrower)
            {
                string flText = loadout.IsReloading
                    ? "NEW TANKS..."
                    : (loadout.LoadedAmmo.ToString(CultureInfo.InvariantCulture) + "% FUEL");
                GUI.Label(new Rect(x + 10f, y + 24f, panelW - 20f, 32f), flText, hudAmmoStyle);
                if (loadout.IsReloading)
                {
                    GUI.DrawTexture(new Rect(x + 10f, y + 57f, (panelW - 20f) * loadout.ReloadProgress, 5f), amberTex);
                }
                else
                {
                    GUI.Label(new Rect(x + 10f, y + 54f, panelW - 20f, 16f), "HOLD LMB BURN STUFF  |  R NEW TANKS  |  G HOLSTER", hudSubStyle);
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
                    string aimLabel = spec.IsSniper ? "RMB SCOPE" : "RMB ADS";
                    GUI.Label(new Rect(x + 10f, y + 54f, panelW - 20f, 16f), "LMB FIRE  |  " + aimLabel + "  |  R RELOAD  |  G HOLSTER", hudSubStyle);
                }
            }

            // 2-row 11-slot weapon strip (Row 1: 5..9,0 | Row 2: -,=,[,],\ or Tab/Scroll).
            string[] keyLabels = { "5", "6", "7", "8", "9", "0", "-", "=", "[", "]", "\\" };
            float row1W = (panelW - 16f) / 6f;
            float row2W = (panelW - 16f) / 5f;
            for (int i = 0; i < WeaponCatalog.All.Length; i++)
            {
                WeaponSpec s = WeaponCatalog.All[i];
                bool selected = s.Id == loadout.Active;
                Rect slotRect;
                if (i < 6)
                {
                    slotRect = new Rect(x + 8f + i * row1W, y + panelH - 36f, row1W - 2f, 16f);
                }
                else
                {
                    slotRect = new Rect(x + 8f + (i - 6) * row2W, y + panelH - 19f, row2W - 2f, 16f);
                }
                string kl = i < keyLabels.Length ? keyLabels[i] : "";
                GUI.Label(slotRect, kl + ":" + s.ShortName, selected ? hudSlotActiveStyle : hudSlotStyle);
            }
        }

        private void EnsureHudStyles()
        {
            if (darkTex == null)
            {
                darkTex = MakeSolid(new Color(0.08f, 0.08f, 0.09f, 0.80f));
                amberTex = MakeSolid(new Color(0.92f, 0.72f, 0.14f, 0.95f));
                cyanTex = MakeSolid(new Color(0.16f, 0.86f, 1.0f, 0.95f));
                whiteTex = MakeSolid(new Color(1f, 1f, 1f, 0.78f));
                blackTex = MakeSolid(new Color(0f, 0f, 0f, 0.98f));
                smokeVeilTex = MakeSmokeVeilTexture();
                buzzVignetteTex = MakeBuzzVignetteTexture();
                sniperScopeTex = MakeSniperScopeTexture();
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

        private static Texture2D MakeSmokeVeilTexture()
        {
            const int w = 64;
            const int h = 64;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                // y=0 is bottom in Unity Texture2D, y=h-1 is top (fade smoothly up to transparent).
                float v = y / (float)(h - 1);
                float vert = Mathf.Pow(Mathf.Clamp01(1f - v), 1.6f);
                for (int x = 0; x < w; x++)
                {
                    float nx = (x / (float)(w - 1)) * 2f - 1f;
                    float horiz = 1f - 0.35f * nx * nx;
                    float wave = 0.82f + 0.18f * Mathf.Sin(nx * 5.2f + v * 3.1f) * Mathf.Cos(v * 4.7f - nx * 2.4f);
                    byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(vert * horiz * wave * 255f), 0, 255);
                    px[y * w + x] = new Color32(255, 255, 255, a);
                }
            }

            tex.SetPixels32(px);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeBuzzVignetteTexture()
        {
            const int s = 64;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            var px = new Color32[s * s];
            for (int y = 0; y < s; y++)
            {
                float ny = (y / (float)(s - 1)) * 2f - 1f;
                for (int x = 0; x < s; x++)
                {
                    float nx = (x / (float)(s - 1)) * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    float vig = Mathf.Clamp01((r - 0.48f) / 0.82f);
                    vig = vig * vig;
                    byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(vig * 255f), 0, 255);
                    px[y * s + x] = new Color32(255, 255, 255, a);
                }
            }

            tex.SetPixels32(px);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeSniperScopeTexture()
        {
            const int s = 256;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            var px = new Color32[s * s];
            for (int y = 0; y < s; y++)
            {
                float ny = (y / (float)(s - 1)) * 2f - 1f;
                for (int x = 0; x < s; x++)
                {
                    float nx = (x / (float)(s - 1)) * 2f - 1f;
                    float r = Mathf.Sqrt(nx * nx + ny * ny);
                    if (r >= 0.86f)
                    {
                        px[y * s + x] = new Color32(0, 0, 0, 250);
                    }
                    else if (r >= 0.80f)
                    {
                        float u = (r - 0.80f) / 0.06f;
                        byte a = (byte)Mathf.Clamp(Mathf.RoundToInt(u * u * 250f), 0, 250);
                        px[y * s + x] = new Color32(0, 0, 0, a);
                    }
                    else
                    {
                        px[y * s + x] = new Color32(0, 22, 18, 12);
                    }
                }
            }
            tex.SetPixels32(px);
            tex.Apply();
            return tex;
        }

        public void Dispose()
        {
            ReleasePhysGun(false);
            UnfreezeAllPhysBodies();
            StopLoopAudio();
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
            for (int i = 0; i < grenades.Count; i++) if (grenades[i].Go != null) UnityEngine.Object.Destroy(grenades[i].Go);
            for (int i = 0; i < explosions.Count; i++) if (explosions[i].Sphere != null) UnityEngine.Object.Destroy(explosions[i].Sphere);
            tracers.Clear();
            rockets.Clear();
            grenades.Clear();
            explosions.Clear();
            physFrozenBodies.Clear();
            physOriginalStates.Clear();
            if (physBeamObj != null) { UnityEngine.Object.Destroy(physBeamObj); physBeamObj = null; }
            if (physBeamMat != null) { UnityEngine.Object.Destroy(physBeamMat); physBeamMat = null; }
            physBeamLine = null;
            physTargetLight = null;
            smokeBuzz = 0f;
            smokeVeilAlpha = 0f;
            if (smokeVeilTex != null) { UnityEngine.Object.Destroy(smokeVeilTex); smokeVeilTex = null; }
            if (buzzVignetteTex != null) { UnityEngine.Object.Destroy(buzzVignetteTex); buzzVignetteTex = null; }
            if (sniperScopeTex != null) { UnityEngine.Object.Destroy(sniperScopeTex); sniperScopeTex = null; }
        }
    }
}
