using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.World;
using SummerSync.Unity.Assets;
using SummerSync.Unity.Players;
using SummerSync.Unity.Weapons;
using UnityEngine;

namespace SummerSync.Unity.World
{
    /// <summary>
    /// Spawns an interactive glossy pink vibrating novelty toy inside the player's house
    /// (standing upright on the player's bed in BEDROOM1).
    /// - Uses MSC's native pickup layer (19 / "PART") so you can pick it up, carry it, place it
    ///   in vehicles, and throw it with MSC's normal hands.
    /// - Press F while looking at it, holding it, or boosted by it to cycle vibration
    ///   (OFF -> ON -> TURBO -> OFF) with visual jitter, surface buzzing/scooting physics, glowing LED,
    ///   and looping 3D spatialized motor buzz audio.
    /// - Hold it and press E near another player or roaming NPC (or yourself) to stick it in their butt
    ///   for a massive speed boost (2.4x on ON, 3.5x on TURBO; NPCs turbo-sprint around!). Press E again
    ///   to pull it back out. Syncs over multiplayer via TallyReplication ("prop/dildo").
    /// </summary>
    internal sealed class HouseToySync
    {
        private const string TallyKey = "prop/dildo";
        private const string ModelResourceName = "SummerSync.models.prop_dildo.ssmesh";
        private const string HandPath = "Pivot/AnimPivot/Camera/FPSCamera/1Hand_Assemble/Hand";
        private const int PickableLayer = 19;
        private const int HeldLayer = 16;
        private const int TargetNone = 0;
        private const int TargetPlayer = 1;
        private const int TargetRoamer = 2;
        private const int SoloLocalId = 255;
        private const float InteractRange = 3.2f;
        private const float StickRange = 3.0f;

        private static readonly string[] SpawnAnchors =
        {
            "/YARD/Building/BEDROOM1/boybed/coll",
            "/YARD/Building/KITCHEN/kitchen_table",
            "/YARD/Building/LIVINGROOM/table",
        };

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly PlayerPresenter players;
        private readonly RoamingNpcSync roamingNpcs;
        private TallyReplication currentTallies;

        private GameObject root;
        private Transform visual;
        private Rigidbody body;
        private BoxCollider baseCol;
        private CapsuleCollider shaftCol;
        private AudioSource buzzSource;
        private AudioClip buzzClip;
        private Renderer ledRenderer;
        private Material ledMat;
        private Light ledLight;
        private Vector3 spawnPosition;

        private int mode; // 0 = Off, 1 = On, 2 = Turbo
        private int toggleSeq;
        private int targetKind; // 0 = loose, 1 = player, 2 = roamer
        private int targetId;
        private int boostedRoamerSlot = -1;

        private float buzzPhase;
        private float scootTimer;
        private bool lookingOrHolding;
        private bool isHeld;
        private bool localBoosted;
        private bool canPullFromOther;
        private int hoverTargetKind;
        private int hoverTargetId;
        private string hoverTargetName;
        private double nextSpawnRetry;

        private CharacterController cachedCc;
        private CharacterMotor cachedMotor;
        private Transform cachedPlayerTf;

        private Texture2D hudDarkTex;
        private Texture2D hudPinkTex;
        private GUIStyle promptStyle;
        private GUIStyle boostTitleStyle;
        private GUIStyle boostSubStyle;

        public HouseToySync(Logger log, NetworkManager manager, PlayerPresenter players, RoamingNpcSync roamingNpcs)
        {
            this.log = log;
            this.manager = manager;
            this.players = players;
            this.roamingNpcs = roamingNpcs;
        }

