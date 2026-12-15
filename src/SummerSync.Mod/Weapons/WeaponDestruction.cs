using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using SummerSync.Unity.Assets;
using SummerSync.Unity.World;
using UnityEngine;

namespace SummerSync.Unity.Weapons
{
    /// <summary>
    /// Realistic firearm impact effects (bullet holes parented to hit surfaces, sparks, wood chips,
    /// dirt puffs, blood bursts, rising barrel smoke) and full RPG-7 world destruction:
    /// - Cars break into pieces (joints snap, doors/hood/trunk/parts fly off, windshield shatters, burning wreck)
    /// - Houses, walls, doors, roofs, furniture, trees, and props shatter into textured physics chunks
    /// - Ground impacts carve sculpted 3D dirt crater holes with raised physical rims & flying dirt clods
    /// All destruction is purely in-memory (never corrupts saves) and can be restored anytime from Mod Settings.
    /// </summary>
    internal sealed class WeaponDestruction
    {
        private const int MaxBulletHoles = 180;
        private const int MaxDebrisChunks = 140;
        private const int MaxCraters = 36;
        private const int MaxSmokePuffs = 90;

        private readonly Queue<GameObject> bulletHoles = new Queue<GameObject>();
        private readonly Queue<GameObject> craters = new Queue<GameObject>();
        private readonly List<DebrisPiece> debris = new List<DebrisPiece>();
        private readonly List<PuffFx> puffs = new List<PuffFx>();
        private readonly List<FireEmitter> fires = new List<FireEmitter>();
        private readonly List<DisabledTarget> disabledTargets = new List<DisabledTarget>();

        private Texture2D bulletHoleTex;
        private Texture2D bloodTex;
        private Material bulletHoleMat;
        private Material bloodMat;
        private Material craterPitMat;
        private Material craterRimMat;
        private Material smokeMat;
        private Material sparkMat;
        private Material fireCoreMat;
        private Material dirtMat;
        private Mesh craterMesh;
        private Mesh craterRimMesh;

        public float CameraShake { get; private set; }

        private sealed class DebrisPiece
        {
            public GameObject Go;
            public float Age;
            public float Life;
        }

        private sealed class PuffFx
        {
            public GameObject Go;
            public Vector3 Velocity;
            public float Age;
            public float Life;
            public float StartScale;
            public float EndScale;
        }

        private sealed class FireEmitter
        {
            public Transform Anchor;
            public float Remaining;
            public float NextPuff;
        }

        private struct DisabledTarget
        {
            public Renderer Renderer;
            public Collider Collider;
        }

        public void Update(float dt)
        {
            if (dt <= 0f) return;

            if (CameraShake > 0f)
            {
                CameraShake = Mathf.MoveTowards(CameraShake, 0f, dt * 2.4f);
            }

            for (int i = puffs.Count - 1; i >= 0; i--)
            {
                PuffFx p = puffs[i];
                p.Age += dt;
                if (p.Go == null || p.Age >= p.Life)
                {
                    if (p.Go != null) UnityEngine.Object.Destroy(p.Go);
                    puffs.RemoveAt(i);
                    continue;
                }

                float u = p.Age / p.Life;
                p.Go.transform.position += p.Velocity * dt;
                p.Velocity *= Mathf.Exp(-dt * 2.2f);
                float sc = Mathf.Lerp(p.StartScale, p.EndScale, u);
                p.Go.transform.localScale = Vector3.one * sc;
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
                if (f.Anchor == null || f.Remaining <= 0f)
                {
                    fires.RemoveAt(i);
                    continue;
                }

                f.NextPuff -= dt;
                if (f.NextPuff <= 0f)
                {
                    f.NextPuff = 0.16f;
                    Vector3 at = f.Anchor.position + Vector3.up * 0.45f + UnityEngine.Random.insideUnitSphere * 0.45f;
                    SpawnPuff(at, Vector3.up * UnityEngine.Random.Range(1.8f, 3.2f), 0.35f, 1.45f, 1.6f, smokeMat);
                    if (UnityEngine.Random.value < 0.6f)
                    {
                        SpawnPuff(at, Vector3.up * UnityEngine.Random.Range(1.2f, 2.2f), 0.28f, 0.08f, 0.32f, fireCoreMat);
                    }
                }
            }
        }

