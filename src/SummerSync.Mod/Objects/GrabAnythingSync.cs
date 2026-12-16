using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using MSCLoader;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.World;
using SummerSync.Unity.Vehicles;
using SummerSync.Unity.World;
using UnityEngine;

namespace SummerSync.Unity.Objects
{
    /// <summary>
    /// Multiplayer support for GrabAnything.dll that works even when other players do not have GrabAnything installed.
    ///
    /// - On a machine with GrabAnything.dll loaded: detects the currently grabbed/hovered/locked object via reflection
    ///   without depending on obfuscated field names, hands tracked vehicles and loose items to VehiclePresenter /
    ///   ObjectPresenter so ownership and smooth 60Hz replication transfer immediately, and streams arbitrary world
    ///   objects (furniture, trees, static props, buildings, etc.) plus mid-air lock states via <see cref="TallyReplication"/>
    ///   using <see cref="GrabWire"/>.
    /// - On every machine (with or without GrabAnything.dll): listens for "ga/&lt;hash&gt;" tallies, resolves the matching
    ///   scene transform by deterministic hierarchy path hash, and smoothly applies movement, locks, and throws.
    /// </summary>
    internal sealed class GrabAnythingSync
    {
        private const double SendInterval = 0.066;
        private const float MoveThresholdSq = 0.01f * 0.01f;
        private const float AngleThreshold = 1.5f;
        private const float RestSpeedSq = 0.04f * 0.04f;
        private const double RestHoldSeconds = 0.6;
        private const double MaxFlySeconds = 12.0;
        private const float SmoothSpeed = 16f;
        private const float SnapDistanceSq = 12f * 12f;

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly VehiclePresenter vehicles;
        private readonly ObjectPresenter objects;

        // Reflection handles for GrabAnything.dll (null if not installed on this machine).
        private bool modSearched;
        private Mod grabMod;
        private FieldInfo rbField;
        private FieldInfo parentField;
        private FieldInfo createItemField;
        private PropertyInfo createdItemsProperty;
        private PropertyInfo gaGoProperty;
        private FieldInfo[] goFields = new FieldInfo[0];

        // GrabAnything's created-items list (duplicates and primitives), watched for new clones made here.
        private bool createdSeeded;
        private readonly HashSet<int> seenCreated = new HashSet<int>();

        // Session & world state.
        private TallyReplication current;
        private Transform player;
        private int generation;

        // Path/hash cache for objects observed locally (instance ID -> hash) and lazy reverse index (hash -> Transform).
        private readonly Dictionary<int, ulong> knownHashes = new Dictionary<int, ulong>();
        private readonly Dictionary<ulong, Transform> sceneIndex = new Dictionary<ulong, Transform>();
        private bool sceneIndexed;
        private GameObject[] lastFieldValues = new GameObject[0];
        private GameObject lastHoveredGo;
        private Rigidbody lastHoveredRb;
        private ulong lastHoveredHash;
        private bool lastHoveredLocked;

        // Local GrabAnything tracking.
        private GameObject activeGrab;
        private Rigidbody activeGrabRb;
        private ulong activeGrabHash;
        private bool activeGrabTracked;
        private double activeLastSent;
        private Vector3 activeLastPos;
        private Quaternion activeLastRot;

        private readonly Dictionary<ulong, LocalLocked> localLocked = new Dictionary<ulong, LocalLocked>();
        private readonly Dictionary<ulong, LocalFlying> localFlying = new Dictionary<ulong, LocalFlying>();

        // Remote GrabAnything state (applied on all players, including those without GrabAnything.dll).
        private readonly Dictionary<ulong, RemoteObject> remoteObjects = new Dictionary<ulong, RemoteObject>();
        private readonly Dictionary<ulong, GrabState> pendingRemotes = new Dictionary<ulong, GrabState>();
        private bool pendingRetryAllowed;
        private double nextPendingRetry;

        /// <summary>Set by the driver after both presenters exist: sends duplicate spawns to the other players.</summary>
        internal ModSpawnSync Spawns { get; set; }

        public GrabAnythingSync(Logger log, NetworkManager manager, VehiclePresenter vehicles, ObjectPresenter objects)
        {
            this.log = log;
            this.manager = manager;
            this.vehicles = vehicles;
            this.objects = objects;
        }

