using System;
using System.Collections.Generic;
using System.Globalization;
using HutongGames.PlayMaker;
using MSCLoader;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.Players;
using SummerSync.Core.Weapons;
using SummerSync.Core.World;
using SummerSync.Unity.Assets;
using SummerSync.Unity.Players;
using SummerSync.Unity.Weapons;
using UnityEngine;

namespace SummerSync.Unity.World
{
    /// <summary>
    /// Attached to each roaming MSC NPC's hitbox collider so WeaponSystem bullets and RPG blasts
    /// can damage, knock back, panic, provoke, and kill roaming NPCs directly.
    /// </summary>
    internal sealed class RoamingNpcHitbox : MonoBehaviour
    {
        public int SlotIndex;
        public RoamingNpcSync Owner;

        public void TakeBullet(Vector3 hitPoint, Vector3 direction, float damage, float impulse)
        {
            if (Owner != null)
            {
                Owner.DamageNpc(SlotIndex, hitPoint, direction, damage, impulse);
            }
        }

        public void TakeExplosion(Vector3 center, float radius, float force)
        {
            if (Owner != null)
            {
                Owner.BlastNpc(SlotIndex, center, radius, force);
            }
        }
    }

    /// <summary>
    /// Spawns casual roaming NPCs spread sparsely across Perajarvi (1 per landmark zone — never crowded
    /// in a single spot) using ONLY existing native MSC NPCs via <see cref="CharacterModel"/>.
    /// - Dead NPCs respawn cleanly after ~1 minute (55–65 s), and if the player's area has zero alive
    ///   roaming NPCs for ~1 minute a distant idle NPC smoothly walks in from nearby.
    /// - Each NPC life has an independent 5% chance to be secretly armed and pull a gun out on the
    ///   player (pistol, SMG, shotgun, or RK-62) when approached or provoked, engaging in a real gunfight.
    /// - Never drops groceries/bottles into the world and plays hi.mp3 on death.
    /// </summary>
    internal sealed class RoamingNpcSync
    {
        private const string TallyPrefix = "roam/";
        private const float MaxActiveDistance = 260f;
        private const float WaterLevelY = -1.1f;
        private const float RespawnDelayMin = 55f;
        private const float RespawnDelayMax = 65f;
        private const float CorpseHideDelay = 22f;
        private const float AmbientSpawnInterval = 60f;
        private const float NearbyCheckRadius = 120f;
        private const float ArmedChance = 0.05f;
        private const float ArmedDetectRange = 22f;
        private const float ArmedDisengageRange = 58f;
        private const float DrawWarningDuration = 0.75f;
        private const float PlayerMaxHp = 100f;
        private const float PlayerRegenDelay = 7.0f;
        private const float PlayerRegenRate = 12.0f;

        private struct ZoneDef
        {
            public readonly string AnchorPath;
            public readonly Vector3 Offset;
            public readonly float WanderRadius;
            public readonly int PreferredLook;

            public ZoneDef(string anchorPath, Vector3 offset, float wanderRadius, int preferredLook)
            {
                AnchorPath = anchorPath;
                Offset = offset;
                WanderRadius = wanderRadius;
                PreferredLook = preferredLook;
            }
        }

        // 16 widely separated Perajarvi zones: 1 casual NPC per zone so the world feels alive without crowding.
        private static readonly ZoneDef[] Zones =
        {
            new ZoneDef("YARD",                 new Vector3(22f, 0f, 32f),    40f, 0),  // Home dirt road
            new ZoneDef("YARD",                 new Vector3(-46f, 0f, 50f),   46f, 1),  // Home crossroad / mailbox
            new ZoneDef("STORE",                new Vector3(10f, 0f, -15f),   38f, 2),  // Teimo's shop / pub front
            new ZoneDef("PERAJARVI",            new Vector3(-26f, 0f, 18f),   45f, 3),  // Perajarvi town road
            new ZoneDef("PERAJARVI",            new Vector3(28f, 0f, -24f),   45f, 4),  // Perajarvi east side
            new ZoneDef("SOCCER",               new Vector3(14f, 0f, -14f),   42f, 5),  // Soccer field
            new ZoneDef("INSPECTION",           new Vector3(-18f, 0f, 22f),   38f, 6),  // Lindell inspection
            new ZoneDef("REPAIRSHOP",           new Vector3(-20f, 0f, -24f),  44f, 7),  // Fleetari's road
            new ZoneDef("REPAIRSHOP",           new Vector3(44f, 0f, 36f),    50f, 8),  // Loppe crossroads
            new ZoneDef("JOBS/StrawberryField", new Vector3(14f, 0f, 20f),    42f, 9),  // Strawberry field
            new ZoneDef("DANCEHALL",            new Vector3(-16f, 0f, 18f),   44f, 10), // Dance pavilion
            new ZoneDef("RYKIPOHJA/WaterWell",  new Vector3(16f, 0f, -14f),   46f, 11), // Rykipohja
            new ZoneDef("WATERFACILITY",        new Vector3(-16f, 0f, 22f),   42f, 12), // Sewage / water plant
            new ZoneDef("COTTAGE",              new Vector3(12f, 0f, -16f),   36f, 0),  // Lake cottage
            new ZoneDef("CABIN",                new Vector3(-18f, 0f, 14f),   40f, 3),  // Woods cabin
            new ZoneDef("JOBS/Farm",            new Vector3(16f, 0f, -20f),   44f, 8),  // Farm road
        };

        private sealed class Roamer
        {
            public int Slot;
            public Vector3 OriginalHome;
            public Vector3 HomeCenter;
            public float WanderRadius;
            public CharacterModel Model;
            public GameObject HitboxObj;
            public CapsuleCollider Collider;
            public Rigidbody FallBody;
            public Vector3 Position;
            public Vector3 Target;
            public float Yaw;
            public float Hp;
            public float PauseTimer;
            public float PanicTimer;
            public Vector3 PanicDir;
            public bool Dead;
            public bool CorpseHidden;
            public float DeadElapsed;
            public float RespawnTimer;
            public uint Rng;
            public int DeathSeq;

            // 5% armed NPC state
            public bool IsArmed;
            public WeaponId ArmedWeapon;
            public bool GunDrawn;
            public bool RemoteGunDrawn;
            public Transform GunMount;
            public WeaponRig GunRig;
            public AudioSource GunAudio;
            public float DrawTimer;
            public float FireCooldown;
            public int BurstRemaining;
            public int MagAmmo;
            public float ReloadTimer;
            public float ReloadDuration;
            public float LostSightTimer;
            public int ShotSeq;
            public int LastRemoteShotSeq;

            // Butt-boost speed state (when pink vibrating prop is stuck in this NPC)
            public bool ButtBoosted;
            public bool ButtBoostTurbo;
        }

        private sealed class NpcTracerFx
        {
            public GameObject Go;
            public float Age;
            public float Life;
        }

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly Transform hostParent;
        private readonly List<Roamer> roamers = new List<Roamer>();
        private readonly List<int> availableLooks = new List<int>();
        private readonly List<NpcTracerFx> npcTracers = new List<NpcTracerFx>();
        private TallyReplication currentTallies;
        private GameObject container;
        private bool initializedForWorld;
        private double nextSpawnRetry;
        private int lastWantedCount = -1;
        private float ambientSpawnTimer = AmbientSpawnInterval;

        // Local player health & red hit-flash HUD when shot by an armed NPC
        private float localPlayerHp = PlayerMaxHp;
        private float timeSinceHit = 99f;
        private float damageFlash;
        private float alertBannerTimer;
        private float deathTriggerCooldown;
        private Texture2D redTex;
        private Texture2D darkTex;
        private GUIStyle alertStyle;
        private GUIStyle hpLabelStyle;