        public void SpawnMuzzleSmoke(Vector3 muzzlePos, Vector3 forward, bool isRpg)
        {
            EnsureAssets();
            Vector3 vel = forward * (isRpg ? 2.4f : 0.9f) + Vector3.up * 0.7f + UnityEngine.Random.insideUnitSphere * 0.25f;
            SpawnPuff(muzzlePos + forward * 0.06f, vel, isRpg ? 0.18f : 0.06f, isRpg ? 1.1f : 0.32f, isRpg ? 0.9f : 0.48f, smokeMat);

            if (isRpg)
            {
                // RPG-7 rear backblast cone!
                Vector3 rear = muzzlePos - forward * 1.1f;
                for (int i = 0; i < 4; i++)
                {
                    Vector3 bv = -forward * UnityEngine.Random.Range(4.5f, 8.5f) + UnityEngine.Random.insideUnitSphere * 1.4f;
                    SpawnPuff(rear, bv, 0.25f, 1.35f, 0.75f, i == 0 ? fireCoreMat : smokeMat);
                }
            }
        }

        public void HandleBulletImpact(RaycastHit hit, Vector3 shotDir, float damage, float impulse, float holeSize, bool applyDamage)
        {
            EnsureAssets();
            Collider col = hit.collider;
            if (col == null) return;

            // 1. Check roaming MSC NPCs first!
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

            // 2. Check existing native MSC NPCs (HUMANS, KILJUGUY, UNCLE, Teimo, Fighter, etc.)!
            if (IsNativeNpc(col.transform))
            {
                SpawnBloodBurst(hit.point, hit.normal);
                if (applyDamage)
                {
                    TriggerNativeNpcHit(col.transform, shotDir, impulse);
                }

                return;
            }

            // 3. Solid surface hit: spawn realistic bullet hole decal parented to hit object + surface-matched VFX!
            SpawnBulletHole(hit.point, hit.normal, col.transform, holeSize);

            bool isGround = IsGroundOrRoad(col.transform, hit.normal);
            bool isCar = col.GetComponentInParent<Drivetrain>() != null || col.GetComponentInParent<CarDynamics>() != null;

            if (isCar)
            {
                SpawnSparks(hit.point, hit.normal, 5);
                SpawnPuff(hit.point + hit.normal * 0.04f, hit.normal * 0.9f + Vector3.up * 0.4f, 0.07f, 0.28f, 0.35f, smokeMat);
            }
            else if (isGround)
            {
                SpawnDirtClods(hit.point + Vector3.up * 0.06f, hit.normal, 4, 3.8f, 0.07f);
                SpawnPuff(hit.point + hit.normal * 0.05f, Vector3.up * 1.1f, 0.14f, 0.55f, 0.50f, dirtMat);
            }
            else
            {
                // House wall, wood, concrete, metal prop.
                Material surfMat = FindObjectMaterial(col.transform);
                SpawnSparks(hit.point, hit.normal, 3);
                SpawnChips(hit.point + hit.normal * 0.05f, hit.normal, 3, 3.2f, 0.06f, surfMat ?? dirtMat);
                SpawnPuff(hit.point + hit.normal * 0.05f, hit.normal * 0.8f + Vector3.up * 0.5f, 0.08f, 0.36f, 0.40f, smokeMat);
            }
        }