        public void LateUpdate(double now, Transform localPlayer)
        {
            TallyReplication tallies = manager.Tallies;
            if (tallies != current)
            {
                if (current != null)
                {
                    current.StateWanted -= OnStateWanted;
                }

                current = tallies;
                remoteObjects.Clear();
                pendingRemotes.Clear();
                localLocked.Clear();
                localFlying.Clear();
                if (current != null)
                {
                    current.StateWanted += OnStateWanted;
                    current.RequestAll();
                }
            }

            if (localPlayer != player)
            {
                ResetWorld();
                player = localPlayer;
            }

            if (player == null)
            {
                return;
            }

            FindGrabAnythingMod();

            bool connected = current != null && manager.Session != null && manager.Session.State == SessionState.Connected;
            if (grabMod != null)
            {
                UpdateLocalGrab(now, connected);
                WatchCreatedItems(connected);
            }
            else
            {
                vehicles.SetGrabbed(null);
                objects.SetGrabbed(null);
            }

            if (connected)
            {
                UpdatePendingRemotes(now);
                UpdateRemoteObjects(Time.deltaTime);
            }
        }

        private void ResetWorld()
        {
            vehicles.SetGrabbed(null);
            objects.SetGrabbed(null);
            knownHashes.Clear();
            sceneIndex.Clear();
            sceneIndexed = false;
            activeGrab = null;
            activeGrabRb = null;
            activeGrabHash = 0UL;
            activeGrabTracked = false;
            lastHoveredGo = null;
            lastHoveredRb = null;
            lastHoveredHash = 0UL;
            lastHoveredLocked = false;
            for (int i = 0; i < lastFieldValues.Length; i++)
            {
                lastFieldValues[i] = null;
            }

            localLocked.Clear();
            localFlying.Clear();
            remoteObjects.Clear();
            pendingRemotes.Clear();
            pendingRetryAllowed = false;
            createdSeeded = false;
            seenCreated.Clear();
        }

        private void FindGrabAnythingMod()
        {
            if (modSearched)
            {
                return;
            }

            modSearched = true;
            try
            {
                List<Mod> loaded = ModLoader.LoadedMods;
                if (loaded == null)
                {
                    return;
                }

                for (int i = 0; i < loaded.Count; i++)
                {
                    Mod mod = loaded[i];
                    if (mod == null)
                    {
                        continue;
                    }

                    Type type = mod.GetType();
                    if (type.Name == "GrabAnything" || string.Equals(mod.ID, "GrabAnything", StringComparison.OrdinalIgnoreCase))
                    {
                        grabMod = mod;
                        BindGrabAnythingFields(type);
                        log.Info(
                            LogCategory.Authority,
                            "GrabAnything detected (" + type.FullName + "): grabbed objects, locks and throws will sync to everyone in the session (including players without GrabAnything).");
                        return;
                    }
                }
            }
            catch (Exception exception)
            {
                log.Warning(LogCategory.Authority, "Inspecting GrabAnything failed; GrabAnything sync will stay in receive-only mode. " + exception.Message);
            }
        }