        public RoamingNpcSync(Logger log, NetworkManager manager, Transform hostParent)
        {
            this.log = log;
            this.manager = manager;
            this.hostParent = hostParent;
        }

        public void LateUpdate(double now, Transform localPlayer)
        {
            SyncTallies();

            float dt = Time.deltaTime;
            UpdateNpcTracers(dt);
            if (damageFlash > 0f) damageFlash = Mathf.MoveTowards(damageFlash, 0f, dt * 2.2f);
            if (alertBannerTimer > 0f) alertBannerTimer = Mathf.MoveTowards(alertBannerTimer, 0f, dt);
            if (deathTriggerCooldown > 0f) deathTriggerCooldown = Mathf.MoveTowards(deathTriggerCooldown, 0f, dt);

            if (localPlayer == null)
            {
                ClearAll();
                initializedForWorld = false;
                localPlayerHp = PlayerMaxHp;
                timeSinceHit = 99f;
                damageFlash = 0f;
                alertBannerTimer = 0f;
                ambientSpawnTimer = AmbientSpawnInterval;
                return;
            }

            // Reset player HP if MSC's death screen activated.
            bool playerDying = IsPlayerDying();
            if (playerDying)
            {
                localPlayerHp = PlayerMaxHp;
                damageFlash = 0f;
                alertBannerTimer = 0f;
            }
            else if (localPlayerHp < PlayerMaxHp)
            {
                timeSinceHit += dt;
                if (timeSinceHit >= PlayerRegenDelay)
                {
                    localPlayerHp = Mathf.Min(PlayerMaxHp, localPlayerHp + PlayerRegenRate * dt);
                }
            }

            bool enabled = ModRuntime.RoamingNpcsEnabled;
            int wantedCount = enabled ? Mathf.Clamp(ModRuntime.RoamingNpcCount, 0, Zones.Length) : 0;

            if (!enabled || wantedCount == 0)
            {
                if (roamers.Count > 0)
                {
                    ClearAll();
                }

                lastWantedCount = 0;
                return;
            }

            if ((!initializedForWorld || lastWantedCount != wantedCount) && now >= nextSpawnRetry)
            {
                nextSpawnRetry = now + 2.5;
                if (TryBuildRoamers(wantedCount))
                {
                    initializedForWorld = true;
                    lastWantedCount = wantedCount;
                    ambientSpawnTimer = AmbientSpawnInterval;
                }
            }

            if (dt <= 0f || roamers.Count == 0) return;

            Vector3 playerPos = localPlayer.position;
            Camera cam = Camera.main;
            Vector3 playerForward = cam != null ? cam.transform.forward : localPlayer.forward;
            int aliveNearby = 0;
            bool deadNearbySoon = false;

            for (int i = 0; i < roamers.Count; i++)
            {
                Roamer r = roamers[i];
                UpdateRoamer(r, dt, localPlayer, playerPos, playerForward, playerDying);

                float homeDistSqr = (r.HomeCenter - playerPos).sqrMagnitude;
                float posDistSqr = (r.Position - playerPos).sqrMagnitude;
                if (!r.Dead && posDistSqr <= NearbyCheckRadius * NearbyCheckRadius)
                {
                    aliveNearby++;
                }
                else if (r.Dead && (homeDistSqr <= (NearbyCheckRadius + 25f) * (NearbyCheckRadius + 25f)
                    || posDistSqr <= (NearbyCheckRadius + 25f) * (NearbyCheckRadius + 25f))
                    && r.RespawnTimer <= 20f)
                {
                    deadNearbySoon = true;
                }
            }

            // If the area around the player has zero alive roaming NPCs (e.g. player killed them all or drove
            // to a quiet stretch), bring a fresh NPC in naturally after ~1 minute so the world stays alive.
            if (aliveNearby > 0)
            {
                ambientSpawnTimer = UnityEngine.Random.Range(RespawnDelayMin, RespawnDelayMax);
            }
            else if (!playerDying)
            {
                ambientSpawnTimer -= dt;
                if (ambientSpawnTimer <= 0f)
                {
                    if (!deadNearbySoon)
                    {
                        TrySpawnAmbientNearPlayer(playerPos, playerForward);
                    }

                    ambientSpawnTimer = UnityEngine.Random.Range(RespawnDelayMin, RespawnDelayMax);
                }
            }
        }

        private bool TryBuildRoamers(int wantedCount)
        {
            availableLooks.Clear();
            for (int i = 0; i < Characters.All.Length; i++)
            {
                string foundPath;
                if (Characters.Find(Characters.All[i], out foundPath) != null)
                {
                    availableLooks.Add(i);
                }
            }

            if (availableLooks.Count == 0)
            {
                return false;
            }

            ClearAll();
            container = new GameObject("SummerSyncRoamingNpcs");
            if (hostParent != null)
            {
                container.transform.parent = hostParent;
            }

            int created = 0;
            for (int z = 0; z < Zones.Length && created < wantedCount; z++)
            {
                ZoneDef zone = Zones[z];
                Transform anchor = FindAnchor(zone.AnchorPath);
                if (anchor == null)
                {
                    continue;
                }

                Vector3 center = anchor.position + zone.Offset;
                Vector3 groundPos;
                if (!TrySnapGround(center, out groundPos))
                {
                    groundPos = anchor.position + new Vector3(zone.Offset.x * 0.35f, 0f, zone.Offset.z * 0.35f);
                    if (!TrySnapGround(groundPos, out groundPos))
                    {
                        continue;
                    }
                }

                int lookIdx = availableLooks.Contains(zone.PreferredLook)
                    ? zone.PreferredLook
                    : availableLooks[created % availableLooks.Count];

                CharacterModel model = CharacterModel.Build(
                    Characters.All[lookIdx],
                    container.transform,
                    "Roamer_" + z,
                    -1,
                    null);
                if (model == null)
                {
                    continue;
                }

                StripCarriedProps(model.Root);

                var hitObj = new GameObject("RoamerHitbox_" + z);
                hitObj.transform.parent = model.Root;
                hitObj.transform.localPosition = Vector3.zero;
                hitObj.transform.localRotation = Quaternion.identity;
                hitObj.layer = 0;

                CapsuleCollider col = hitObj.AddComponent<CapsuleCollider>();
                col.center = new Vector3(0f, 0.90f, 0f);
                col.radius = 0.34f;
                col.height = 1.76f;
                col.isTrigger = false;

                RoamingNpcHitbox hb = hitObj.AddComponent<RoamingNpcHitbox>();
                hb.SlotIndex = created;
                hb.Owner = this;

                uint seed = (uint)(0x55AA1234u + (z + 1) * 2654435761u);
                var r = new Roamer
                {
                    Slot = created,
                    OriginalHome = groundPos,
                    HomeCenter = groundPos,
                    WanderRadius = zone.WanderRadius,
                    Model = model,
                    HitboxObj = hitObj,
                    Collider = col,
                    Position = groundPos,
                    Target = groundPos,
                    Yaw = NextFloat(ref seed) * 360f,
                    Hp = 100f,
                    PauseTimer = 0.5f + NextFloat(ref seed) * 2.5f,
                    Rng = seed,
                };

                RollArmedStatus(r);
                PickNewWaypoint(r);
                model.Place(new PlayerPose(r.Position.x, r.Position.y, r.Position.z, r.Yaw, 0f, 1.65f), Vector3.zero, 0.02f, float.NaN, null);
                roamers.Add(r);
                created++;
            }

            if (created > 0)
            {
                log.Info(LogCategory.Player, "Roaming NPCs: spawned " + created + " native MSC NPC(s) spread across Perajarvi (respawn ~60s, 5% armed).");
                return true;
            }

            return false;
        }