        /// <summary>
        /// Full RPG-7 explosive detonation: breaks cars into pieces, shatters house walls/roofs/doors/props
        /// into real MSC-textured tumbling debris chunks, blasts roaming &amp; native NPCs, and carves a
        /// sculpted 3D dirt crater hole when hitting or near the ground!
        /// </summary>
        public void DetonateRpg(Vector3 center, Vector3 hitNormal, Collider directHit, float radius, float force, bool dealsPhysics, Transform localPlayer)
        {
            EnsureAssets();

            // Distance-scaled camera shake!
            if (localPlayer != null)
            {
                float d = Vector3.Distance(localPlayer.position, center);
                if (d < 45f)
                {
                    CameraShake = Mathf.Max(CameraShake, Mathf.Clamp01(1f - (d / 45f)) * 1.15f);
                }
            }

            // Multi-stage realistic explosion smoke & fiery embers!
            for (int i = 0; i < 6; i++)
            {
                Vector3 vel = new Vector3(
                    UnityEngine.Random.Range(-2.5f, 2.5f),
                    UnityEngine.Random.Range(3.0f, 6.5f),
                    UnityEngine.Random.Range(-2.5f, 2.5f));
                SpawnPuff(center + UnityEngine.Random.insideUnitSphere * 0.8f, vel, 0.9f, 4.4f, UnityEngine.Random.Range(1.4f, 2.5f), smokeMat);
            }
            SpawnSparks(center + Vector3.up * 0.3f, Vector3.up, 14);

            // 1. Check for ground crater / dirt hole!
            RaycastHit groundHit;
            if (TryFindGroundUnder(center, out groundHit, localPlayer))
            {
                SpawnGroundCrater(groundHit.point, groundHit.normal);
                SpawnDirtClods(groundHit.point + Vector3.up * 0.25f, groundHit.normal, 14, 11.5f, 0.22f);
            }

            if (!dealsPhysics) return;

            // 2. Scan everything within blast radius!
            Collider[] cols = Physics.OverlapSphere(center, radius);
            var pushedBodies = new HashSet<Rigidbody>();
            var wreckedCars = new HashSet<Transform>();
            var shatteredObjects = new HashSet<GameObject>();
            var blastedRoamers = new HashSet<int>();
            int shatterBudget = 16;

            // Prioritize whatever the rocket directly struck first (house wall, door, car, prop).
            if (directHit != null)
            {
                TryShatterOrWreck(directHit, center, radius, force, localPlayer, wreckedCars, shatteredObjects, blastedRoamers, ref shatterBudget);
            }

            for (int i = 0; i < cols.Length; i++)
            {
                Collider col = cols[i];
                if (col == null) continue;
                if (localPlayer != null && col.transform.IsChildOf(localPlayer)) continue;

                TryShatterOrWreck(col, center, radius, force, localPlayer, wreckedCars, shatteredObjects, blastedRoamers, ref shatterBudget);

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
            ref int shatterBudget)
        {
            if (col == null) return;
            Transform t = col.transform;
            if (localPlayer != null && t.IsChildOf(localPlayer)) return;
            if (t.name.StartsWith("SSDebris", StringComparison.Ordinal) || t.name.StartsWith("SSCrater", StringComparison.Ordinal)) return;

            // A. Roaming MSC NPCs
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

            // B. Native MSC NPCs
            if (IsNativeNpc(t))
            {
                SpawnBloodBurst(t.position + Vector3.up * 0.9f, Vector3.up);
                Vector3 away = (t.position - center).normalized;
                TriggerNativeNpcHit(t, away, force * 0.08f);
                return;
            }

            // C. Vehicles -> Break into pieces! (Snap joints, blow off doors/hood/trunk/parts, shatter glass, fire wreck!)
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

            // D. Buildings, Player House, Walls, Roofs, Doors, Windows, Furniture, Trees, Signs, Props!
            if (shatterBudget <= 0) return;
            if (IsGroundOrRoad(t, Vector3.up) || IsProtectedSystemObject(t)) return;

            // Find the tightest visual GameObject representing this struck wall/door/panel/prop.
            GameObject target = ResolveDestructiblePiece(col);
            if (target == null || !shatteredObjects.Add(target)) return;

            Renderer rend = target.GetComponent<Renderer>();
            float distToBlast = Vector3.Distance(col.bounds.center, center);
            if (distToBlast > radius * 0.78f) return;

            Bounds b = rend != null ? rend.bounds : col.bounds;
            float sizeMag = b.size.magnitude;

            // Never disable giant world terrain/map shells (> 28m); still blast textured chunks off them!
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

                int chunkCount = Mathf.Clamp((int)(sizeMag * 1.4f), 4, 10);
                SpawnDebrisBurst(b.center, center, chunkCount, Mathf.Clamp(sizeMag * 0.14f, 0.16f, 0.58f), pieceMat ?? dirtMat);
                shatterBudget--;
            }
            else
            {
                // Huge wall/structure: punch a scorched blast mark & spray textured masonry/wood debris chunks!
                SpawnDebrisBurst(center + Vector3.up * 0.4f, center, 10, 0.34f, pieceMat ?? dirtMat);
                shatterBudget -= 2;
            }
        }