        private void BindGrabAnythingFields(Type type)
        {
            var gos = new List<FieldInfo>();
            FieldInfo[] fields = type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
            for (int i = 0; i < fields.Length; i++)
            {
                FieldInfo field = fields[i];
                if (field.FieldType == typeof(Rigidbody) && rbField == null)
                {
                    rbField = field;
                }
                else if (field.FieldType == typeof(Transform) && parentField == null)
                {
                    parentField = field;
                }
                else if (field.FieldType == typeof(GameObject))
                {
                    gos.Add(field);
                }
                else if (field.FieldType.Name == "CreateItem" && createItemField == null)
                {
                    createItemField = field;
                    createdItemsProperty = field.FieldType.GetProperty("CreatedItems", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                }
            }

            goFields = gos.ToArray();
            lastFieldValues = new GameObject[goFields.Length];
        }

        // GrabAnything adds every clone it makes (and every primitive it creates) to CreateItem.CreatedItems. Watch
        // that list for newly made clones and tell the other players which scene template to instantiate.
        private void WatchCreatedItems(bool connected)
        {
            if (createItemField == null || createdItemsProperty == null)
            {
                return;
            }

            object createItem = createItemField.GetValue(grabMod);
            if (createItem == null)
            {
                return;
            }

            IList items = createdItemsProperty.GetValue(createItem, null) as IList;
            if (items == null)
            {
                return;
            }

            if (!createdSeeded)
            {
                createdSeeded = true;
                for (int i = 0; i < items.Count; i++)
                {
                    GameObject existing = CreatedGo(items[i]);
                    if (existing != null)
                    {
                        seenCreated.Add(existing.GetInstanceID());
                    }
                }

                return;
            }

            for (int i = 0; i < items.Count; i++)
            {
                object entry = items[i];
                GameObject clone = CreatedGo(entry);
                if (clone == null)
                {
                    continue;
                }

                int id = clone.GetInstanceID();
                if (!seenCreated.Add(id))
                {
                    continue;
                }

                if (!connected || clone.name.IndexOf("(Clone)", StringComparison.Ordinal) < 0)
                {
                    continue;
                }

                GameObject source = FindDuplicateSource(clone);
                if (source == null)
                {
                    continue;
                }

                ulong templateHash = EnsureHash(source.transform, null);
                if (templateHash == 0UL)
                {
                    continue;
                }

                if (Spawns != null)
                {
                    Spawns.SendLocal(templateHash, clone.transform.position, clone.transform.rotation, ModSpawnKind.GrabAnythingDuplicate, clone);
                }
                else
                {
                    RegisterSpawnedTemplate(clone, templateHash);
                }
            }
        }

        private GameObject CreatedGo(object entry)
        {
            if (entry == null)
            {
                return null;
            }

            if (gaGoProperty == null || gaGoProperty.DeclaringType != entry.GetType())
            {
                gaGoProperty = entry.GetType().GetProperty("Go", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }

            return gaGoProperty == null ? null : gaGoProperty.GetValue(entry, null) as GameObject;
        }

        private GameObject FindDuplicateSource(GameObject clone)
        {
            if (clone == null || player == null)
            {
                return null;
            }

            string cloneBase = StripClone(clone.name);
            Vector3 at = clone.transform.position;
            GameObject best = null;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < goFields.Length; i++)
            {
                GameObject candidate = goFields[i].GetValue(grabMod) as GameObject;
                if (candidate == null || candidate == clone || candidate == player.gameObject || IsPlayerRigPart(candidate))
                {
                    continue;
                }

                if (StripClone(candidate.name) != cloneBase)
                {
                    continue;
                }

                float distance = (candidate.transform.position - at).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = candidate;
                }
            }

            return best;
        }

        private static string StripClone(string name)
        {
            if (name == null)
            {
                return string.Empty;
            }

            const string suffix = "(Clone)";
            while (name.EndsWith(suffix, StringComparison.Ordinal))
            {
                name = name.Substring(0, name.Length - suffix.Length);
            }

            return name;
        }

        internal ulong HashTemplate(Transform template)
        {
            return template == null ? 0UL : EnsureHash(template, null);
        }

        internal Transform ResolveTemplate(ulong hash)
        {
            return ResolveByHash(hash);
        }

        internal void RegisterSpawnedTemplate(GameObject clone, ulong templateHash)
        {
            if (clone != null && templateHash != 0UL)
            {
                knownHashes[clone.GetInstanceID()] = templateHash;
            }
        }

        private static bool IsPlayerRigPart(GameObject go)
        {
            string name = go.name;
            if (name == "FPSCamera" || name == "PLAYER" || name == "Pivot" || name == "AnimPivot" || name == "Camera" || name == "Hand")
            {
                return true;
            }

            return go.GetComponent<Camera>() != null;
        }