        private void UpdateRoamer(Roamer r, float dt, Transform localPlayer, Vector3 playerPos, Vector3 playerForward, bool playerDying)
        {
            if (r.Model == null || !r.Model.IsAlive) return;

            if (r.Dead)
            {
                r.RespawnTimer -= dt;
                r.DeadElapsed += dt;

                if (!r.CorpseHidden && r.FallBody != null)
                {
                    r.Position = r.FallBody.position;
                }

                // Hide the fallen body cleanly after ~22 s while waiting for the ~60 s respawn timer.
                if (!r.CorpseHidden && r.DeadElapsed >= CorpseHideDelay)
                {
                    r.CorpseHidden = true;
                    if (r.FallBody != null)
                    {
                        UnityEngine.Object.Destroy(r.FallBody);
                        r.FallBody = null;
                    }

                    r.Model.Hide();
                }

                if (r.RespawnTimer <= 0f)
                {
                    RespawnRoamer(r, playerPos, playerForward);
                }

                return;
            }

            float distSqr = (r.Position - playerPos).sqrMagnitude;
            if (distSqr > MaxActiveDistance * MaxActiveDistance)
            {
                if (r.GunDrawn && !r.RemoteGunDrawn)
                {
                    DisarmRoamer(r, true);
                }

                return;
            }

            // If a peer triggered a remote armed gun display on this roamer, animate it until player gets close or peer stops.
            if (r.RemoteGunDrawn && !r.GunDrawn)
            {
                UpdateRemoteArmedVisual(r, dt, playerPos);
            }

            // Check whether this secretly-armed (5% chance) NPC pulls their gun out on the player!
            if (r.IsArmed && !r.GunDrawn && !playerDying && ModRuntime.GunsEnabled
                && distSqr <= ArmedDetectRange * ArmedDetectRange
                && HasLineOfSight(r.Position + Vector3.up * 1.50f, playerPos + Vector3.up * 1.25f, r.Model.Root, localPlayer))
            {
                DrawWeaponOnPlayer(r, playerPos, true);
            }

            // Active armed NPC combat AI!
            if (r.GunDrawn)
            {
                UpdateArmedCombat(r, dt, localPlayer, playerPos, playerDying);
                return;
            }

            float moveSpeed = r.ButtBoosted ? (r.ButtBoostTurbo ? 11.5f : 7.8f) : 1.28f;
            if (r.ButtBoosted)
            {
                r.PauseTimer = 0f;
            }

            if (r.PanicTimer > 0f && !r.ButtBoosted)
            {
                r.PanicTimer -= dt;
                moveSpeed = 3.35f;
                r.PauseTimer = 0f;
                Vector3 fleeStep = r.PanicDir * (moveSpeed * dt);
                TryAdvance(r, r.Position + fleeStep, dt, moveSpeed);
                return;
            }

            if (r.PauseTimer > 0f)
            {
                r.PauseTimer -= dt;
                r.Model.Place(new PlayerPose(r.Position.x, r.Position.y, r.Position.z, r.Yaw, 0f, 1.65f), Vector3.zero, dt, float.NaN, null);
                return;
            }

            Vector3 toTarget = r.Target - r.Position;
            toTarget.y = 0f;
            float dist = toTarget.magnitude;
            if (dist < 1.3f)
            {
                r.PauseTimer = 1.5f + NextFloat(ref r.Rng) * 4.5f;
                PickNewWaypoint(r);
                r.Model.Place(new PlayerPose(r.Position.x, r.Position.y, r.Position.z, r.Yaw, 0f, 1.65f), Vector3.zero, dt, float.NaN, null);
                return;
            }

            Vector3 dir = toTarget / dist;
            float targetYaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
            r.Yaw = Mathf.MoveTowardsAngle(r.Yaw, targetYaw, dt * (r.ButtBoosted ? 360f : 145f));

            Vector3 forward = new Vector3(Mathf.Sin(r.Yaw * Mathf.Deg2Rad), 0f, Mathf.Cos(r.Yaw * Mathf.Deg2Rad));
            if (!TryAdvance(r, r.Position + forward * (moveSpeed * dt), dt, moveSpeed))
            {
                PickNewWaypoint(r);
                r.PauseTimer = r.ButtBoosted ? 0f : 0.6f;
            }
        }

        public bool TryFindNearestAliveRoamer(Vector3 origin, Vector3 lookDir, float maxDist, out int foundSlot)
        {
            foundSlot = -1;
            float bestDistSqr = maxDist * maxDist;
            Vector3 dirNorm = lookDir.sqrMagnitude > 0.0001f ? lookDir.normalized : Vector3.forward;

            for (int i = 0; i < roamers.Count; i++)
            {
                Roamer r = roamers[i];
                if (r.Dead || r.Model == null || !r.Model.IsAlive) continue;

                Vector3 center = r.Position + Vector3.up * 0.95f;
                Vector3 to = center - origin;
                float d2 = to.sqrMagnitude;
                if (d2 > bestDistSqr || d2 < 0.01f) continue;
                if (Vector3.Dot(to.normalized, dirNorm) < 0.25f) continue;

                bestDistSqr = d2;
                foundSlot = r.Slot;
            }

            return foundSlot >= 0;
        }

        public bool TryGetRoamerButtPose(int slot, out Vector3 basePos, out Quaternion rot)
        {
            basePos = Vector3.zero;
            rot = Quaternion.identity;
            if (slot < 0 || slot >= roamers.Count) return false;
            Roamer r = roamers[slot];
            if (r.Dead || r.Model == null || !r.Model.IsAlive) return false;

            Vector3 fwd = new Vector3(Mathf.Sin(r.Yaw * Mathf.Deg2Rad), 0f, Mathf.Cos(r.Yaw * Mathf.Deg2Rad));
            Vector3 intoDir = (fwd + Vector3.up * 0.25f).normalized;
            Vector3 pelvis = r.Position + Vector3.up * 0.88f;
            basePos = pelvis - intoDir * 0.15f;
            rot = Quaternion.FromToRotation(Vector3.up, intoDir);
            return true;
        }

        public void SetRoamerButtBoost(int slot, bool active, bool turbo)
        {
            if (slot < 0 || slot >= roamers.Count) return;
            Roamer r = roamers[slot];
            r.ButtBoosted = active;
            r.ButtBoostTurbo = turbo;
            if (active && !r.Dead)
            {
                r.PauseTimer = 0f;
            }
        }

        private void DrawWeaponOnPlayer(Roamer r, Vector3 playerPos, bool publish)
        {
            if (r.Dead || r.GunDrawn || r.ArmedWeapon == WeaponId.None) return;

            r.GunDrawn = true;
            r.RemoteGunDrawn = false;
            r.PanicTimer = 0f;
            r.PauseTimer = 0f;
            r.DrawTimer = DrawWarningDuration;
            r.FireCooldown = 0.15f;
            r.LostSightTimer = 0f;
            r.ReloadTimer = 0f;
            r.ReloadDuration = 0f;
            r.MagAmmo = NpcMagCapacity(r.ArmedWeapon);
            r.BurstRemaining = r.ArmedWeapon == WeaponId.Smg ? 3 : 1;

            EnsureNpcGunRig(r, r.ArmedWeapon);

            Vector3 toPlayer = (playerPos + Vector3.up * 1.25f) - (r.Position + Vector3.up * 1.54f);
            if (toPlayer.sqrMagnitude > 0.01f)
            {
                r.Yaw = Mathf.Atan2(toPlayer.x, toPlayer.z) * Mathf.Rad2Deg;
            }

            // Audible weapon rack/draw sound + brief on-screen warning when an NPC pulls a gun!
            if (r.GunAudio != null)
            {
                r.GunAudio.pitch = UnityEngine.Random.Range(0.95f, 1.05f);
                r.GunAudio.PlayOneShot(WeaponAudio.ReloadFor(r.ArmedWeapon), 0.78f);
            }

            alertBannerTimer = 2.6f;
            log.Info(LogCategory.Player, "Roaming NPC #" + r.Slot + " pulled a " + r.ArmedWeapon + " on the player!");

            if (publish)
            {
                PublishRoamerState(r);
            }
        }