        public void LateUpdate(double now, Transform localPlayer, bool blockInput)
        {
            SyncTallies();

            if (localPlayer == null)
            {
                ClearRoamerBoost();
                DestroyProp();
                ResetHudFlags();
                cachedPlayerTf = null;
                cachedCc = null;
                cachedMotor = null;
                return;
            }

            if (cachedPlayerTf != localPlayer)
            {
                cachedPlayerTf = localPlayer;
                cachedCc = localPlayer.GetComponent<CharacterController>();
                cachedMotor = localPlayer.GetComponent<CharacterMotor>();
            }

            if (root == null)
            {
                if (now >= nextSpawnRetry)
                {
                    nextSpawnRetry = now + 1.5;
                    TrySpawnInHouse();
                }

                ResetHudFlags();
                return;
            }

            float dt = Time.deltaTime;
            int localId = GetLocalPlayerId();

            // Recover back onto the bed if somehow blasted out of the world while loose.
            if (targetKind == TargetNone && root.transform.position.y < -25f)
            {
                root.transform.position = spawnPosition;
                root.transform.rotation = Quaternion.identity;
                if (body != null && !body.isKinematic)
                {
                    body.velocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }
            }

            // Update attachment pose & active speed boost!
            localBoosted = false;
            canPullFromOther = false;
            hoverTargetKind = TargetNone;
            hoverTargetId = 0;
            hoverTargetName = null;

            bool showAttachment = false;
            if (targetKind != TargetNone)
            {
                showAttachment = UpdateAttachedState(dt, localPlayer, localId);
            }
            else
            {
                ClearRoamerBoost();
            }

            isHeld = targetKind == TargetNone && IsHeldByLocalPlayer(localPlayer);

            // Auto-heal layer & colliders if the prop is loose and NOT actually held, so MSC PickUp can never lose it.
            if (targetKind == TargetNone && !isHeld)
            {
                if (root.layer != PickableLayer) root.layer = PickableLayer;
                if (!root.CompareTag("PART")) root.tag = "PART";
                if (baseCol != null && !baseCol.enabled) baseCol.enabled = true;
                if (shaftCol != null && !shaftCol.enabled) shaftCol.enabled = true;
            }

            lookingOrHolding = isHeld || (targetKind == TargetNone && IsPlayerLookingAtProp(localPlayer));

            // Check stick-in target while holding the dildo loose in hand.
            if (isHeld)
            {
                DetectStickTarget(localPlayer);
            }

            if (!blockInput && !Cursor.visible)
            {
                HandleInput(localPlayer, localId);
            }

            if (targetKind != TargetNone)
            {
                Camera camera = showAttachment ? FindCamera(localPlayer) : null;
                SetVisualVisible(showAttachment && (camera == null || (camera.transform.position - root.transform.position).sqrMagnitude > 0.16f));
            }

            UpdateVibration(dt);
        }