        private void UpdateLocalGrab(double now, bool connected)
        {
            GameObject grabbed = null;
            Rigidbody heldRb = rbField == null ? null : rbField.GetValue(grabMod) as Rigidbody;

            int primaryCount = goFields.Length < 2 ? goFields.Length : 2;
            for (int i = 0; i < primaryCount; i++)
            {
                GameObject go = goFields[i].GetValue(grabMod) as GameObject;
                if (go == null)
                {
                    lastFieldValues[i] = null;
                    continue;
                }

                if (go == player.gameObject || IsPlayerRigPart(go))
                {
                    continue;
                }

                // GrabAnything parents the currently grabbed object under FPSCamera (under PLAYER).
                if (go.transform.IsChildOf(player))
                {
                    if (grabbed == null || (heldRb != null && go.GetComponent<Rigidbody>() == heldRb))
                    {
                        grabbed = go;
                    }
                }
                else if (go != lastFieldValues[i])
                {
                    // Only cache path/hash once when a field changes to a new GameObject (zero work on steady frames).
                    lastFieldValues[i] = go;
                    ulong hash = EnsureHash(go.transform, null);
                    if (i == 1)
                    {
                        lastHoveredGo = go;
                        lastHoveredRb = go.GetComponent<Rigidbody>();
                        lastHoveredHash = hash;
                        lastHoveredLocked = lastHoveredRb != null && lastHoveredRb.isKinematic && !lastHoveredRb.useGravity;
                    }
                }
            }

            if (grabbed == null && heldRb != null)
            {
                for (int i = 2; i < goFields.Length; i++)
                {
                    GameObject go = goFields[i].GetValue(grabMod) as GameObject;
                    if (go != null && go != player.gameObject && !IsPlayerRigPart(go) && go.transform.IsChildOf(player) && go.GetComponent<Rigidbody>() == heldRb)
                    {
                        grabbed = go;
                        break;
                    }
                }
            }

            // Watch only the single currently hovered object's cached Rigidbody for unlock transitions (zero GetComponent/allocations).
            if (connected && lastHoveredGo != null && lastHoveredRb != null && lastHoveredHash != 0UL)
            {
                bool nowLocked = lastHoveredRb.isKinematic && !lastHoveredRb.useGravity;
                if (nowLocked != lastHoveredLocked)
                {
                    lastHoveredLocked = nowLocked;
                    if (!nowLocked && localLocked.Remove(lastHoveredHash))
                    {
                        bool isVehicle = vehicles.Tracks(lastHoveredRb);
                        bool isLoose = !isVehicle && objects.Tracks(lastHoveredRb);
                        bool isTracked = isVehicle || isLoose;
                        if (isVehicle) vehicles.SetGrabLocked(lastHoveredRb, false);
                        else if (isLoose) objects.SetGrabLocked(lastHoveredRb, false);
                        SendState(lastHoveredHash, lastHoveredGo.transform, lastHoveredRb, GrabFlags.Dynamic | (isTracked ? GrabFlags.TrackedBody : GrabFlags.None));
                    }
                }
            }

            // Fallback: if heldRb itself is currently parented under the player (and not part of the player rig).
            if (grabbed == null && heldRb != null && heldRb.transform.IsChildOf(player) && !IsPlayerRigPart(heldRb.gameObject))
            {
                grabbed = heldRb.gameObject;
            }

            if (grabbed != activeGrab)
            {
                if (activeGrab != null)
                {
                    OnLocalRelease(now, connected);
                }

                activeGrab = grabbed;
                activeGrabRb = grabbed == null ? null : grabbed.GetComponent<Rigidbody>();
                activeGrabHash = 0UL;
                activeGrabTracked = false;

                if (activeGrab != null)
                {
                    Transform savedParent = parentField == null ? null : parentField.GetValue(grabMod) as Transform;
                    OnLocalGrabStart(savedParent, now, connected);
                }
            }

            if (activeGrab != null)
            {
                Rigidbody rb = activeGrabRb != null ? activeGrabRb : activeGrab.GetComponent<Rigidbody>();
                activeGrabRb = rb;
                bool isVehicle = vehicles.Tracks(rb);
                bool isLoose = !isVehicle && objects.Tracks(rb);
                activeGrabTracked = isVehicle || isLoose;

                vehicles.SetGrabbed(isVehicle ? rb : null);
                objects.SetGrabbed(isLoose ? rb : null);

                if (connected && !activeGrabTracked && activeGrabHash != 0UL)
                {
                    MaybeSendHeld(now);
                }
            }
            else
            {
                vehicles.SetGrabbed(null);
                objects.SetGrabbed(null);
            }

            if (connected)
            {
                if (localLocked.Count > 0)
                {
                    UpdateLocalLocked(now);
                }

                if (localFlying.Count > 0)
                {
                    UpdateLocalFlying(now);
                }
            }
        }