        private void EnsureNpcGunRig(Roamer r, WeaponId weapon)
        {
            if (r.GunMount == null)
            {
                var mountGo = new GameObject("RoamerGunMount_" + r.Slot);
                if (container != null)
                {
                    mountGo.transform.parent = container.transform;
                }

                r.GunMount = mountGo.transform;
                AudioSource src = mountGo.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.loop = false;
                src.spatialBlend = 1f;
                src.dopplerLevel = 0f;
                src.rolloffMode = AudioRolloffMode.Linear;
                src.minDistance = 4f;
                src.maxDistance = 120f;
                r.GunAudio = src;
            }

            if (r.GunRig == null || !r.GunRig.IsAlive)
            {
                r.GunRig = new WeaponRig(r.GunMount, "NpcWeapon_" + r.Slot, false);
            }

            r.GunRig.SetWeapon(weapon);
        }

        private void DisarmRoamer(Roamer r, bool publish)
        {
            bool wasDrawn = r.GunDrawn || r.RemoteGunDrawn;
            r.GunDrawn = false;
            r.RemoteGunDrawn = false;
            r.DrawTimer = 0f;
            r.ReloadTimer = 0f;
            r.ReloadDuration = 0f;

            if (r.GunRig != null)
            {
                r.GunRig.Destroy();
                r.GunRig = null;
            }

            if (r.GunMount != null)
            {
                UnityEngine.Object.Destroy(r.GunMount.gameObject);
                r.GunMount = null;
                r.GunAudio = null;
            }

            if (publish && wasDrawn)
            {
                PublishRoamerState(r);
            }
        }

        private void UpdateArmedCombat(Roamer r, float dt, Transform localPlayer, Vector3 playerPos, bool playerDying)
        {
            if (playerDying || !ModRuntime.GunsEnabled)
            {
                DisarmRoamer(r, true);
                return;
            }

            Vector3 eyePos = r.Position + Vector3.up * 1.54f;
            Vector3 targetPos = playerPos + Vector3.up * 1.22f;
            Vector3 toPlayer = targetPos - eyePos;
            float dist = toPlayer.magnitude;

            if (dist > ArmedDisengageRange)
            {
                DisarmRoamer(r, true);
                return;
            }

            bool hasLos = HasLineOfSight(eyePos, targetPos, r.Model.Root, localPlayer);
            if (hasLos)
            {
                r.LostSightTimer = 0f;
            }
            else
            {
                r.LostSightTimer += dt;
                if (r.LostSightTimer >= 10f)
                {
                    DisarmRoamer(r, true);
                    return;
                }
            }

            Vector3 aimDir = dist > 0.05f ? (toPlayer / dist) : Vector3.forward;
            float targetYaw = Mathf.Atan2(aimDir.x, aimDir.z) * Mathf.Rad2Deg;
            r.Yaw = Mathf.MoveTowardsAngle(r.Yaw, targetYaw, dt * 340f);
            float aimPitch = Mathf.Asin(Mathf.Clamp(aimDir.y, -0.8f, 0.8f)) * Mathf.Rad2Deg;

            // Advance cautiously if far away; hold ground at medium engagement range.
            bool moved = false;
            if (dist > 17f)
            {
                Vector3 stepDir = new Vector3(aimDir.x, 0f, aimDir.z).normalized;
                moved = TryAdvance(r, r.Position + stepDir * (1.85f * dt), dt, 1.85f);
            }
            else if (dist < 4.5f)
            {
                Vector3 backDir = -new Vector3(aimDir.x, 0f, aimDir.z).normalized;
                moved = TryAdvance(r, r.Position + backDir * (1.15f * dt), dt, 1.15f);
            }

            if (!moved)
            {
                r.Model.Place(new PlayerPose(r.Position.x, r.Position.y, r.Position.z, r.Yaw, aimPitch, 1.65f), Vector3.zero, dt, float.NaN, null);
            }

            // Align the 3D WeaponRig right at chest/shoulder height aimed directly at the player.
            if (r.GunMount != null)
            {
                r.GunMount.position = r.Position + Vector3.up * 1.54f;
                r.GunMount.rotation = Quaternion.LookRotation(aimDir);
            }

            WeaponSpec spec = WeaponCatalog.Get(r.ArmedWeapon);
            bool reloading = r.ReloadTimer > 0f;
            float reloadProgress = 0f;

            if (reloading)
            {
                r.ReloadTimer -= dt;
                if (r.ReloadTimer <= 0f)
                {
                    r.ReloadTimer = 0f;
                    r.MagAmmo = NpcMagCapacity(r.ArmedWeapon);
                    reloading = false;
                }
                else if (r.ReloadDuration > 0.01f)
                {
                    reloadProgress = 1f - Mathf.Clamp01(r.ReloadTimer / r.ReloadDuration);
                }
            }

            if (r.GunRig != null && spec != null)
            {
                r.GunRig.UpdateAnimation(dt, spec, false, reloading, reloadProgress, r.MagAmmo, moved ? 1.8f : 0f, 0f, 0f, r.GunAudio);
            }

            if (r.DrawTimer > 0f)
            {
                r.DrawTimer -= dt;
                return;
            }

            if (reloading || !hasLos || spec == null)
            {
                return;
            }

            if (r.FireCooldown > 0f)
            {
                r.FireCooldown -= dt;
                return;
            }

            if (r.MagAmmo <= 0)
            {
                r.ReloadDuration = spec.ReloadDuration;
                r.ReloadTimer = spec.ReloadDuration;
                return;
            }

            FireNpcWeapon(r, spec, aimDir, localPlayer, playerPos);
        }