        private bool IsHeldByLocalPlayer(Transform localPlayer)
        {
            if (root == null || localPlayer == null) return false;
            if (root.transform.IsChildOf(localPlayer)) return true;

            Transform hand = localPlayer.Find(HandPath);
            if (hand != null && body != null)
            {
                Joint[] joints = hand.GetComponents<Joint>();
                for (int i = 0; i < joints.Length; i++)
                {
                    if (joints[i] != null && joints[i].connectedBody == body)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void HandleInput(Transform localPlayer, int localId)
        {
            // F cycles vibration OFF -> ON -> TURBO -> OFF when looking at it, holding it, or boosted by it.
            if ((lookingOrHolding || localBoosted || canPullFromOther) && Input.GetKeyDown(KeyCode.F))
            {
                int nextMode = (targetKind != TargetNone && mode == 2) ? 1 : (mode + 1) % 3;
                SetState(nextMode, targetKind, targetId, true);
            }

            bool pressedE = Input.GetKeyDown(KeyCode.E);
            bool pressedSelf = Input.GetKeyDown(KeyCode.V);
            if (!pressedE && !pressedSelf)
            {
                return;
            }

            // Pull out if currently stuck in someone (yourself, a friend nearby, or a roaming NPC nearby).
            if (targetKind != TargetNone)
            {
                if (pressedE && (localBoosted || canPullFromOther))
                {
                    DetachAndDrop(localPlayer, true);
                }

                return;
            }

            // V always sticks it straight up your own butt whenever you're holding OR looking at it!
            if (pressedSelf && lookingOrHolding)
            {
                int newMode = mode == 0 ? 1 : mode;
                ReleaseFromLocalHand(localPlayer);
                SetState(newMode, TargetPlayer, localId, true);
                return;
            }

            // E sticks into a nearby friend/NPC while holding it, OR sticks it up your own butt
            // whether you're holding it OR looking right at it on the bed/floor!
            if (pressedE && lookingOrHolding)
            {
                bool stickOther = isHeld && hoverTargetKind != TargetNone;
                int newKind = stickOther ? hoverTargetKind : TargetPlayer;
                int newId = stickOther ? hoverTargetId : localId;
                int newMode = mode == 0 ? 1 : mode;

                ReleaseFromLocalHand(localPlayer);
                SetState(newMode, newKind, newId, true);
            }
        }

        private void DetectStickTarget(Transform localPlayer)
        {
            Camera cam = FindCamera(localPlayer);
            if (cam == null) return;
            Vector3 origin = cam.transform.position;
            Vector3 lookDir = cam.transform.forward;

            // Priority 1: Another multiplayer player standing right in front of you!
            if (players != null)
            {
                byte pid;
                string pname;
                PlayerAvatar av;
                if (players.TryFindNearestShownAvatar(origin, lookDir, StickRange, out pid, out pname, out av))
                {
                    hoverTargetKind = TargetPlayer;
                    hoverTargetId = pid;
                    hoverTargetName = pname;
                    return;
                }
            }

            // Priority 2: Any alive roaming MSC NPC right in front of you!
            if (roamingNpcs != null)
            {
                int slot;
                if (roamingNpcs.TryFindNearestAliveRoamer(origin, lookDir, StickRange, out slot))
                {
                    hoverTargetKind = TargetRoamer;
                    hoverTargetId = slot;
                    hoverTargetName = "NPC";
                }
            }
        }

        private bool UpdateAttachedState(float dt, Transform localPlayer, int localId)
        {
            EnsureAttachedPhysics(true);

            if (targetKind == TargetPlayer)
            {
                ClearRoamerBoost();

                if (targetId == localId)
                {
                    localBoosted = true;
                    Vector3 basePos;
                    Quaternion rot;
                    ComputeLocalPlayerButtPose(localPlayer, out basePos, out rot);
                    root.transform.position = basePos;
                    root.transform.rotation = rot;

                    ApplyLocalPlayerSpeedBoost(dt, localPlayer);
                    return false;
                }

                // Stuck in another player's butt!
                PlayerAvatar av = null;
                Vector3 pos;
                Quaternion r;
                if (players != null && players.TryGetAvatar((byte)targetId, out av) && av != null && av.TryButtPose(out pos, out r))
                {
                    root.transform.position = pos;
                    root.transform.rotation = r;
                    canPullFromOther = (pos - localPlayer.position).sqrMagnitude <= StickRange * StickRange;
                    return true;
                }

                if (av != null && av.IsAlive) return false;

                // Remote player disconnected or left world: detach cleanly locally.
                DetachAndDrop(localPlayer, false);
                return false;
            }

            if (targetKind == TargetRoamer)
            {
                Vector3 pos;
                Quaternion r;
                if (roamingNpcs != null && roamingNpcs.TryGetRoamerButtPose(targetId, out pos, out r))
                {
                    root.transform.position = pos;
                    root.transform.rotation = r;
                    if (boostedRoamerSlot != targetId)
                    {
                        ClearRoamerBoost();
                        boostedRoamerSlot = targetId;
                    }

                    roamingNpcs.SetRoamerButtBoost(targetId, mode > 0, mode == 2);
                    canPullFromOther = (pos - localPlayer.position).sqrMagnitude <= (StickRange + 0.6f) * (StickRange + 0.6f);
                    return true;
                }

                // NPC died or despawned: pop it back out right where it was!
                DetachAndDrop(localPlayer, true);
            }

            return false;
        }

        private void ApplyLocalPlayerSpeedBoost(float dt, Transform localPlayer)
        {
            if (dt <= 0f || mode <= 0 || localPlayer.parent != null)
            {
                return;
            }

            if (cachedCc == null || !cachedCc.enabled || cachedMotor == null || !cachedMotor.enabled)
            {
                return;
            }

            Vector3 vel = cachedMotor.movement != null ? cachedMotor.movement.velocity : Vector3.zero;
            Vector3 flatVel = new Vector3(vel.x, 0f, vel.z);
            float speedSq = flatVel.sqrMagnitude;
            if (speedSq < 0.06f)
            {
                Vector3 inputDir = cachedMotor.inputMoveDirection;
                inputDir.y = 0f;
                if (inputDir.sqrMagnitude < 0.04f)
                {
                    return;
                }

                float baseSpeed = cachedMotor.movement != null && cachedMotor.movement.maxForwardSpeed > 0.5f
                    ? cachedMotor.movement.maxForwardSpeed
                    : 4.5f;
                flatVel = inputDir.normalized * baseSpeed;
                speedSq = flatVel.sqrMagnitude;
            }

            // ON = 2.4x speed, TURBO = 3.5x speed!
            float multiplier = mode == 2 ? 3.5f : 2.4f;
            Vector3 extra = flatVel * (multiplier - 1f);
            float maxExtra = mode == 2 ? 26f : 15f;
            float mag = extra.magnitude;
            if (mag > maxExtra)
            {
                extra = (extra / mag) * maxExtra;
            }

            Vector3 step = extra * dt;
            if (cachedCc.isGrounded)
            {
                step.y = -1.2f * dt;
            }

            cachedCc.Move(step);

            if (WeaponDestruction.Active != null && mode == 2 && speedSq > 2.5f)
            {
                WeaponDestruction.Active.AddCameraShake(0.055f);
            }
        }

        private void ComputeLocalPlayerButtPose(Transform localPlayer, out Vector3 basePos, out Quaternion rot)
        {
            Camera cam = FindCamera(localPlayer);
            Vector3 fwd = cam != null ? cam.transform.forward : localPlayer.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
            fwd.Normalize();

            Vector3 intoDir = (fwd + Vector3.up * 0.25f).normalized;
            Vector3 pelvis = localPlayer.position + Vector3.up * 0.55f;
            basePos = pelvis - intoDir * 0.20f;
            rot = Quaternion.FromToRotation(Vector3.up, intoDir);
        }

        private void DetachAndDrop(Transform localPlayer, bool publish)
        {
            ClearRoamerBoost();

            Vector3 dropPos = root != null ? root.transform.position : (localPlayer.position + Vector3.up * 0.8f);
            Vector3 popVel = Vector3.up * 1.4f;
            if (localBoosted)
            {
                Camera cam = FindCamera(localPlayer);
                Vector3 fwd = cam != null ? cam.transform.forward : localPlayer.forward;
                fwd.y = 0f;
                if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
                fwd.Normalize();
                dropPos = localPlayer.position + fwd * 0.72f + Vector3.up * 0.85f;
                popVel = fwd * 1.6f + Vector3.up * 1.2f;
            }

            SetState(mode, TargetNone, 0, publish);
            EnsureAttachedPhysics(false);

            if (root != null)
            {
                root.transform.parent = null;
                root.transform.localScale = Vector3.one;
                root.transform.position = dropPos;
                root.transform.rotation = Quaternion.identity;
            }

            if (body != null && !body.isKinematic)
            {
                body.velocity = popVel;
                body.angularVelocity = UnityEngine.Random.insideUnitSphere * 3f;
                body.WakeUp();
            }
        }

        private void ReleaseFromLocalHand(Transform localPlayer)
        {
            if (root == null) return;

            Transform hand = localPlayer != null ? localPlayer.Find(HandPath) : null;
            if (hand != null)
            {
                // Tell MSC's PickUp FSM to execute its native "Drop part" transition ("PROCEED Drop")
                // BEFORE touching PickedObject so the hand returns cleanly to "Look for object" and never locks out pickups!
                PlayMakerFSM[] fsms = hand.GetComponents<PlayMakerFSM>();
                for (int i = 0; i < fsms.Length; i++)
                {
                    PlayMakerFSM fsm = fsms[i];
                    if (fsm == null || fsm.FsmVariables == null) continue;
                    FsmGameObject picked = fsm.FsmVariables.FindFsmGameObject("PickedObject");
                    bool holdingThis = (picked != null && picked.Value == root)
                        || (isHeld && string.Equals(fsm.FsmName, "PickUp", StringComparison.OrdinalIgnoreCase)
                            && (fsm.ActiveStateName == "Part picked" || fsm.ActiveStateName == "Item picked"));
                    if (holdingThis)
                    {
                        fsm.SendEvent("PROCEED Drop");
                    }
                }

                if (body != null)
                {
                    Joint[] joints = hand.GetComponents<Joint>();
                    for (int i = 0; i < joints.Length; i++)
                    {
                        // Disconnect cleanly without destroying MSC's permanent hand Joint!
                        if (joints[i] != null && joints[i].connectedBody == body)
                        {
                            joints[i].connectedBody = null;
                        }
                    }
                }
            }

            if (root.transform.parent != null)
            {
                root.transform.parent = null;
            }
        }

        private void EnsureAttachedPhysics(bool attached)
        {
            if (root == null) return;

            if (attached)
            {
                if (root.transform.parent != null) root.transform.parent = null;
                if (root.transform.localScale != Vector3.one) root.transform.localScale = Vector3.one;
                if (root.layer != 0) root.layer = 0;
                if (baseCol != null && baseCol.enabled) baseCol.enabled = false;
                if (shaftCol != null && shaftCol.enabled) shaftCol.enabled = false;
                if (body != null)
                {
                    if (!body.isKinematic)
                    {
                        body.velocity = Vector3.zero;
                        body.angularVelocity = Vector3.zero;
                        body.isKinematic = true;
                    }
                    body.useGravity = false;
                }
            }
            else
            {
                SetVisualVisible(true);
                root.layer = PickableLayer;
                root.tag = "PART";
                if (baseCol != null && !baseCol.enabled) baseCol.enabled = true;
                if (shaftCol != null && !shaftCol.enabled) shaftCol.enabled = true;
                if (body != null)
                {
                    if (body.isKinematic) body.isKinematic = false;
                    body.useGravity = true;
                }
            }
        }

        private void SetVisualVisible(bool visible)
        {
            if (visual != null && visual.gameObject.activeSelf != visible)
            {
                visual.gameObject.SetActive(visible);
            }
        }

        private void ClearRoamerBoost()
        {
            if (boostedRoamerSlot >= 0 && roamingNpcs != null)
            {
                roamingNpcs.SetRoamerButtBoost(boostedRoamerSlot, false, false);
            }

            boostedRoamerSlot = -1;
        }

        private int GetLocalPlayerId()
        {
            if (manager != null && manager.Session != null && manager.Session.State == SessionState.Connected)
            {
                return manager.Session.LocalPlayerId;
            }

            return SoloLocalId;
        }

        private void TrySpawnInHouse()
        {
            Vector3 at;
            if (!TryFindSpawnPoint(out at))
            {
                return;
            }

            spawnPosition = at;

            root = new GameObject("pink dildo(itemx)");
            root.tag = "PART";
            root.layer = PickableLayer;
            root.transform.position = at;
            root.transform.rotation = Quaternion.identity;

            baseCol = root.AddComponent<BoxCollider>();
            baseCol.center = new Vector3(0f, 0.016f, 0f);
            baseCol.size = new Vector3(0.092f, 0.032f, 0.092f);

            shaftCol = root.AddComponent<CapsuleCollider>();
            shaftCol.center = new Vector3(0f, 0.134f, 0.014f);
            shaftCol.radius = 0.036f;
            shaftCol.height = 0.264f;

            body = root.AddComponent<Rigidbody>();
            body.mass = 0.48f;
            body.drag = 0.65f;
            body.angularDrag = 1.25f;
            body.collisionDetectionMode = CollisionDetectionMode.Continuous;

            var visGo = new GameObject("Visual");
            visGo.layer = PickableLayer;
            visGo.transform.parent = root.transform;
            visGo.transform.localPosition = Vector3.zero;
            visGo.transform.localRotation = Quaternion.identity;
            visual = visGo.transform;

            SsmAsset asset = MeshBundle.Load(ModelResourceName);
            if (asset != null && asset.Parts != null && asset.Parts.Length > 0)
            {
                Material siliconeMat = CreatePinkSiliconeMaterial(new Color(0.99f, 0.28f, 0.60f, 1f));
                Material lobeMat = CreatePinkSiliconeMaterial(new Color(0.95f, 0.24f, 0.56f, 1f));
                Dictionary<string, Transform> parts = MeshBundle.InstantiateAll(asset, visual, true, null);
                foreach (KeyValuePair<string, Transform> kv in parts)
                {
                    if (kv.Value == null) continue;
                    kv.Value.gameObject.layer = PickableLayer;
                    Renderer r = kv.Value.GetComponent<Renderer>();
                    if (r == null) continue;

                    if (kv.Key == "silicone_body")
                    {
                        r.sharedMaterial = siliconeMat;
                    }
                    else if (kv.Key == "base_lobes")
                    {
                        r.sharedMaterial = lobeMat;
                    }
                    else if (kv.Key == "power_led")
                    {
                        ledRenderer = r;
                        ledMat = new Material(MeshBundle.UnlitShader);
                        ledMat.color = new Color(0.25f, 0.16f, 0.20f, 1f);
                        ledRenderer.material = ledMat;
                    }
                }
            }
            else
            {
                var bodyGo = new GameObject("SiliconeBody");
                bodyGo.layer = PickableLayer;
                bodyGo.transform.parent = visual;
                bodyGo.transform.localPosition = Vector3.zero;
                bodyGo.transform.localRotation = Quaternion.identity;
                MeshFilter mf = bodyGo.AddComponent<MeshFilter>();
                mf.sharedMesh = BuildRevolvedMesh();
                MeshRenderer mr = bodyGo.AddComponent<MeshRenderer>();
                mr.material = CreatePinkSiliconeMaterial(new Color(0.99f, 0.28f, 0.60f, 1f));

                GameObject led = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                led.name = "PowerLed";
                led.layer = PickableLayer;
                Collider ledCol = led.GetComponent<Collider>();
                if (ledCol != null) UnityEngine.Object.Destroy(ledCol);
                led.transform.parent = visual;
                led.transform.localPosition = new Vector3(0f, 0.023f, 0.036f);
                led.transform.localScale = new Vector3(0.008f, 0.008f, 0.008f);
                ledRenderer = led.GetComponent<Renderer>();
                ledMat = new Material(MeshBundle.UnlitShader);
                ledMat.color = new Color(0.25f, 0.16f, 0.20f, 1f);
                ledRenderer.material = ledMat;
            }

            var lightGo = new GameObject("LedGlow");
            lightGo.transform.parent = visual;
            lightGo.transform.localPosition = new Vector3(0f, 0.028f, 0.055f);
            ledLight = lightGo.AddComponent<Light>();
            ledLight.type = LightType.Point;
            ledLight.color = new Color(1.0f, 0.25f, 0.65f);
            ledLight.range = 0.65f;
            ledLight.intensity = 0f;
            ledLight.enabled = false;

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

        private void SetState(int newMode, int newKind, int newId, bool publish)
        {
            mode = Mathf.Clamp(newMode, 0, 2);
            targetKind = newKind;
            targetId = newId;
            toggleSeq++;

            if (targetKind == TargetNone)
            {
                ClearRoamerBoost();
                EnsureAttachedPhysics(false);
            }
            else
            {
                EnsureAttachedPhysics(true);
            }

            if (buzzSource != null)
            {
                AudioClip click = WeaponAudio.DryClick;
                if (click != null)
                {
                    buzzSource.PlayOneShot(click, 0.55f);
                }
            }

            ApplyModeVisualsAndAudio();

            if (publish && currentTallies != null && manager.Session != null && manager.Session.State == SessionState.Connected)
            {
                currentTallies.Set(TallyKey, new[] { mode, toggleSeq, targetKind, targetId });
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
            float ampPos = mode == 2 ? 0.0052f : 0.0026f;
            float ampRot = mode == 2 ? 5.6f : 2.8f;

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
                ledLight.intensity = (mode == 2 ? 1.25f : 0.70f) * pulse;
            }

            if (buzzSource != null)
            {
                bool mutedGrip = isHeld || localBoosted;
                float targetVol = mode == 2 ? (mutedGrip ? 0.55f : 0.78f) : (mutedGrip ? 0.36f : 0.52f);
                buzzSource.volume = Mathf.Lerp(buzzSource.volume, targetVol, dt * 8f);
            }

            if (targetKind == TargetNone && !isHeld && body != null && !body.isKinematic)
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
            Camera cam = FindCamera(localPlayer);
            if (cam == null) return false;

            Vector3 toProp = (root.transform.position + Vector3.up * 0.12f) - cam.transform.position;
            float distSq = toProp.sqrMagnitude;
            if (distSq > (InteractRange + 0.6f) * (InteractRange + 0.6f))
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

            // Forgiving cone check so buzzing/moving props are still super easy to interact with up close.
            if (distSq < InteractRange * InteractRange && distSq > 0.0001f)
            {
                float dot = Vector3.Dot(cam.transform.forward, toProp / Mathf.Sqrt(distSq));
                if (dot >= 0.94f)
                {
                    return true;
                }
            }

            return false;
        }

        private static Camera FindCamera(Transform localPlayer)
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
                    pos = new Vector3(b.center.x, b.max.y + 0.04f, b.center.z);
                    return true;
                }

                Renderer rend = anchor.GetComponent<Renderer>();
                if (rend != null)
                {
                    Bounds b = rend.bounds;
                    pos = new Vector3(b.center.x, b.max.y + 0.04f, b.center.z);
                    return true;
                }
            }

            pos = Vector3.zero;
            return false;
        }

        private static Material CreatePinkSiliconeMaterial(Color tint)
        {
            Shader sh = Shader.Find("Legacy Shaders/Specular")
                ?? Shader.Find("Specular")
                ?? Shader.Find("Legacy Shaders/Diffuse")
                ?? Shader.Find("Diffuse")
                ?? MeshBundle.UnlitShader;
            var mat = new Material(sh);
            mat.color = tint;
            if (mat.HasProperty("_SpecColor"))
            {
                mat.SetColor("_SpecColor", new Color(1.0f, 0.86f, 0.94f, 1f));
            }
            if (mat.HasProperty("_Shininess"))
            {
                mat.SetFloat("_Shininess", 0.72f);
            }

            return mat;
        }

        private static Mesh BuildRevolvedMesh()
        {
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
            const int length = sampleRate;
            var data = new float[length];
            for (int i = 0; i < length; i++)
            {
                float t = i / (float)sampleRate;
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
            if (Cursor.visible || root == null)
            {
                return;
            }

            if (!lookingOrHolding && !localBoosted && !canPullFromOther)
            {
                return;
            }

            EnsureHudStyles();

            if (localBoosted)
            {
                float bw = 310f;
                float bh = 46f;
                float bx = (Screen.width - bw) * 0.5f;
                float by = Screen.height - 116f;
                GUI.DrawTexture(new Rect(bx, by, bw, bh), hudDarkTex);
                GUI.DrawTexture(new Rect(bx, by, bw, 3f), hudPinkTex);
                string title = mode == 2 ? "TURBO BUTT BOOST! (3.5x SPEED)" : "BUTT BOOST ACTIVE! (2.4x SPEED)";
                GUI.Label(new Rect(bx, by + 5f, bw, 20f), title, boostTitleStyle);
                GUI.Label(new Rect(bx, by + 24f, bw, 18f), "[E] PULL OUT   |   [F] TOGGLE TURBO", boostSubStyle);
                return;
            }

            string label;
            if (canPullFromOther)
            {
                label = "[E] PULL DILDO OUT   |   [F] TOGGLE TURBO";
            }
            else if (isHeld)
            {
                if (hoverTargetKind == TargetPlayer && !string.IsNullOrEmpty(hoverTargetName))
                {
                    label = "[E] STICK IN " + hoverTargetName.ToUpperInvariant() + "'S BUTT   |   [V] OWN BUTT   |   [F] VIBRATE";
                }
                else if (hoverTargetKind == TargetRoamer)
                {
                    label = "[E] STICK IN NPC'S BUTT   |   [V] OWN BUTT   |   [F] VIBRATE";
                }
                else
                {
                    string vtxt = mode == 0 ? "ON" : (mode == 1 ? "TURBO" : "OFF");
                    label = "[E] STICK UP YOUR BUTT (SPEED BOOST)   |   [F] VIBRATE (" + vtxt + ")";
                }
            }
            else
            {
                string vtxt = mode == 0 ? "ON" : (mode == 1 ? "TURBO" : "OFF");
                label = "[E] STICK UP YOUR BUTT (SPEED BOOST)   |   [F] VIBRATE (" + vtxt + ")   |   [LMB] PICK UP";
            }

            float w = 540f;
            float h = 28f;
            var rect = new Rect((Screen.width - w) * 0.5f, Screen.height * 0.62f, w, h);
            GUI.DrawTexture(rect, hudDarkTex);
            GUI.Label(rect, label, promptStyle);
        }

        private void EnsureHudStyles()
        {
            if (hudDarkTex == null)
            {
                hudDarkTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                hudDarkTex.SetPixel(0, 0, new Color(0.06f, 0.06f, 0.08f, 0.80f));
                hudDarkTex.Apply();

                hudPinkTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                hudPinkTex.SetPixel(0, 0, new Color(1.0f, 0.28f, 0.62f, 0.95f));
                hudPinkTex.Apply();

                promptStyle = new GUIStyle(GUI.skin.label);
                promptStyle.fontSize = 13;
                promptStyle.fontStyle = FontStyle.Bold;
                promptStyle.alignment = TextAnchor.MiddleCenter;
                promptStyle.normal.textColor = new Color(1.0f, 0.62f, 0.82f);

                boostTitleStyle = new GUIStyle(promptStyle);
                boostTitleStyle.fontSize = 13;
                boostTitleStyle.normal.textColor = new Color(1.0f, 0.45f, 0.78f);

                boostSubStyle = new GUIStyle(GUI.skin.label);
                boostSubStyle.fontSize = 10;
                boostSubStyle.alignment = TextAnchor.MiddleCenter;
                boostSubStyle.normal.textColor = new Color(0.88f, 0.88f, 0.90f);
            }
        }

        private void ResetHudFlags()
        {
            lookingOrHolding = false;
            isHeld = false;
            localBoosted = false;
            canPullFromOther = false;
            hoverTargetKind = TargetNone;
            hoverTargetId = 0;
            hoverTargetName = null;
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
                if (values.Length >= 4)
                {
                    targetKind = values[2];
                    targetId = values[3];
                }

                if (targetKind == TargetNone)
                {
                    ClearRoamerBoost();
                    EnsureAttachedPhysics(false);
                }
                else
                {
                    EnsureAttachedPhysics(true);
                }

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
            baseCol = null;
            shaftCol = null;
            buzzSource = null;
            ledRenderer = null;
            ledLight = null;
            if (ledMat != null) { UnityEngine.Object.Destroy(ledMat); ledMat = null; }
            if (buzzClip != null) { UnityEngine.Object.Destroy(buzzClip); buzzClip = null; }
        }

        public void Dispose()
        {
            ClearRoamerBoost();
            if (currentTallies != null)
            {
                currentTallies.StateWanted -= OnTallyState;
                currentTallies = null;
            }

            DestroyProp();
            if (hudDarkTex != null) { UnityEngine.Object.Destroy(hudDarkTex); hudDarkTex = null; }
            if (hudPinkTex != null) { UnityEngine.Object.Destroy(hudPinkTex); hudPinkTex = null; }
        }
    }
}