        private void OnLocalGrabStart(Transform savedParent, double now, bool connected)
        {
            Transform originalParent = savedParent != null
                && savedParent != activeGrab.transform
                && !savedParent.IsChildOf(activeGrab.transform)
                && !savedParent.IsChildOf(player)
                ? savedParent
                : null;
            activeGrabHash = EnsureHash(activeGrab.transform, originalParent);

            Rigidbody rb = activeGrabRb;
            bool isVehicle = vehicles.Tracks(rb);
            bool isLoose = !isVehicle && objects.Tracks(rb);
            activeGrabTracked = isVehicle || isLoose;

            // If we grabbed an object that was previously locked or flying or remotely controlled, clear those states.
            localLocked.Remove(activeGrabHash);
            localFlying.Remove(activeGrabHash);
            remoteObjects.Remove(activeGrabHash);
            if (isVehicle)
            {
                vehicles.SetGrabLocked(rb, false);
            }
            else if (isLoose)
            {
                objects.SetGrabLocked(rb, false);
            }

            if (!connected || activeGrabHash == 0UL)
            {
                return;
            }

            if (activeGrabTracked)
            {
                // Tell other clients to clear any remote lock on this vehicle/loose item so Vehicle/ObjectReplication drives it.
                SendState(activeGrabHash, activeGrab.transform, rb, GrabFlags.Held | GrabFlags.TrackedBody);
            }
            else
            {
                SendState(activeGrabHash, activeGrab.transform, rb, GrabFlags.Held);
                activeLastSent = now;
                activeLastPos = activeGrab.transform.position;
                activeLastRot = activeGrab.transform.rotation;
            }
        }

        private void MaybeSendHeld(double now)
        {
            if (now - activeLastSent < SendInterval)
            {
                return;
            }

            Vector3 pos = activeGrab.transform.position;
            Quaternion rot = activeGrab.transform.rotation;
            if ((pos - activeLastPos).sqrMagnitude < MoveThresholdSq && Quaternion.Angle(rot, activeLastRot) < AngleThreshold)
            {
                return;
            }

            SendState(activeGrabHash, activeGrab.transform, activeGrabRb, GrabFlags.Held);
            activeLastSent = now;
            activeLastPos = pos;
            activeLastRot = rot;
        }

        private void OnLocalRelease(double now, bool connected)
        {
            GameObject released = activeGrab;
            Rigidbody rb = activeGrabRb != null ? activeGrabRb : (released == null ? null : released.GetComponent<Rigidbody>());
            ulong hash = activeGrabHash;
            if (released == null || hash == 0UL)
            {
                return;
            }

            bool isVehicle = vehicles.Tracks(rb);
            bool isLoose = !isVehicle && objects.Tracks(rb);
            bool isTracked = isVehicle || isLoose;
            bool isLocked = rb != null && rb.isKinematic && !rb.useGravity;

            if (isLocked)
            {
                localLocked[hash] = new LocalLocked { Transform = released.transform, Body = rb, Tracked = isTracked };
                if (isVehicle)
                {
                    vehicles.SetGrabLocked(rb, true);
                }
                else if (isLoose)
                {
                    objects.SetGrabLocked(rb, true);
                }

                if (connected)
                {
                    GrabFlags flags = GrabFlags.Locked | (isTracked ? GrabFlags.TrackedBody : GrabFlags.None);
                    SendState(hash, released.transform, rb, flags);
                }

                return;
            }

            if (isVehicle)
            {
                vehicles.SetGrabLocked(rb, false);
            }
            else if (isLoose)
            {
                objects.SetGrabLocked(rb, false);
            }

            if (!connected)
            {
                return;
            }

            if (isTracked)
            {
                SendState(hash, released.transform, rb, GrabFlags.Dynamic | GrabFlags.TrackedBody);
            }
            else
            {
                SendState(hash, released.transform, rb, GrabFlags.Dynamic);
                localFlying[hash] = new LocalFlying
                {
                    Transform = released.transform,
                    Body = rb,
                    StartedAt = now,
                    LastSent = now,
                    LastPos = released.transform.position,
                    LastRot = released.transform.rotation,
                };
            }
        }

        private void UpdateLocalLocked(double now)
        {
            if (localLocked.Count == 0)
            {
                return;
            }

            List<ulong> unlocked = null;
            foreach (KeyValuePair<ulong, LocalLocked> pair in localLocked)
            {
                LocalLocked entry = pair.Value;
                if (entry.Transform == null || entry.Body == null)
                {
                    if (unlocked == null) unlocked = new List<ulong>();
                    unlocked.Add(pair.Key);
                    continue;
                }

                if (!entry.Body.isKinematic || entry.Body.useGravity)
                {
                    if (unlocked == null) unlocked = new List<ulong>();
                    unlocked.Add(pair.Key);
                    bool isVehicle = vehicles.Tracks(entry.Body);
                    bool isLoose = !isVehicle && objects.Tracks(entry.Body);
                    bool isTracked = isVehicle || isLoose;
                    if (isVehicle) vehicles.SetGrabLocked(entry.Body, false);
                    else if (isLoose) objects.SetGrabLocked(entry.Body, false);

                    SendState(pair.Key, entry.Transform, entry.Body, GrabFlags.Dynamic | (isTracked ? GrabFlags.TrackedBody : GrabFlags.None));
                    if (!isTracked)
                    {
                        localFlying[pair.Key] = new LocalFlying
                        {
                            Transform = entry.Transform,
                            Body = entry.Body,
                            StartedAt = now,
                            LastSent = now,
                            LastPos = entry.Transform.position,
                            LastRot = entry.Transform.rotation,
                        };
                    }
                }
            }

            for (int i = 0; unlocked != null && i < unlocked.Count; i++)
            {
                localLocked.Remove(unlocked[i]);
            }
        }