        private void FireNpcWeapon(Roamer r, WeaponSpec spec, Vector3 aimDir, Transform localPlayer, Vector3 playerPos)
        {
            r.MagAmmo--;
            r.ShotSeq++;

            if (r.GunRig != null)
            {
                r.GunRig.TriggerShot(spec);
            }

            if (r.GunAudio != null)
            {
                r.GunAudio.pitch = UnityEngine.Random.Range(0.94f, 1.06f);
                r.GunAudio.PlayOneShot(WeaponAudio.ShotFor(spec.Id), 0.90f);
            }

            Vector3 muzzle = r.GunRig != null ? r.GunRig.MuzzleWorldPosition : (r.Position + Vector3.up * 1.42f + aimDir * 0.45f);
            if (WeaponDestruction.Active != null)
            {
                WeaponDestruction.Active.SpawnMuzzleSmoke(muzzle, aimDir, false);
            }

            int pellets = spec.Id == WeaponId.Shotgun ? 5 : 1;
            float spread = NpcSpreadDegrees(spec.Id);
            Vector3 playerChest = playerPos + Vector3.up * 1.18f;
            bool playerInVehicle = localPlayer.parent != null
                && localPlayer.parent.name.IndexOf("Pivot", StringComparison.OrdinalIgnoreCase) >= 0;

            for (int i = 0; i < pellets; i++)
            {
                Vector3 shotDir = ApplySpread(aimDir, spread);
                Vector3 end = muzzle + shotDir * 85f;
                float obstacleDist = 85f;
                bool hitPlayerCollider = false;
                RaycastHit bestHit = default(RaycastHit);
                bool hasWorldHit = false;

                RaycastHit[] hits = Physics.RaycastAll(muzzle, shotDir, 85f);
                for (int h = 0; h < hits.Length; h++)
                {
                    Collider c = hits[h].collider;
                    if (c == null || c.isTrigger) continue;
                    if (c.transform.IsChildOf(r.Model.Root)) continue;

                    if (hits[h].distance < obstacleDist)
                    {
                        obstacleDist = hits[h].distance;
                        end = hits[h].point;
                        if (c.transform == localPlayer || c.transform.IsChildOf(localPlayer))
                        {
                            hitPlayerCollider = true;
                            hasWorldHit = false;
                        }
                        else
                        {
                            hitPlayerCollider = false;
                            hasWorldHit = true;
                            bestHit = hits[h];
                        }
                    }
                }

                // Also check ray proximity to player's body cylinder in case player's FPS collider is thin/skipped.
                bool grazedPlayer = false;
                if (!hitPlayerCollider)
                {
                    Vector3 toChest = playerChest - muzzle;
                    float along = Vector3.Dot(toChest, shotDir);
                    if (along > 0.5f && along < obstacleDist + 0.35f)
                    {
                        Vector3 closest = muzzle + shotDir * along;
                        float lateralSqr = (playerChest - closest).sqrMagnitude;
                        if (lateralSqr <= 0.42f * 0.42f)
                        {
                            grazedPlayer = true;
                            end = closest;
                        }
                    }
                }

                if (hitPlayerCollider || grazedPlayer)
                {
                    float dmg = NpcBulletDamage(spec.Id) * (playerInVehicle ? 0.50f : 1.0f);
                    ApplyDamageToLocalPlayer(dmg, shotDir);
                }
                else if (hasWorldHit && WeaponDestruction.Active != null)
                {
                    WeaponDestruction.Active.HandleBulletImpact(bestHit, shotDir, 0f, spec.HitImpulse * 0.35f, 0.052f, false);
                }

                SpawnNpcTracer(muzzle, end, spec.RedShell);
            }

            // Human-paced cadence so gunfights feel intense and fair rather than instant one-frame melts.
            if (spec.Id == WeaponId.Smg)
            {
                r.BurstRemaining--;
                if (r.BurstRemaining <= 0)
                {
                    r.BurstRemaining = UnityEngine.Random.Range(2, 5);
                    r.FireCooldown = UnityEngine.Random.Range(0.55f, 0.85f);
                }
                else
                {
                    r.FireCooldown = 0.16f;
                }
            }
            else
            {
                r.FireCooldown = NpcFireInterval(spec.Id) * UnityEngine.Random.Range(0.85f, 1.25f);
            }

            PublishRoamerState(r);
        }

        private void UpdateRemoteArmedVisual(Roamer r, float dt, Vector3 playerPos)
        {
            if (r.GunMount == null || r.GunRig == null) return;
            Vector3 aim = (playerPos + Vector3.up * 1.25f) - (r.Position + Vector3.up * 1.54f);
            if (aim.sqrMagnitude < 0.01f) aim = Vector3.forward;
            r.GunMount.position = r.Position + Vector3.up * 1.54f;
            r.GunMount.rotation = Quaternion.LookRotation(aim.normalized);
            WeaponSpec spec = WeaponCatalog.Get(r.ArmedWeapon);
            if (spec != null)
            {
                r.GunRig.UpdateAnimation(dt, spec, false, false, 0f, 1, 0f, 0f, 0f, r.GunAudio);
            }
        }

        private void ApplyDamageToLocalPlayer(float damage, Vector3 shotDir)
        {
            if (IsPlayerDying()) return;

            localPlayerHp = Mathf.Max(0f, localPlayerHp - damage);
            timeSinceHit = 0f;
            damageFlash = Mathf.Clamp01(damageFlash + 0.65f);

            if (WeaponDestruction.Active != null)
            {
                WeaponDestruction.Active.AddCameraShake(0.32f);
            }

            if (localPlayerHp <= 0f && deathTriggerCooldown <= 0f)
            {
                deathTriggerCooldown = 6.0f;
                localPlayerHp = PlayerMaxHp;
                TriggerMscPlayerDeath(shotDir);
            }
        }

        private void TriggerMscPlayerDeath(Vector3 shotDir)
        {
            try
            {
                GameObject systems = GameObject.Find("/Systems");
                Transform death = systems == null ? null : systems.transform.Find("Death");
                if (death == null || death.gameObject.activeSelf)
                {
                    return;
                }

                PlayMakerFSM fsm = DoorSync.FindMachine(death, "Activate Dead Body");
                if (fsm != null)
                {
                    fsm.InitializeFSM();
                    FsmBool bloodyCause = fsm.FsmVariables.FindFsmBool("DrunkAxe");
                    if (bloodyCause != null)
                    {
                        bloodyCause.Value = true;
                    }
                }

                death.gameObject.SetActive(true);
                log.Info(LogCategory.Player, "Local player was shot down by an armed roaming NPC (dir=" + shotDir + ").");
            }
            catch (Exception ex)
            {
                log.Warning(LogCategory.Player, "Failed to trigger MSC death from armed NPC: " + ex.Message);
            }
        }

        private static bool IsPlayerDying()
        {
            GameObject systems = GameObject.Find("/Systems");
            Transform death = systems == null ? null : systems.transform.Find("Death");
            return death != null && death.gameObject.activeSelf;
        }

        private bool TryAdvance(Roamer r, Vector3 nextFlat, float dt, float speed)
        {
            Vector3 moveDir = nextFlat - r.Position;
            moveDir.y = 0f;
            float stepLen = moveDir.magnitude;
            if (stepLen > 0.001f)
            {
                RaycastHit obstacle;
                if (Physics.Raycast(r.Position + Vector3.up * 0.95f, moveDir / stepLen, out obstacle, stepLen + 0.65f))
                {
                    if (!obstacle.collider.isTrigger && !obstacle.transform.IsChildOf(r.Model.Root))
                    {
                        return false;
                    }
                }
            }

            Vector3 snapped;
            if (!TrySnapGround(nextFlat, out snapped) || snapped.y < WaterLevelY)
            {
                return false;
            }

            if (Mathf.Abs(snapped.y - r.Position.y) > 1.25f)
            {
                return false;
            }

            r.Position = snapped;
            r.Model.Place(new PlayerPose(r.Position.x, r.Position.y, r.Position.z, r.Yaw, 0f, 1.65f), Vector3.zero, dt, float.NaN, null);
            return true;
        }

        public void DamageNpc(int slot, Vector3 hitPoint, Vector3 direction, float damage, float impulse)
        {
            if (slot < 0 || slot >= roamers.Count) return;
            Roamer r = roamers[slot];
            if (r.Dead || r.Model == null || !r.Model.IsAlive) return;

            bool headshot = hitPoint.y > r.Position.y + 1.38f;
            float totalDamage = headshot ? damage * 2.5f : damage;
            r.Hp -= totalDamage;

            Vector3 away = direction;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
            away.Normalize();

            if (r.Hp <= 0f)
            {
                KillRoamer(r, away * Mathf.Clamp(impulse * 0.045f, 3.5f, 18f) + Vector3.up * 2.2f, true);
            }
            else if (r.IsArmed && ModRuntime.GunsEnabled)
            {
                // Armed (5%) NPC whips out their weapon immediately and returns fire instead of fleeing!
                if (!r.GunDrawn)
                {
                    Vector3 shooterPos = hitPoint - direction * 12f;
                    DrawWeaponOnPlayer(r, shooterPos, true);
                    r.DrawTimer = 0.40f;
                }
            }
            else
            {
                r.PanicTimer = 7.5f;
                r.PanicDir = away;
                r.Yaw = Mathf.Atan2(away.x, away.z) * Mathf.Rad2Deg;
            }
        }