        private void BreakCarIntoPieces(Transform carRoot, Vector3 center, float radius, float force, Transform localPlayer)
        {
            // Never destroy the vehicle while the local player is currently seated inside it (just blast & dent).
            bool localInside = localPlayer != null && localPlayer.IsChildOf(carRoot);

            // 1. Snap joints (doors, hood, bootlid, bumpers, bolted Satsuma parts!) so pieces physically fly off!
            if (!localInside)
            {
                Joint[] joints = carRoot.GetComponentsInChildren<Joint>(false);
                int snapped = 0;
                for (int i = 0; i < joints.Length && snapped < 18; i++)
                {
                    Joint j = joints[i];
                    if (j == null) continue;
                    // Don't detach core wheel axles unless right next to blast, snap doors/hood/boot/body parts freely!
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

            // 2. Break windshield if present!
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

            // 3. Burst painted car metal shards & wheel/trim debris using the car's own real materials!
            Material carMat = FindObjectMaterial(carRoot) ?? dirtMat;
            SpawnDebrisBurst(carRoot.position + Vector3.up * 0.7f, center, 14, 0.36f, carMat);

            // 4. Launch car chassis & attach burning fire/smoke emitter!
            Rigidbody carRb = carRoot.GetComponent<Rigidbody>();
            if (carRb != null && !carRb.isKinematic)
            {
                carRb.AddExplosionForce(force * 1.15f, center, radius, 2.1f, ForceMode.Impulse);
                carRb.AddTorque(UnityEngine.Random.insideUnitSphere * 350f, ForceMode.Impulse);
            }

            fires.Add(new FireEmitter { Anchor = carRoot, Remaining = 22f, NextPuff = 0f });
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

            // Inner dark recessed dirt pit
            var pit = new GameObject("CraterPit");
            pit.transform.parent = root.transform;
            pit.transform.localPosition = Vector3.zero;
            pit.transform.localRotation = Quaternion.identity;
            pit.AddComponent<MeshFilter>().sharedMesh = craterMesh;
            MeshRenderer pitR = pit.AddComponent<MeshRenderer>();
            pitR.sharedMaterial = craterPitMat;
            pitR.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            pitR.receiveShadows = true;

            // Raised jagged dirt rim with a physical MeshCollider so cars bump over the crater edge!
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
                chunk.transform.position = origin + UnityEngine.Random.insideUnitSphere * 0.75f;
                chunk.transform.rotation = UnityEngine.Random.rotation;
                chunk.transform.localScale = new Vector3(
                    baseScale * UnityEngine.Random.Range(0.55f, 1.55f),
                    baseScale * UnityEngine.Random.Range(0.28f, 0.95f),
                    baseScale * UnityEngine.Random.Range(0.55f, 1.45f));

                Renderer r = chunk.GetComponent<Renderer>();
                if (r != null && mat != null)
                {
                    r.sharedMaterial = mat;
                }

                Rigidbody rb = chunk.AddComponent<Rigidbody>();
                rb.mass = Mathf.Clamp(baseScale * 35f, 2f, 25f);
                Vector3 dir = (chunk.transform.position - blastCenter);
                if (dir.sqrMagnitude < 0.05f) dir = Vector3.up;
                dir = (dir.normalized + Vector3.up * UnityEngine.Random.Range(0.45f, 1.15f)).normalized;
                rb.velocity = dir * UnityEngine.Random.Range(7f, 18f);
                rb.angularVelocity = UnityEngine.Random.insideUnitSphere * 12f;

                debris.Add(new DebrisPiece { Go = chunk, Age = 0f, Life = UnityEngine.Random.Range(16f, 28f) });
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

                clod.transform.position = origin + UnityEngine.Random.insideUnitSphere * 0.35f;
                clod.transform.rotation = UnityEngine.Random.rotation;
                clod.transform.localScale = new Vector3(
                    scale * UnityEngine.Random.Range(0.6f, 1.5f),
                    scale * UnityEngine.Random.Range(0.5f, 1.3f),
                    scale * UnityEngine.Random.Range(0.6f, 1.5f));
                clod.GetComponent<Renderer>().sharedMaterial = dirtMat;

                Rigidbody rb = clod.AddComponent<Rigidbody>();
                rb.mass = 1.2f;
                Vector3 dir = (normal + UnityEngine.Random.insideUnitSphere * 0.7f + Vector3.up * 0.65f).normalized;
                rb.velocity = dir * UnityEngine.Random.Range(speed * 0.55f, speed * 1.15f);
                rb.angularVelocity = UnityEngine.Random.insideUnitSphere * 14f;

                debris.Add(new DebrisPiece { Go = clod, Age = 0f, Life = UnityEngine.Random.Range(3.5f, 7f) });
            }
        }

        private void SpawnChips(Vector3 origin, Vector3 normal, int count, float speed, float scale, Material mat)
        {
            for (int i = 0; i < count; i++)
            {
                Vector3 vel = (normal + UnityEngine.Random.insideUnitSphere * 0.7f).normalized * UnityEngine.Random.Range(speed * 0.5f, speed);
                SpawnPuff(origin, vel, scale, scale * 0.4f, 0.35f, mat);
            }
        }

        private void SpawnSparks(Vector3 origin, Vector3 normal, int count)
        {
            for (int i = 0; i < count; i++)
            {
                Vector3 vel = (normal + UnityEngine.Random.insideUnitSphere * 0.85f).normalized * UnityEngine.Random.Range(3.5f, 9.5f);
                SpawnPuff(origin + normal * 0.02f, vel, 0.045f, 0.008f, UnityEngine.Random.Range(0.10f, 0.22f), sparkMat);
            }
        }

        private void SpawnBloodBurst(Vector3 origin, Vector3 normal)
        {
            for (int i = 0; i < 6; i++)
            {
                Vector3 vel = (normal + UnityEngine.Random.insideUnitSphere * 0.7f).normalized * UnityEngine.Random.Range(1.5f, 4.2f);
                SpawnPuff(origin, vel, 0.09f, 0.24f, UnityEngine.Random.Range(0.22f, 0.42f), bloodMat);
            }
        }

        private void SpawnPuff(Vector3 pos, Vector3 vel, float startScale, float endScale, float life, Material mat)
        {
            if (puffs.Count >= MaxSmokePuffs)
            {
                if (puffs[0].Go != null) UnityEngine.Object.Destroy(puffs[0].Go);
                puffs.RemoveAt(0);
            }

            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = "SSPuff";
            Collider c = go.GetComponent<Collider>();
            if (c != null) UnityEngine.Object.Destroy(c);
            go.transform.position = pos;
            go.transform.rotation = UnityEngine.Random.rotation;
            go.transform.localScale = Vector3.one * startScale;

            Renderer r = go.GetComponent<Renderer>();
            if (r != null)
            {
                r.sharedMaterial = mat ?? smokeMat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            puffs.Add(new PuffFx
            {
                Go = go,
                Velocity = vel,
                Age = 0f,
                Life = life,
                StartScale = startScale,
                EndScale = endScale,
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

            for (int i = 0; i < debris.Count; i++)
            {
                if (debris[i].Go != null) UnityEngine.Object.Destroy(debris[i].Go);
            }
            debris.Clear();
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
                    || n.Equals("Colliders", StringComparison.OrdinalIgnoreCase) && cur.parent != null && cur.parent.name == "MAP")
                {
                    return true;
                }

                cur = cur.parent;
            }

            // Large flat collider whose horizontal span exceeds 35m is terrain/ground!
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
                    || n.IndexOf("Hiker", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }

                cur = cur.parent;
            }

            return false;
        }

        private static void TriggerNativeNpcHit(Transform hitTransform, Vector3 shotDir, float impulse)
        {
            Rigidbody rb = hitTransform.GetComponentInParent<Rigidbody>();
            if (rb != null && !rb.isKinematic)
            {
                rb.AddForce((shotDir + Vector3.up * 0.35f) * Mathf.Clamp(impulse * 0.4f, 40f, 350f), ForceMode.Impulse);
            }

            PlayMakerFSM[] fsms = hitTransform.GetComponentsInParent<PlayMakerFSM>(false);
            for (int i = 0; i < fsms.Length; i++)
            {
                fsms[i].SendEvent("HIT");
                fsms[i].SendEvent("KNOCKOUT");
            }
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

            Shader transparent = Shader.Find("Legacy Shaders/Transparent/Diffuse")
                ?? Shader.Find("Transparent/Diffuse")
                ?? MeshBundle.DiffuseShader;

            bulletHoleTex = MakeBulletHoleTexture();
            bulletHoleMat = new Material(transparent);
            bulletHoleMat.mainTexture = bulletHoleTex;
            bulletHoleMat.color = Color.white;

            bloodTex = MakeBloodTexture();
            bloodMat = new Material(MeshBundle.DiffuseShader);
            bloodMat.mainTexture = bloodTex;
            bloodMat.color = new Color(0.55f, 0.04f, 0.04f, 1f);

            smokeMat = new Material(MeshBundle.DiffuseShader);
            smokeMat.color = new Color(0.24f, 0.24f, 0.23f, 1f);

            sparkMat = new Material(MeshBundle.UnlitShader);
            sparkMat.color = new Color(1f, 0.82f, 0.28f, 1f);

            fireCoreMat = new Material(MeshBundle.UnlitShader);
            fireCoreMat.color = new Color(1f, 0.48f, 0.08f, 1f);

            // Use native MSC dirt/charred/rust textures if available for authentic Finnish earth craters!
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

            // Build a 16-sided sculpted dark recessed dirt crater pit + raised jagged dirt rim!
            const int segs = 16;
            const float rInner = 1.65f;
            const float rPeak = 2.25f;
            const float rOuter = 3.15f;

            // 1. Dark sunken crater pit disc (center slightly lower, dark charred earth)
            var pitVerts = new Vector3[segs + 1];
            var pitUvs = new Vector2[segs + 1];
            var pitTris = new int[segs * 3];
            pitVerts[0] = new Vector3(0f, -0.10f, 0f);
            pitUvs[0] = new Vector2(0.5f, 0.5f);
            for (int i = 0; i < segs; i++)
            {
                float a = i * (6.283185f / segs);
                float jag = 0.90f + 0.18f * Mathf.Sin(i * 3.7f);
                float x = Mathf.Cos(a) * rInner * jag;
                float z = Mathf.Sin(a) * rInner * jag;
                pitVerts[i + 1] = new Vector3(x, 0.04f, z);
                pitUvs[i + 1] = new Vector2(0.5f + Mathf.Cos(a) * 0.5f, 0.5f + Mathf.Sin(a) * 0.5f);
                int next = (i + 1) % segs;
                pitTris[i * 3] = 0;
                pitTris[i * 3 + 1] = next + 1;
                pitTris[i * 3 + 2] = i + 1;
            }

            craterMesh = new Mesh { name = "SSCraterPit", vertices = pitVerts, uv = pitUvs, triangles = pitTris };
            craterMesh.RecalculateNormals();
            craterMesh.RecalculateBounds();

            // 2. Raised jagged dirt berm ring around crater edge (with physical MeshCollider!)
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
                rimVerts[i * 3 + 1] = new Vector3(ca * rPeak * jag, 0.28f + 0.08f * Mathf.Cos(i * 2.9f), sa * rPeak * jag);
                rimVerts[i * 3 + 2] = new Vector3(ca * rOuter * jag, -0.04f, sa * rOuter * jag);
                rimUvs[i * 3 + 0] = new Vector2(i / (float)segs * 3f, 0f);
                rimUvs[i * 3 + 1] = new Vector2(i / (float)segs * 3f, 0.5f);
                rimUvs[i * 3 + 2] = new Vector2(i / (float)segs * 3f, 1f);

                int ni = (i + 1) % segs;
                int b0 = i * 3;
                int b1 = ni * 3;
                int t = i * 12;
                // Inner slope
                rimTris[t + 0] = b0 + 0; rimTris[t + 1] = b1 + 1; rimTris[t + 2] = b0 + 1;
                rimTris[t + 3] = b0 + 0; rimTris[t + 4] = b1 + 0; rimTris[t + 5] = b1 + 1;
                // Outer slope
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
                        // Pitch-black charred entry pit
                        px[y * size + x] = new Color32(10, 10, 12, 245);
                    }
                    else if (rr < 0.56f)
                    {
                        // Cracked metallic/masonry rim
                        float u = (rr - 0.34f) / 0.22f;
                        byte v = (byte)Mathf.Lerp(32f, 95f, u);
                        byte a = (byte)Mathf.Lerp(230f, 150f, u);
                        px[y * size + x] = new Color32(v, (byte)(v * 0.95f), (byte)(v * 0.90f), a);
                    }
                    else if (rr < 0.88f)
                    {
                        // Soft radial soot & crack halo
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

        private static Texture2D MakeBloodTexture()
        {
            const int size = 32;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var px = new Color32[size * size];
            for (int i = 0; i < px.Length; i++)
            {
                px[i] = new Color32(150, 16, 16, 255);
            }

            tex.SetPixels32(px);
            tex.Apply();
            return tex;
        }

        public void Dispose()
        {
            RepairAll();
            for (int i = 0; i < puffs.Count; i++)
            {
                if (puffs[i].Go != null) UnityEngine.Object.Destroy(puffs[i].Go);
            }
            puffs.Clear();
        }
    }
}