        private void UpdateLocalFlying(double now)
        {
            if (localFlying.Count == 0)
            {
                return;
            }

            List<ulong> done = null;
            foreach (KeyValuePair<ulong, LocalFlying> pair in localFlying)
            {
                LocalFlying entry = pair.Value;
                if (entry.Transform == null)
                {
                    if (done == null) done = new List<ulong>();
                    done.Add(pair.Key);
                    continue;
                }

                bool moving = entry.Body != null && !entry.Body.isKinematic && !entry.Body.IsSleeping()
                    && (entry.Body.velocity.sqrMagnitude > RestSpeedSq || entry.Body.angularVelocity.sqrMagnitude > RestSpeedSq);
                if (moving)
                {
                    entry.RestSince = 0.0;
                }
                else if (entry.RestSince <= 0.0)
                {
                    entry.RestSince = now;
                }

                bool settled = (entry.RestSince > 0.0 && now - entry.RestSince >= RestHoldSeconds) || (now - entry.StartedAt >= MaxFlySeconds);
                if (settled)
                {
                    SendState(pair.Key, entry.Transform, entry.Body, GrabFlags.Dynamic);
                    if (done == null) done = new List<ulong>();
                    done.Add(pair.Key);
                    continue;
                }

                if (now - entry.LastSent >= SendInterval)
                {
                    Vector3 pos = entry.Transform.position;
                    Quaternion rot = entry.Transform.rotation;
                    if ((pos - entry.LastPos).sqrMagnitude >= MoveThresholdSq || Quaternion.Angle(rot, entry.LastRot) >= AngleThreshold)
                    {
                        SendState(pair.Key, entry.Transform, entry.Body, GrabFlags.Dynamic);
                        entry.LastSent = now;
                        entry.LastPos = pos;
                        entry.LastRot = rot;
                    }
                }
            }

            for (int i = 0; done != null && i < done.Count; i++)
            {
                localFlying.Remove(done[i]);
            }
        }

        private void SendState(ulong hash, Transform at, Rigidbody rb, GrabFlags flags)
        {
            if (current == null || manager.Session == null || manager.Session.State != SessionState.Connected)
            {
                return;
            }

            generation++;
            if (generation > 32767)
            {
                generation = 1;
            }

            Vector3 pos = at.position;
            Quaternion rot = at.rotation;
            Vector3 vel = rb != null && !rb.isKinematic ? rb.velocity : Vector3.zero;
            var state = new GrabState
            {
                Owner = manager.Session.LocalPlayerId,
                Flags = flags,
                Generation = generation,
                X = pos.x,
                Y = pos.y,
                Z = pos.z,
                QX = rot.x,
                QY = rot.y,
                QZ = rot.z,
                QW = rot.w,
                VX = vel.x,
                VY = vel.y,
                VZ = vel.z,
            };

            current.Set(GrabWire.Key(hash), GrabWire.Pack(state));
        }

        private void OnStateWanted(string key, int[] values)
        {
            ulong hash;
            GrabState state;
            if (!GrabWire.TryParseKey(key, out hash) || !GrabWire.TryUnpack(values, out state))
            {
                return;
            }

            byte me = manager.Session == null ? (byte)0 : manager.Session.LocalPlayerId;
            bool catchingUp = current != null && current.CatchingUp;
            if (!catchingUp && state.Owner == me)
            {
                return;
            }

            if (activeGrab != null && activeGrabHash == hash && state.Owner == me)
            {
                return;
            }

            Transform target = ResolveByHash(hash);
            if (target == null)
            {
                if (!pendingRemotes.ContainsKey(hash))
                {
                    pendingRetryAllowed = true;
                }

                pendingRemotes[hash] = state;
                return;
            }

            ApplyRemoteState(hash, target, state, catchingUp);
        }