        public void BlastNpc(int slot, Vector3 center, float radius, float force)
        {
            if (slot < 0 || slot >= roamers.Count) return;
            Roamer r = roamers[slot];
            if (r.Model == null || !r.Model.IsAlive) return;

            Vector3 diff = (r.Position + Vector3.up * 0.9f) - center;
            float dist = diff.magnitude;
            if (dist > radius) return;

            float falloff = Mathf.Clamp01(1f - (dist / radius));
            Vector3 launchDir = (dist > 0.05f ? (diff / dist) : Vector3.up);
            Vector3 vel = launchDir * (12f + 16f * falloff) + Vector3.up * (6f + 8f * falloff);

            if (!r.Dead)
            {
                KillRoamer(r, vel, true);
            }
            else if (r.FallBody != null)
            {
                r.FallBody.AddExplosionForce(force * 0.2f, center, radius, 1.8f, ForceMode.Impulse);
            }
        }

        private static void StripCarriedProps(Transform root)
        {
            string[] propKeywords =
            {
                "bag", "bottle", "beer", "booze", "milk", "kilju", "sausage", "grocery", "grocer",
                "shopping", "itemx", "clone", "box", "case", "crate", "bucket", "cig", "smoke",
                "coffee", "cup", "can", "bread", "pizza", "chips", "juice", "yeast", "sugar",
                "cane", "stick", "flashlight", "wallet", "watch", "prop",
            };

            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = all.Length - 1; i >= 0; i--)
            {
                Transform t = all[i];
                if (t == null || t == root) continue;
                string lower = t.name.ToLowerInvariant();
                if (lower == "char" || lower == "skeleton" || lower == "bodymesh" || lower.Contains("spine")
                    || lower.Contains("pelvis") || lower.Contains("head") || lower.Contains("neck")
                    || lower.Contains("arm") || lower.Contains("hand") || lower.Contains("leg")
                    || lower.Contains("foot") || lower.Contains("thigh") || lower.Contains("calf")
                    || lower.Contains("shoulder") || lower.Contains("collar") || lower.Contains("finger"))
                {
                    continue;
                }

                for (int k = 0; k < propKeywords.Length; k++)
                {
                    if (lower.Contains(propKeywords[k]))
                    {
                        UnityEngine.Object.Destroy(t.gameObject);
                        break;
                    }
                }
            }
        }

        private void KillRoamer(Roamer r, Vector3 launchVelocity, bool publish)
        {
            DisarmRoamer(r, false);

            r.Dead = true;
            r.ButtBoosted = false;
            r.ButtBoostTurbo = false;
            r.CorpseHidden = false;
            r.DeadElapsed = 0f;
            r.Hp = 0f;
            r.RespawnTimer = UnityEngine.Random.Range(RespawnDelayMin, RespawnDelayMax);
            r.DeathSeq++;

            AudioClip deathClip = WeaponAudio.NpcDeath;
            if (deathClip != null)
            {
                AudioSource.PlayClipAtPoint(deathClip, r.Position + Vector3.up * 1.3f, 1.0f);
            }

            // Freeze walking animations and add a real Rigidbody so the NPC physically tumbles & collapses!
            Animation[] anims = r.Model.Root.GetComponentsInChildren<Animation>(true);
            for (int i = 0; i < anims.Length; i++)
            {
                anims[i].Stop();
            }

            if (r.FallBody == null)
            {
                r.FallBody = r.Model.Root.gameObject.AddComponent<Rigidbody>();
                r.FallBody.mass = 75f;
                r.FallBody.drag = 0.4f;
                r.FallBody.angularDrag = 0.8f;
            }

            r.FallBody.isKinematic = false;
            r.FallBody.useGravity = true;
            r.FallBody.velocity = launchVelocity;
            r.FallBody.angularVelocity = new Vector3(
                UnityEngine.Random.Range(-6f, 6f),
                UnityEngine.Random.Range(-4f, 4f),
                UnityEngine.Random.Range(-6f, 6f));

            if (publish)
            {
                PublishRoamerState(r);
            }
        }

        private void RespawnRoamer(Roamer r, Vector3 playerPos, Vector3 playerForward)
        {
            DisarmRoamer(r, false);

            if (r.FallBody != null)
            {
                UnityEngine.Object.Destroy(r.FallBody);
                r.FallBody = null;
            }

            // Hide resets CharacterModel's cached animation/pose state so walking clips restart smoothly!
            r.Model.Hide();

            r.Dead = false;
            r.CorpseHidden = false;
            r.DeadElapsed = 0f;
            r.Hp = 100f;
            r.PanicTimer = 0f;
            r.PauseTimer = 0.6f;
            if (r.Collider != null) r.Collider.enabled = true;

            RollArmedStatus(r);

            Vector3 spawnPos;
            bool playerNearHome = (r.HomeCenter - playerPos).sqrMagnitude <= 160f * 160f;
            if (playerNearHome && TryPickSpawnAroundPlayer(playerPos, playerForward, r.Slot, 30f, 58f, out spawnPos))
            {
                r.Position = spawnPos;
            }
            else
            {
                r.HomeCenter = r.OriginalHome;
                Vector3 candidate = r.HomeCenter + new Vector3(
                    UnityEngine.Random.Range(-14f, 14f),
                    0f,
                    UnityEngine.Random.Range(-14f, 14f));
                Vector3 snapped;
                r.Position = (TrySnapGround(candidate, out snapped) && snapped.y >= WaterLevelY)
                    ? snapped
                    : r.HomeCenter;
            }

            r.Yaw = UnityEngine.Random.Range(0f, 360f);
            r.Model.Root.position = r.Position;
            r.Model.Root.rotation = Quaternion.Euler(0f, r.Yaw, 0f);
            PickNewWaypoint(r);
            r.Model.Place(new PlayerPose(r.Position.x, r.Position.y, r.Position.z, r.Yaw, 0f, 1.65f), Vector3.zero, 0.02f, float.NaN, null);

            PublishRoamerState(r);
        }

        private void TrySpawnAmbientNearPlayer(Vector3 playerPos, Vector3 playerForward)
        {
            // Pick the farthest distant idle roamer (> 220 m away, alive, not in combat) and bring them
            // smoothly into the player's neighborhood so the world never goes empty after kills.
            Roamer best = null;
            float bestDistSqr = 220f * 220f;
            for (int i = 0; i < roamers.Count; i++)
            {
                Roamer r = roamers[i];
                if (r.Dead || r.GunDrawn || r.RemoteGunDrawn || r.Model == null || !r.Model.IsAlive) continue;
                float d2 = (r.Position - playerPos).sqrMagnitude;
                if (d2 > bestDistSqr)
                {
                    bestDistSqr = d2;
                    best = r;
                }
            }

            if (best == null) return;

            Vector3 spawnPos;
            if (!TryPickSpawnAroundPlayer(playerPos, playerForward, best.Slot, 36f, 64f, out spawnPos))
            {
                return;
            }

            DisarmRoamer(best, false);
            best.Model.Hide();
            best.HomeCenter = spawnPos;
            best.Position = spawnPos;
            best.Hp = 100f;
            best.PanicTimer = 0f;
            best.PauseTimer = 0.4f;
            best.Yaw = Mathf.Atan2(playerPos.x - spawnPos.x, playerPos.z - spawnPos.z) * Mathf.Rad2Deg
                + UnityEngine.Random.Range(-40f, 40f);
            RollArmedStatus(best);
            PickNewWaypoint(best);
            best.Model.Root.position = best.Position;
            best.Model.Root.rotation = Quaternion.Euler(0f, best.Yaw, 0f);
            best.Model.Place(new PlayerPose(best.Position.x, best.Position.y, best.Position.z, best.Yaw, 0f, 1.65f), Vector3.zero, 0.02f, float.NaN, null);
        }

