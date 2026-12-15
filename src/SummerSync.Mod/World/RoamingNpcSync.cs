using System;
using System.Collections.Generic;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.Players;
using SummerSync.Core.World;
using SummerSync.Unity.Players;
using SummerSync.Unity.Weapons;
using UnityEngine;

namespace SummerSync.Unity.World
{
    /// <summary>
    /// Attached to each roaming MSC NPC's hitbox collider so WeaponSystem bullets and RPG blasts
    /// can damage, knock back, panic, and kill roaming NPCs directly.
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
    /// They stroll randomly along roads and yards, flee when wounded, collapse physically when shot or
    /// blasted by an RPG, and respawn cleanly after a cooldown.
    /// </summary>
    internal sealed class RoamingNpcSync
    {
        private const string TallyPrefix = "roam/";
        private const float MaxActiveDistance = 260f;
        private const float WaterLevelY = -1.1f;
        private const float RespawnDelay = 35f;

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
            new ZoneDef("YARD",            new Vector3(24f, 0f, 34f),    42f, 0),  // Home dirt road
            new ZoneDef("YARD",            new Vector3(-48f, 0f, 52f),   48f, 1),  // Home crossroad / mailbox
            new ZoneDef("STORE",           new Vector3(10f, 0f, -15f),   38f, 2),  // Teimo's shop / pub front
            new ZoneDef("PERAJARVI",       new Vector3(-26f, 0f, 18f),   45f, 3),  // Perajarvi town road
            new ZoneDef("PERAJARVI",       new Vector3(28f, 0f, -24f),   45f, 4),  // Perajarvi east side
            new ZoneDef("SOCCER",          new Vector3(14f, 0f, -14f),   42f, 5),  // Soccer field
            new ZoneDef("INSPECTION",      new Vector3(-18f, 0f, 22f),   38f, 6),  // Lindell inspection
            new ZoneDef("REPAIRSHOP",      new Vector3(-20f, 0f, -24f),  44f, 7),  // Fleetari's road
            new ZoneDef("REPAIRSHOP",      new Vector3(44f, 0f, 36f),    50f, 8),  // Loppe crossroads
            new ZoneDef("StrawberryField", new Vector3(14f, 0f, 20f),    42f, 9),  // Strawberry field
            new ZoneDef("DANCEHALL",       new Vector3(-16f, 0f, 18f),   44f, 10), // Dance pavilion
            new ZoneDef("RYKIPOHJA",       new Vector3(20f, 0f, -16f),   48f, 11), // Rykipohja
            new ZoneDef("WATERFACILITY",   new Vector3(-16f, 0f, 22f),   42f, 12), // Sewage / water plant
            new ZoneDef("COTTAGE",         new Vector3(12f, 0f, -16f),   36f, 0),  // Lake cottage
            new ZoneDef("CABIN",           new Vector3(-18f, 0f, 14f),   40f, 3),  // Woods cabin
            new ZoneDef("JOBS/Farm",       new Vector3(16f, 0f, -20f),   44f, 8),  // Farm road
        };

        private sealed class Roamer
        {
            public int Slot;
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
            public float RespawnTimer;
            public uint Rng;
            public int DeathSeq;
        }

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly Transform hostParent;
        private readonly List<Roamer> roamers = new List<Roamer>();
        private readonly List<int> availableLooks = new List<int>();
        private TallyReplication currentTallies;
        private GameObject container;
        private bool initializedForWorld;
        private double nextSpawnRetry;
        private int lastWantedCount = -1;

        public RoamingNpcSync(Logger log, NetworkManager manager, Transform hostParent)
        {
            this.log = log;
            this.manager = manager;
            this.hostParent = hostParent;
        }

        public void LateUpdate(double now, Transform localPlayer)
        {
            SyncTallies();

            if (localPlayer == null)
            {
                ClearAll();
                initializedForWorld = false;
                return;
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
                }
            }

            float dt = Time.deltaTime;
            if (dt <= 0f || roamers.Count == 0) return;