        private void ApplyRemoteState(ulong hash, Transform target, GrabState state, bool snap)
        {
            pendingRemotes.Remove(hash);
            localLocked.Remove(hash);
            localFlying.Remove(hash);

            var pos = new Vector3(state.X, state.Y, state.Z);
            var rot = new Quaternion(state.QX, state.QY, state.QZ, state.QW);
            Rigidbody rb = target.GetComponent<Rigidbody>();
            bool isTracked = (state.Flags & GrabFlags.TrackedBody) != 0 || vehicles.Tracks(rb) || objects.Tracks(rb);

            if (isTracked && rb != null)
            {
                bool locked = (state.Flags & GrabFlags.Locked) != 0;
                if (vehicles.Tracks(rb))
                {
                    vehicles.SetGrabLocked(rb, locked);
                }

                if (objects.Tracks(rb))
                {
                    objects.SetGrabLocked(rb, locked);
                }

                if (locked)
                {
                    rb.isKinematic = true;
                    rb.useGravity = false;
                    target.position = pos;
                    target.rotation = rot;
                }
                else if ((state.Flags & GrabFlags.Dynamic) != 0)
                {
                    // Presenter resumes physics if this machine simulates it, or keeps following if another machine does.
                    rb.useGravity = true;
                }

                remoteObjects.Remove(hash);
                return;
            }

            // Arbitrary world object (works identically on players WITH or WITHOUT GrabAnything.dll).
            if (target.parent != null && (player == null || !target.IsChildOf(player)))
            {
                target.parent = null;
            }

            if (rb != null)
            {
                rb.isKinematic = true;
                rb.useGravity = false;
            }

            RemoteObject remote;
            if (!remoteObjects.TryGetValue(hash, out remote) || remote.Transform != target)
            {
                remote = new RemoteObject { Transform = target, Body = rb };
                remoteObjects[hash] = remote;
                snap = true;
            }

            remote.TargetPos = pos;
            remote.TargetRot = rot;
            remote.Flags = state.Flags;
            remote.Owner = state.Owner;

            if (snap || (target.position - pos).sqrMagnitude > SnapDistanceSq)
            {
                target.position = pos;
                target.rotation = rot;
            }
        }

        private void UpdatePendingRemotes(double now)
        {
            if (!pendingRetryAllowed || pendingRemotes.Count == 0 || now < nextPendingRetry)
            {
                return;
            }

            // Re-scan at most once per newly arrived unresolved hash so missing host-only objects never stall FPS.
            pendingRetryAllowed = false;
            nextPendingRetry = now + 5.0;
            RebuildSceneIndex();
            var resolved = new List<KeyValuePair<ulong, GrabState>>();
            foreach (KeyValuePair<ulong, GrabState> pair in pendingRemotes)
            {
                Transform target;
                if (sceneIndex.TryGetValue(pair.Key, out target) && target != null)
                {
                    resolved.Add(pair);
                }
            }

            for (int i = 0; i < resolved.Count; i++)
            {
                Transform target = sceneIndex[resolved[i].Key];
                ApplyRemoteState(resolved[i].Key, target, resolved[i].Value, true);
            }
        }

        private void UpdateRemoteObjects(float dt)
        {
            if (remoteObjects.Count == 0)
            {
                return;
            }

            float step = Mathf.Clamp01(dt * SmoothSpeed);
            List<ulong> gone = null;
            foreach (KeyValuePair<ulong, RemoteObject> pair in remoteObjects)
            {
                RemoteObject remote = pair.Value;
                if (remote.Transform == null)
                {
                    if (gone == null) gone = new List<ulong>();
                    gone.Add(pair.Key);
                    continue;
                }

                if (activeGrab != null && remote.Transform == activeGrab.transform)
                {
                    continue;
                }

                if (remote.Body != null && !remote.Body.isKinematic)
                {
                    remote.Body.isKinematic = true;
                    remote.Body.useGravity = false;
                }

                if ((remote.Transform.position - remote.TargetPos).sqrMagnitude > 1e-6f || Quaternion.Angle(remote.Transform.rotation, remote.TargetRot) > 0.05f)
                {
                    remote.Transform.position = Vector3.Lerp(remote.Transform.position, remote.TargetPos, step);
                    remote.Transform.rotation = Quaternion.Slerp(remote.Transform.rotation, remote.TargetRot, step);
                }
            }

            for (int i = 0; gone != null && i < gone.Count; i++)
            {
                remoteObjects.Remove(gone[i]);
            }
        }