        private bool TryPickSpawnAroundPlayer(Vector3 playerPos, Vector3 playerForward, int ignoreSlot, float minDist, float maxDist, out Vector3 result)
        {
            result = playerPos;
            Vector3 flatFwd = new Vector3(playerForward.x, 0f, playerForward.z);
            if (flatFwd.sqrMagnitude > 0.001f) flatFwd.Normalize();
            else flatFwd = Vector3.forward;

            // Try spots outside the player's direct forward view cone first so NPCs don't pop right in front of them.
            for (int pass = 0; pass < 2; pass++)
            {
                for (int attempt = 0; attempt < 14; attempt++)
                {
                    float angle = UnityEngine.Random.Range(0f, 6.283185f);
                    float dist = UnityEngine.Random.Range(minDist, maxDist);
                    Vector3 dir = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));

                    if (pass == 0 && Vector3.Dot(dir, flatFwd) > 0.45f)
                    {
                        continue;
                    }

                    Vector3 probe = playerPos + dir * dist;
                    Vector3 snapped;
                    if (!TrySnapGround(probe, out snapped) || snapped.y < WaterLevelY)
                    {
                        continue;
                    }

                    if (Mathf.Abs(snapped.y - playerPos.y) > 7.5f)
                    {
                        continue;
                    }

                    // Keep NPCs sparse: never spawn right on top of another alive roamer.
                    bool tooClose = false;
                    for (int i = 0; i < roamers.Count; i++)
                    {
                        Roamer other = roamers[i];
                        if (other.Slot == ignoreSlot || other.Dead) continue;
                        if ((other.Position - snapped).sqrMagnitude < 20f * 20f)
                        {
                            tooClose = true;
                            break;
                        }
                    }

                    if (tooClose) continue;

                    result = snapped;
                    return true;
                }
            }

            return false;
        }

        private static void RollArmedStatus(Roamer r)
        {
            r.IsArmed = UnityEngine.Random.value < ArmedChance;
            if (!r.IsArmed)
            {
                r.ArmedWeapon = WeaponId.None;
                return;
            }

            float pick = UnityEngine.Random.value;
            if (pick < 0.55f) r.ArmedWeapon = WeaponId.Pistol;
            else if (pick < 0.80f) r.ArmedWeapon = WeaponId.Smg;
            else if (pick < 0.95f) r.ArmedWeapon = WeaponId.Shotgun;
            else r.ArmedWeapon = WeaponId.Rifle;
        }

        private static int NpcMagCapacity(WeaponId id)
        {
            switch (id)
            {
                case WeaponId.Pistol: return 8;
                case WeaponId.Smg: return 15;
                case WeaponId.Shotgun: return 4;
                case WeaponId.Rifle: return 10;
                default: return 8;
            }
        }

        private static float NpcSpreadDegrees(WeaponId id)
        {
            switch (id)
            {
                case WeaponId.Pistol: return 3.8f;
                case WeaponId.Smg: return 5.4f;
                case WeaponId.Shotgun: return 5.8f;
                case WeaponId.Rifle: return 3.6f;
                default: return 4.2f;
            }
        }

        private static float NpcFireInterval(WeaponId id)
        {
            switch (id)
            {
                case WeaponId.Pistol: return 0.58f;
                case WeaponId.Shotgun: return 1.20f;
                case WeaponId.Rifle: return 0.45f;
                default: return 0.55f;
            }
        }

        private static float NpcBulletDamage(WeaponId id)
        {
            switch (id)
            {
                case WeaponId.Pistol: return 20f;
                case WeaponId.Smg: return 13f;
                case WeaponId.Shotgun: return 9f;
                case WeaponId.Rifle: return 24f;
                default: return 18f;
            }
        }

        private static Vector3 ApplySpread(Vector3 forward, float spreadDegrees)
        {
            float yaw = UnityEngine.Random.Range(-spreadDegrees, spreadDegrees);
            float pitch = UnityEngine.Random.Range(-spreadDegrees, spreadDegrees);
            return (Quaternion.Euler(pitch, yaw, 0f) * forward).normalized;
        }

        private static bool HasLineOfSight(Vector3 from, Vector3 to, Transform ignoreSelf, Transform targetRoot)
        {
            Vector3 diff = to - from;
            float dist = diff.magnitude;
            if (dist < 0.25f) return true;

            RaycastHit[] hits = Physics.RaycastAll(from, diff / dist, dist - 0.15f);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider c = hits[i].collider;
                if (c == null || c.isTrigger) continue;
                if (ignoreSelf != null && c.transform.IsChildOf(ignoreSelf)) continue;
                if (targetRoot != null && (c.transform == targetRoot || c.transform.IsChildOf(targetRoot))) continue;
                return false;
            }

            return true;
        }

        private void SpawnNpcTracer(Vector3 start, Vector3 end, bool shotgunPellet)
        {
            Vector3 diff = end - start;
            float dist = diff.magnitude;
            if (dist < 0.25f) return;

            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "SSNpcTracer";
            Collider col = go.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.Destroy(col);

            float len = Mathf.Min(dist, shotgunPellet ? 4.2f : 9.5f);
            go.transform.position = start + diff.normalized * (len * 0.5f + 0.15f);
            go.transform.rotation = Quaternion.LookRotation(diff.normalized);
            go.transform.localScale = new Vector3(0.006f, 0.006f, len);

            Shader addSh = Shader.Find("Particles/Additive") ?? MeshBundle.UnlitShader;
            var mat = new Material(addSh);
            string cp = mat.HasProperty("_TintColor") ? "_TintColor" : "_Color";
            mat.SetColor(cp, new Color(1.0f, 0.72f, 0.28f, 0.80f));
            Renderer rend = go.GetComponent<Renderer>();
            rend.material = mat;
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            npcTracers.Add(new NpcTracerFx { Go = go, Age = 0f, Life = 0.055f });
        }

        private void UpdateNpcTracers(float dt)
        {
            for (int i = npcTracers.Count - 1; i >= 0; i--)
            {
                NpcTracerFx t = npcTracers[i];
                t.Age += dt;
                if (t.Go == null || t.Age >= t.Life)
                {
                    if (t.Go != null) UnityEngine.Object.Destroy(t.Go);
                    npcTracers.RemoveAt(i);
                }
            }
        }

        public void OnGUI()
        {
            if (damageFlash <= 0.005f && alertBannerTimer <= 0f && localPlayerHp >= PlayerMaxHp - 0.5f)
            {
                return;
            }

            EnsureHudAssets();

            // Red hit flash edge overlay when shot by an armed NPC.
            if (damageFlash > 0.005f)
            {
                Color prev = GUI.color;
                float a = Mathf.Clamp01(damageFlash) * 0.42f;
                GUI.color = new Color(0.88f, 0.06f, 0.04f, a);
                GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), redTex);
                GUI.color = prev;
            }

            // Brief alert when an armed NPC whips a gun out on you.
            if (alertBannerTimer > 0f)
            {
                float w = 260f;
                float h = 28f;
                var rect = new Rect((Screen.width - w) * 0.5f, 84f, w, h);
                GUI.DrawTexture(rect, darkTex);
                GUI.Label(rect, "WATCH OUT! ARMED NPC!", alertStyle);
            }

            // Subtle health bar only while wounded (< 100 HP) from gunfire.
            if (localPlayerHp < PlayerMaxHp - 0.5f)
            {
                float w = 176f;
                float h = 22f;
                float x = (Screen.width - w) * 0.5f;
                float y = Screen.height - 62f;
                GUI.DrawTexture(new Rect(x, y, w, h), darkTex);
                float fill = Mathf.Clamp01(localPlayerHp / PlayerMaxHp);
                Color prev = GUI.color;
                GUI.color = new Color(0.86f, 0.16f, 0.12f, 0.90f);
                GUI.DrawTexture(new Rect(x + 3f, y + 3f, (w - 6f) * fill, h - 6f), redTex);
                GUI.color = prev;
                GUI.Label(
                    new Rect(x, y, w, h),
                    "HP " + Mathf.CeilToInt(localPlayerHp).ToString(CultureInfo.InvariantCulture) + " / 100",
                    hpLabelStyle);
            }
        }

        private void EnsureHudAssets()
        {
            if (redTex == null)
            {
                redTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                redTex.SetPixel(0, 0, Color.white);
                redTex.Apply();

                darkTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                darkTex.SetPixel(0, 0, new Color(0.06f, 0.06f, 0.07f, 0.80f));
                darkTex.Apply();
            }

            if (alertStyle == null)
            {
                alertStyle = new GUIStyle(GUI.skin.label);
                alertStyle.fontSize = 13;
                alertStyle.fontStyle = FontStyle.Bold;
                alertStyle.alignment = TextAnchor.MiddleCenter;
                alertStyle.normal.textColor = new Color(1.0f, 0.30f, 0.22f);

                hpLabelStyle = new GUIStyle(GUI.skin.label);
                hpLabelStyle.fontSize = 11;
                hpLabelStyle.fontStyle = FontStyle.Bold;
                hpLabelStyle.alignment = TextAnchor.MiddleCenter;
                hpLabelStyle.normal.textColor = Color.white;
            }
        }

        private void PickNewWaypoint(Roamer r)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                float angle = NextFloat(ref r.Rng) * 6.283185f;
                float dist = (0.25f + NextFloat(ref r.Rng) * 0.75f) * r.WanderRadius;
                Vector3 candidate = r.HomeCenter + new Vector3(Mathf.Cos(angle) * dist, 0f, Mathf.Sin(angle) * dist);
                Vector3 snapped;
                if (TrySnapGround(candidate, out snapped) && snapped.y >= WaterLevelY)
                {
                    r.Target = snapped;
                    return;
                }
            }

            r.Target = r.HomeCenter;
        }

        private static bool TrySnapGround(Vector3 probe, out Vector3 ground)
        {
            ground = probe;
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(probe.x, probe.y + 45f, probe.z), Vector3.down, 110f);
            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i].collider;
                if (col == null || col.isTrigger) continue;
                if (col.GetComponent<RoamingNpcHitbox>() != null) continue;
                if (hits[i].normal.y < 0.72f) continue;
                if (hits[i].point.y < WaterLevelY) continue;
                if (col.GetComponentInParent<Drivetrain>() != null) continue;
                string cname = col.name.ToLowerInvariant();
                if (cname.Contains("roof") || cname.Contains("tree") || cname.Contains("bush") || cname.Contains("fence"))
                {
                    continue;
                }

                if (hits[i].distance < bestDist)
                {
                    bestDist = hits[i].distance;
                    ground = hits[i].point;
                    found = true;
                }
            }

            return found;
        }

        private static Transform FindAnchor(string path)
        {
            int slash = path.IndexOf('/');
            GameObject root = GameObject.Find("/" + (slash < 0 ? path : path.Substring(0, slash)));
            if (root == null) return null;
            return slash < 0 ? root.transform : root.transform.Find(path.Substring(slash + 1));
        }

        private static float NextFloat(ref uint state)
        {
            state = state * 1664525u + 1013904223u;
            return ((state >> 8) & 0x00FFFFFFu) / 16777216f;
        }

        private void PublishRoamerState(Roamer r)
        {
            if (currentTallies == null || manager.Session == null || manager.Session.State != SessionState.Connected)
            {
                return;
            }

            currentTallies.Set(
                TallyPrefix + r.Slot,
                new[]
                {
                    r.Dead ? 1 : 0,
                    r.DeathSeq,
                    r.GunDrawn ? (int)r.ArmedWeapon : 0,
                    r.ShotSeq,
                });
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
            if (string.IsNullOrEmpty(key) || !key.StartsWith(TallyPrefix, StringComparison.Ordinal) || values == null || values.Length < 2)
            {
                return;
            }

            int slot;
            if (!int.TryParse(key.Substring(TallyPrefix.Length), out slot) || slot < 0 || slot >= roamers.Count)
            {
                return;
            }

            Roamer r = roamers[slot];
            if (values[0] != 0 && values[1] > r.DeathSeq && !r.Dead)
            {
                r.DeathSeq = values[1] - 1;
                KillRoamer(r, Vector3.up * 2.5f + Vector3.forward * 3f, false);
                return;
            }

            if (values.Length >= 4 && !r.Dead && !r.GunDrawn)
            {
                int weaponCode = values[2];
                int shotSeq = values[3];
                if (weaponCode > 0 && weaponCode <= (int)WeaponId.Rifle)
                {
                    var wid = (WeaponId)weaponCode;
                    r.ArmedWeapon = wid;
                    r.RemoteGunDrawn = true;
                    EnsureNpcGunRig(r, wid);
                    if (shotSeq > r.LastRemoteShotSeq)
                    {
                        r.LastRemoteShotSeq = shotSeq;
                        WeaponSpec spec = WeaponCatalog.Get(wid);
                        if (spec != null)
                        {
                            if (r.GunRig != null) r.GunRig.TriggerShot(spec);
                            if (r.GunAudio != null)
                            {
                                r.GunAudio.pitch = UnityEngine.Random.Range(0.94f, 1.06f);
                                r.GunAudio.PlayOneShot(WeaponAudio.ShotFor(wid), 0.85f);
                            }
                        }
                    }
                }
                else if (r.RemoteGunDrawn)
                {
                    DisarmRoamer(r, false);
                }
            }
        }

        private void ClearAll()
        {
            for (int i = 0; i < roamers.Count; i++)
            {
                DisarmRoamer(roamers[i], false);
                if (roamers[i].Model != null) roamers[i].Model.Destroy();
            }

            roamers.Clear();
            for (int i = 0; i < npcTracers.Count; i++)
            {
                if (npcTracers[i].Go != null) UnityEngine.Object.Destroy(npcTracers[i].Go);
            }
            npcTracers.Clear();

            if (container != null)
            {
                UnityEngine.Object.Destroy(container);
                container = null;
            }
        }

        public void Dispose()
        {
            if (currentTallies != null)
            {
                currentTallies.StateWanted -= OnTallyState;
                currentTallies = null;
            }

            ClearAll();
            if (redTex != null) { UnityEngine.Object.Destroy(redTex); redTex = null; }
            if (darkTex != null) { UnityEngine.Object.Destroy(darkTex); darkTex = null; }
        }
    }
}