            Vector3 playerPos = localPlayer.position;
            for (int i = 0; i < roamers.Count; i++)
            {
                UpdateRoamer(roamers[i], dt, playerPos);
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

                PickNewWaypoint(r);
                model.Place(new PlayerPose(r.Position.x, r.Position.y, r.Position.z, r.Yaw, 0f, 1.65f), Vector3.zero, 0.02f, float.NaN, null);
                roamers.Add(r);
                created++;
            }

            if (created > 0)
            {
                log.Info(LogCategory.Player, "Roaming NPCs: spawned " + created + " native MSC NPC(s) spread across Perajarvi.");
                return true;
            }

            return false;
        }

        private void UpdateRoamer(Roamer r, float dt, Vector3 playerPos)
        {
            if (r.Model == null || !r.Model.IsAlive) return;

            float distSqr = (r.Position - playerPos).sqrMagnitude;
            if (distSqr > MaxActiveDistance * MaxActiveDistance && !r.Dead)
            {
                return;
            }

            if (r.Dead)
            {
                r.RespawnTimer -= dt;
                if (r.FallBody != null)
                {
                    r.Position = r.FallBody.position;
                }

                if (r.RespawnTimer <= 0f)
                {
                    RespawnRoamer(r);
                }

                return;
            }

            float moveSpeed = 1.28f;
            if (r.PanicTimer > 0f)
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
            r.Yaw = Mathf.MoveTowardsAngle(r.Yaw, targetYaw, dt * 145f);

            Vector3 forward = new Vector3(Mathf.Sin(r.Yaw * Mathf.Deg2Rad), 0f, Mathf.Cos(r.Yaw * Mathf.Deg2Rad));
            if (!TryAdvance(r, r.Position + forward * (moveSpeed * dt), dt, moveSpeed))
            {
                // Blocked by a building, tree, fence, or lake: pick a fresh direction.
                PickNewWaypoint(r);
                r.PauseTimer = 0.6f;
            }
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

            // Headshot multiplier!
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
            // Destroy any held bags, bottles, groceries, crates, or item props cloned with an NPC
            // so roaming NPCs can never spawn or drop items into the world.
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
            r.Dead = true;
            r.Hp = 0f;
            r.RespawnTimer = RespawnDelay;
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

            if (publish && currentTallies != null && manager.Session != null && manager.Session.State == SessionState.Connected)
            {
                currentTallies.Set(TallyPrefix + r.Slot, new[] { 1, r.DeathSeq });
            }
        }

        private void RespawnRoamer(Roamer r)
        {
            r.Dead = false;
            r.Hp = 100f;
            r.PanicTimer = 0f;
            r.PauseTimer = 1.0f;

            if (r.FallBody != null)
            {
                r.FallBody.velocity = Vector3.zero;
                r.FallBody.angularVelocity = Vector3.zero;
                r.FallBody.isKinematic = true;
                r.FallBody.useGravity = false;
            }

            PickNewWaypoint(r);
            Vector3 snapped;
            if (TrySnapGround(r.Target, out snapped) && snapped.y >= WaterLevelY)
            {
                r.Position = snapped;
            }
            else
            {
                r.Position = r.HomeCenter;
            }

            r.Model.Root.position = r.Position;
            r.Model.Root.rotation = Quaternion.Euler(0f, r.Yaw, 0f);
            r.Model.Place(new PlayerPose(r.Position.x, r.Position.y, r.Position.z, r.Yaw, 0f, 1.65f), Vector3.zero, 0.02f, float.NaN, null);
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
            RaycastHit[] hits = Physics.RaycastAll(new Vector3(probe.x, probe.y + 18f, probe.z), Vector3.down, 45f);
            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < hits.Length; i++)
            {
                Collider col = hits[i].collider;
                if (col == null || col.isTrigger) continue;
                if (col.GetComponent<RoamingNpcHitbox>() != null) continue;
                if (hits[i].point.y < WaterLevelY) continue;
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
            }
        }

        private void ClearAll()
        {
            for (int i = 0; i < roamers.Count; i++)
            {
                if (roamers[i].Model != null) roamers[i].Model.Destroy();
            }

            roamers.Clear();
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
        }
    }
}