        private Transform ResolveByHash(ulong hash)
        {
            Transform found;
            if (sceneIndex.TryGetValue(hash, out found) && found != null)
            {
                return found;
            }

            if (!sceneIndexed)
            {
                RebuildSceneIndex();
                if (sceneIndex.TryGetValue(hash, out found) && found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private void RebuildSceneIndex()
        {
            sceneIndexed = true;
            sceneIndex.Clear();
            Transform[] all = UnityEngine.Object.FindObjectsOfType<Transform>();
            var roots = new List<Transform>();
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || t.parent != null || t == player)
                {
                    continue;
                }

                if (t.name.StartsWith("Player ", StringComparison.Ordinal) && t.name.IndexOf(" (", StringComparison.Ordinal) > 0)
                {
                    continue;
                }

                roots.Add(t);
            }

            var rootCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < roots.Count; i++)
            {
                Transform root = roots[i];
                int seen;
                rootCounts.TryGetValue(root.name, out seen);
                rootCounts[root.name] = seen + 1;
                string segment = seen == 0 ? root.name : root.name + "#" + seen.ToString(System.Globalization.CultureInfo.InvariantCulture);
                IndexSubtree(root, segment);
            }
        }

        private void IndexSubtree(Transform node, string path)
        {
            ulong hash = GrabWire.HashPath(path);
            if (!sceneIndex.ContainsKey(hash))
            {
                sceneIndex[hash] = node;
            }

            int id = node.gameObject.GetInstanceID();
            if (!knownHashes.ContainsKey(id))
            {
                knownHashes[id] = hash;
            }

            int count = node.childCount;
            if (count == 0)
            {
                return;
            }

            var siblingCounts = count > 1 ? new Dictionary<string, int>(StringComparer.Ordinal) : null;
            for (int i = 0; i < count; i++)
            {
                Transform child = node.GetChild(i);
                int seen = 0;
                if (siblingCounts != null)
                {
                    siblingCounts.TryGetValue(child.name, out seen);
                    siblingCounts[child.name] = seen + 1;
                }

                string segment = seen == 0 ? child.name : child.name + "#" + seen.ToString(System.Globalization.CultureInfo.InvariantCulture);
                IndexSubtree(child, path + "/" + segment);
            }
        }

        private ulong EnsureHash(Transform node, Transform originalParent)
        {
            int id = node.gameObject.GetInstanceID();
            ulong cached;
            if (knownHashes.TryGetValue(id, out cached))
            {
                return cached;
            }

            string path = BuildPath(node, originalParent);
            ulong hash = GrabWire.HashPath(path);
            knownHashes[id] = hash;
            if (!sceneIndex.ContainsKey(hash))
            {
                sceneIndex[hash] = node;
            }

            return hash;
        }

        private string BuildPath(Transform node, Transform originalParent)
        {
            var segments = new List<string>();
            Transform currentNode = node;
            Transform parent = originalParent != null ? originalParent : node.parent;
            bool first = true;
            while (currentNode != null && segments.Count < 128)
            {
                if (player != null && currentNode == player)
                {
                    break;
                }

                int index = 0;
                if (parent != null && (!first || originalParent == null))
                {
                    int limit = currentNode.GetSiblingIndex();
                    for (int i = 0; i < limit && i < parent.childCount; i++)
                    {
                        if (parent.GetChild(i).name == currentNode.name)
                        {
                            index++;
                        }
                    }
                }

                segments.Add(index == 0 ? currentNode.name : currentNode.name + "#" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                currentNode = parent;
                parent = currentNode == null ? null : currentNode.parent;
                first = false;
            }

            segments.Reverse();
            return string.Join("/", segments.ToArray());
        }

        private sealed class LocalLocked
        {
            public Transform Transform;
            public Rigidbody Body;
            public bool Tracked;
        }

        private sealed class LocalFlying
        {
            public Transform Transform;
            public Rigidbody Body;
            public double StartedAt;
            public double LastSent;
            public double RestSince;
            public Vector3 LastPos;
            public Quaternion LastRot;
        }

        private sealed class RemoteObject
        {
            public Transform Transform;
            public Rigidbody Body;
            public Vector3 TargetPos;
            public Quaternion TargetRot;
            public GrabFlags Flags;
            public byte Owner;
        }
    }
}
