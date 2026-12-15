using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.Vehicles;
using SummerSync.Core.World;
using SummerSync.Unity.Assets;
using UnityEngine;

namespace SummerSync.Unity.Vehicles
{
    /// <summary>
    /// Spawns, tunes, customizes, and syncs the custom MSC-style Maybach S680 V12 luxury sedan.
    /// Clones FERNDALE(1630kg) for authentic MSC driving mechanics, doors, seats, and multiplayer sync,
    /// replaces visuals with our Blender-modeled Maybach body/interior/steering/monoblock wheels,
    /// and tunes the drivetrain/AWD/suspension/brakes to be absurdly fast while staying planted.
    /// </summary>
    internal sealed class MaybachSync
    {
        internal const string RootName = "MAYBACH S680(1750kg)";
        internal const string Nick = "maybach";
        internal const string SharedKey = "lakesync-maybach-1";
        private const string ModelResource = "SummerSync.models.car_maybach.ssmesh";
        private const string BaseNick = "ferndale";
        private const float FullTankLitres = 75f;

        private static readonly string[] FerndaleOwnChildren =
        {
            "RadioPivot", "LOD", "Automatic", "Exhaust", "HookFront", "HookRear",
            "StagingWheel", "FuelTank", "DriverDoors", "Bootlid", "CoG", "Windshield",
            "MESH", "wheelFL", "wheelFR", "wheelRL", "wheelRR", "GetInPivot",
            "GetInPivotSuski", "Starter", "Colliders", "DeadBody", "TrafficTrigger",
            "MassDriver", "MassPassenger",
        };

        private static readonly Color32[] UpperPaints =
        {
            new Color32(124, 20, 38, 255),  // Royal Burgundy / Champagne Gold
            new Color32(22, 52, 118, 255),  // Sapphire Blue / Champagne Gold
            new Color32(18, 82, 48, 255),   // Emerald Green / Champagne Gold
            new Color32(24, 24, 28, 255),   // Obsidian Black / Gold
            new Color32(162, 24, 26, 255),  // Crimson Red / Pearl Cream
            new Color32(34, 36, 42, 255),   // Obsidian / Silver
        };

        private static readonly Color32[] LowerPaints =
        {
            new Color32(216, 180, 114, 255), // Royal Burgundy / Champagne Gold
            new Color32(216, 180, 114, 255), // Sapphire Blue / Champagne Gold
            new Color32(214, 178, 116, 255), // Emerald Green / Champagne Gold
            new Color32(210, 170, 96, 255),  // Obsidian Black / Gold
            new Color32(234, 226, 208, 255), // Crimson Red / Pearl Cream
            new Color32(174, 176, 178, 255), // Obsidian / Silver
        };

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly VehiclePresenter vehicles;

        private TallyReplication currentTallies;
        private GameObject instance;
        private Material upperPaintMat;
        private Material lowerPaintMat;
        private int appliedPaint = -1;
        private bool registered;
        private bool spawnRequested;
        private bool teleportRequested;
        private bool despawnRequested;
        private int desiredPaint;
        private MaybachState netState;
        private bool hasNetState;
        private int appliedTeleportSeq;
        private int localTeleportSeq;
        private double nextTuneCheck;
        private bool askedTallies;

        public MaybachSync(Logger log, NetworkManager manager, VehiclePresenter vehicles)
        {
            this.log = log;
            this.manager = manager;
            this.vehicles = vehicles;

            ModRuntime.MaybachSpawnRequested += OnSpawnRequested;
            ModRuntime.MaybachTeleportRequested += OnTeleportRequested;
            ModRuntime.MaybachDespawnRequested += OnDespawnRequested;
            ModRuntime.MaybachPaintChanged += OnPaintChanged;
        }

        public bool LateUpdate(double now, Transform localPlayer)
        {
            SyncTallies();

            if (localPlayer == null)
            {
                instance = null;
                upperPaintMat = null;
                lowerPaintMat = null;
                appliedPaint = -1;
                registered = false;
                spawnRequested = false;
                teleportRequested = false;
                despawnRequested = false;
                return false;
            }

            if (currentTallies != null && manager.Session != null && manager.Session.State == SessionState.Connected
                && manager.Session.Role != SessionRole.Host && !askedTallies)
            {
                askedTallies = true;
                currentTallies.RequestAll();
            }

            desiredPaint = MaybachWire.ClampPaint(ModRuntime.MaybachPaintIndex);

            bool vehicleListChanged = false;

            // Handle local user actions from Mod Settings.
            if (despawnRequested)
            {
                despawnRequested = false;
                spawnRequested = false;
                teleportRequested = false;
                DespawnLocal();
                PublishState(false, desiredPaint, Vector3.zero, 0f, false);
                ModRuntime.SetMaybachStatus("Maybach despawned.");
                return false;
            }

            if (spawnRequested)
            {
                spawnRequested = false;
                Vector3 pos;
                float yaw;
                ComputeSpawnPose(localPlayer, out pos, out yaw);
                if (EnsureSpawned(pos, yaw, out vehicleListChanged))
                {
                    PlaceCar(instance, pos, yaw);
                    ApplyPaint(desiredPaint);
                    localTeleportSeq++;
                    appliedTeleportSeq = localTeleportSeq;
                    PublishState(true, desiredPaint, pos, yaw, true);
                    ModRuntime.SetMaybachStatus("Maybach S680 V12 spawned ahead! (1350 HP AWD)");
                }
            }
            else if (teleportRequested)
            {
                teleportRequested = false;
                Vector3 pos;
                float yaw;
                ComputeSpawnPose(localPlayer, out pos, out yaw);
                if (instance == null)
                {
                    if (EnsureSpawned(pos, yaw, out vehicleListChanged))
                    {
                        PlaceCar(instance, pos, yaw);
                        ApplyPaint(desiredPaint);
                        localTeleportSeq++;
                        appliedTeleportSeq = localTeleportSeq;
                        PublishState(true, desiredPaint, pos, yaw, true);
                        ModRuntime.SetMaybachStatus("Maybach S680 V12 spawned & brought to you.");
                    }
                }
                else
                {
                    PlaceCar(instance, pos, yaw);
                    localTeleportSeq++;
                    appliedTeleportSeq = localTeleportSeq;
                    PublishState(true, desiredPaint, pos, yaw, true);
                    ModRuntime.SetMaybachStatus("Maybach teleported ahead of you.");
                }
            }

            // Reconcile multiplayer state from host/peers.
            if (hasNetState)
            {
                if (!netState.Spawned)
                {
                    if (instance != null)
                    {
                        DespawnLocal();
                        ModRuntime.SetMaybachStatus("Maybach despawned.");
                    }
                }
                else
                {
                    if (instance == null)
                    {
                        bool created;
                        if (EnsureSpawned(new Vector3(netState.X, netState.Y, netState.Z), netState.YawDegrees, out created))
                        {
                            vehicleListChanged |= created;
                            appliedTeleportSeq = netState.TeleportSeq;
                            ApplyPaint(netState.PaintIndex);
                            ModRuntime.SetMaybachStatus("Maybach S680 V12 synced in world.");
                        }
                    }
                    else
                    {
                        if (netState.TeleportSeq != appliedTeleportSeq)
                        {
                            appliedTeleportSeq = netState.TeleportSeq;
                            PlaceCar(instance, new Vector3(netState.X, netState.Y, netState.Z), netState.YawDegrees);
                        }

                        if (appliedPaint != netState.PaintIndex)
                        {
                            ApplyPaint(netState.PaintIndex);
                        }
                    }
                }
            }

            // Live paint update if local user changes dropdown in settings.
            if (instance != null && appliedPaint != desiredPaint)
            {
                ApplyPaint(desiredPaint);
                if (IsConnected())
                {
                    PublishState(true, desiredPaint, instance.transform.position, instance.transform.eulerAngles.y, false);
                }
            }

            // Keep Maybach drivetrain tuned & downforce active while driving.
            if (instance != null && now >= nextTuneCheck)
            {
                nextTuneCheck = now + 2.0;
                MaintainMaybachTuning(instance);
            }

            ApplyHighSpeedDownforce(localPlayer);

            return vehicleListChanged;
        }

        private void ApplyHighSpeedDownforce(Transform localPlayer)
        {
            if (instance == null || localPlayer == null) return;
            if (!localPlayer.IsChildOf(instance.transform)) return;

            // Unlock key requirement so you can immediately fire up the Maybach without visiting Fleetari.
            FsmBool keyVar = FsmVariables.GlobalVariables.FindFsmBool("PlayerKeyFerndale");
            if (keyVar != null && !keyVar.Value)
            {
                keyVar.Value = true;
            }

            Rigidbody rb = instance.GetComponent<Rigidbody>();
            if (rb == null || rb.isKinematic) return;

            float speed = rb.velocity.magnitude;
            if (speed > 15f)
            {
                // Aero downforce keeps the 1350 HP V12 planted at 250-350+ km/h.
                float downforce = Mathf.Min(speed * speed * 14f, 24000f);
                rb.AddForce(-instance.transform.up * downforce, ForceMode.Force);
            }
        }

        private bool EnsureSpawned(Vector3 pos, float yaw, out bool listChanged)
        {
            listChanged = false;
            if (instance != null)
            {
                return true;
            }

            if (!registered)
            {
                VehicleDefinition def = vehicles.RegisterCopyOf(BaseNick, RootName, Nick, SharedKey);
                if (def == null)
                {
                    ModRuntime.SetMaybachStatus("Could not register Maybach (Ferndale definition missing).");
                    return false;
                }

                registered = true;
                listChanged = true;
            }

            Transform existing = VehiclePresenter.FindRoot(RootName);
            if (existing != null)
            {
                instance = existing.gameObject;
                CachePaintMaterials(instance.transform);
                return true;
            }

            VehicleDefinition baseDef = FindBaseDefinition();
            Transform donor = baseDef == null ? null : VehiclePresenter.FindRoot(baseDef.RootName);
            if (donor == null)
            {
                ModRuntime.SetMaybachStatus("Waiting for world to finish loading Ferndale...");
                return false;
            }

            try
            {
                GameObject copy = InstantiateCleanFerndale(donor);
                if (copy == null)
                {
                    ModRuntime.SetMaybachStatus("Failed to clone base chassis.");
                    return false;
                }

                copy.name = RootName;
                PlaceCar(copy, pos, yaw);
                copy.SetActive(true);

                BuildMaybachVisuals(copy.transform);
                TuneMaybachPerformance(copy);
                TopUpFuelAndResetStarter(copy.transform);

                instance = copy;
                listChanged = true;
                log.Info(LogCategory.Vehicle, "Spawned custom Maybach S680 V12 at " + pos + ".");
                return true;
            }
            catch (Exception exception)
            {
                log.Error(LogCategory.Vehicle, "Spawning Maybach failed. " + exception);
                ModRuntime.SetMaybachStatus("Maybach spawn failed: " + exception.Message);
                return false;
            }
        }

        private void BuildMaybachVisuals(Transform root)
        {
            SsmAsset asset = MeshBundle.Load(ModelResource);
            if (asset == null)
            {
                log.Warning(LogCategory.Vehicle, "Embedded Maybach mesh '" + ModelResource + "' was not found.");
                return;
            }

            // Hide original Ferndale body/door/trunk/windshield/wheel/dashboard meshes while keeping
            // interactive controls, triggers, lights, audio, and colliders working natively!
            HideFerndaleRenderers(root);

            var bodyHolder = new GameObject("MaybachBody");
            bodyHolder.transform.parent = root;
            bodyHolder.transform.localPosition = Vector3.zero;
            bodyHolder.transform.localRotation = Quaternion.identity;
            bodyHolder.transform.localScale = Vector3.one;

            string[] separateParts = { "steering", "wheel_tire", "wheel_rim" };
            Dictionary<string, Transform> bodyParts = MeshBundle.InstantiateAll(asset, bodyHolder.transform, true, separateParts);

            upperPaintMat = GetPartMaterial(bodyParts, "body_upper");
            lowerPaintMat = GetPartMaterial(bodyParts, "body_lower");

            // Mount custom MSC wood-and-leather Maybach steering wheel onto Ferndale's rotating steering pivot.
            SsmPartData steerPart = asset.FindPart("steering");
            Transform steerPivot = root.Find("LOD/Dashboard/Steering/MuscleSteeringPivot")
                ?? root.Find("LOD/Dashboard/Steering");
            if (steerPart != null && steerPivot != null)
            {
                Renderer[] oldSteer = steerPivot.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < oldSteer.Length; i++)
                {
                    oldSteer[i].enabled = false;
                }

                GameObject wheelGo = MeshBundle.InstantiatePart(steerPart, steerPivot, false, false);
                wheelGo.name = "MaybachSteeringWheel";
                wheelGo.transform.localPosition = Vector3.zero;
                wheelGo.transform.localRotation = Quaternion.identity;
            }

            // Ensure MSC's real working car radio & interior stay visible and active inside the Maybach cabin!
            Transform radioPivot = root.Find("RadioPivot");
            if (radioPivot != null)
            {
                radioPivot.gameObject.SetActive(true);
                Renderer[] radioRenderers = radioPivot.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < radioRenderers.Length; i++)
                {
                    radioRenderers[i].enabled = true;
                }
            }

            // Mount 4 rotating/steering Maybach monoblock alloy wheels onto Ferndale's Tire transforms.
            SsmPartData tirePart = asset.FindPart("wheel_tire");
            SsmPartData rimPart = asset.FindPart("wheel_rim");
            if (tirePart != null && rimPart != null)
            {
                MountWheel(root, "wheelFL", tirePart, rimPart, true);
                MountWheel(root, "wheelFR", tirePart, rimPart, false);
                MountWheel(root, "wheelRL", tirePart, rimPart, true);
                MountWheel(root, "wheelRR", tirePart, rimPart, false);
            }
        }

        private static void MountWheel(Transform root, string wheelName, SsmPartData tirePart, SsmPartData rimPart, bool isLeft)
        {
            Transform wheelRoot = root.Find(wheelName);
            if (wheelRoot == null) return;

            Transform mount = wheelRoot.Find("Tire") ?? wheelRoot;
            Renderer[] oldRenderers = wheelRoot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < oldRenderers.Length; i++)
            {
                oldRenderers[i].enabled = false;
            }

            var holder = new GameObject("MaybachWheel");
            holder.transform.parent = mount;
            holder.transform.localPosition = Vector3.zero;
            holder.transform.localRotation = isLeft ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity;
            holder.transform.localScale = Vector3.one;

            MeshBundle.InstantiatePart(tirePart, holder.transform, false, true);
            MeshBundle.InstantiatePart(rimPart, holder.transform, false, true);
        }

        private static void HideFerndaleRenderers(Transform root)
        {
            // Hide ONLY Ferndale's exterior shell (body, bootlid, windshield, exhaust).
            // KEEP RadioPivot (working MSC car radio), LOD/MESH/muscle_interior (seats/carpet/headliner),
            // LOD/MESH/muscle_dashboard, LOD/MESH/muscle_gauges, LOD/MESH/muscle_mirror_rear,
            // LOD/Dashboard (gauges, needles, knobs, ignition, shifter, levers, pedals),
            // LOD/Seatbelts, LOD/InteriorLight, and DriverDoors interior door panels!
            string[] hideWholeBranches = { "MESH", "Bootlid", "Windshield", "Exhaust" };
            for (int b = 0; b < hideWholeBranches.Length; b++)
            {
                Transform branch = root.Find(hideWholeBranches[b]);
                if (branch == null) continue;
                Renderer[] renderers = branch.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    renderers[i].enabled = false;
                }
            }

            // On DriverDoors, hide outer Ferndale door metal/mirrors/glass but KEEP interior door panels ("panel", "panel 1").
            Transform doors = root.Find("DriverDoors");
            if (doors != null)
            {
                Renderer[] doorRenderers = doors.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < doorRenderers.Length; i++)
                {
                    Renderer r = doorRenderers[i];
                    if (r == null) continue;
                    string n = r.transform.name;
                    if (n.Equals("panel", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("panel 1", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    r.enabled = false;
                }
            }

            // Inside LOD/MESH, hide ONLY the exterior chassis/window meshes; keep muscle_interior,
            // muscle_dashboard, muscle_gauges, muscle_mirror_rear, and linelocklight visible!
            Transform lodMesh = root.Find("LOD/MESH");
            if (lodMesh != null)
            {
                string[] hideLodMeshes =
                {
                    "muscle_chassis", "muscle_chassis 1", "muscle_windows",
                    "windshield", "glass_sides", "glass_rear",
                };
                for (int i = 0; i < lodMesh.childCount; i++)
                {
                    Transform child = lodMesh.GetChild(i);
                    if (Array.IndexOf(hideLodMeshes, child.name) < 0)
                    {
                        continue;
                    }

                    Renderer[] rs = child.GetComponentsInChildren<Renderer>(true);
                    for (int j = 0; j < rs.Length; j++)
                    {
                        rs[j].enabled = false;
                    }
                }
            }

            // Hide Ferndale's exterior lamps, plates, fuel hatch, and tax sticker under LOD
            // (leaving Dashboard, RadioPivot, Seatbelts, InteriorLight, and Wipers completely intact).
            Transform lod = root.Find("LOD");
            if (lod != null)
            {
                for (int i = 0; i < lod.childCount; i++)
                {
                    Transform child = lod.GetChild(i);
                    string n = child.name;
                    if (n.Equals("Headlight", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("RegPlateGen", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("TaxStickerFerndale", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("generalPivot", StringComparison.OrdinalIgnoreCase)
                        || n.Equals("FuelFiller 1", StringComparison.OrdinalIgnoreCase))
                    {
                        Renderer[] rs = child.GetComponentsInChildren<Renderer>(true);
                        for (int j = 0; j < rs.Length; j++)
                        {
                            rs[j].enabled = false;
                        }
                    }
                }
            }
        }

        private static void TuneMaybachPerformance(GameObject car)
        {
            Rigidbody rb = car.GetComponent<Rigidbody>();
            if (rb != null)
            {
                rb.mass = 1750f;
                rb.drag = 0.04f;
                rb.angularDrag = 0.12f;
            }

            Transform cog = car.transform.Find("CoG");
            if (cog != null)
            {
                cog.localPosition = new Vector3(0f, 0.24f, 0.22f);
            }

            Drivetrain dt = car.GetComponent<Drivetrain>();
            if (dt != null)
            {
                dt.maxPower = 1350f;
                dt.originalMaxPower = 1350f;
                dt.maxPowerRPM = 6800f;
                dt.maxTorque = 1650f;
                dt.maxTorqueRPM = 3600f;
                dt.minRPM = 850f;
                dt.maxRPM = 8200f;
                dt.canStall = false;
                dt.revLimiter = true;
                dt.revLimiterTime = 0.05f;
                dt.engineInertia = 0.18f;
                dt.drivetrainInertia = 0.015f;
                dt.automatic = true;
                dt.autoReverse = true;
                dt.autoClutch = true;
                dt.shiftUpRPM = 7400f;
                dt.shiftDownRPM = 3100f;
                dt.shiftTime = 0.07f;
                dt.gearRatios = new[] { -3.10f, 0f, 3.45f, 2.35f, 1.72f, 1.30f, 1.00f, 0.78f, 0.61f };
                dt.finalDriveRatio = 3.15f;
                dt.differentialLockCoefficient = 0.85f;
                dt.SetTransmission(Drivetrain.Transmissions.AWD);
                dt.CalcValues(1f, true);
                dt.CalcClutchTorque();
                dt.CalcIdleThrottle();
            }

            Axles axles = car.GetComponent<Axles>();
            if (axles != null)
            {
                TuneAxle(axles.frontAxle, true);
                TuneAxle(axles.rearAxle, false);
                axles.SetWheels();
            }

            CarDynamics dyn = car.GetComponent<CarDynamics>();
            if (dyn != null)
            {
                dyn.SetTiresType();
                dyn.SetWheelsParams();
                dyn.SetBrakes();
                dyn.SetCenterOfMass();
            }
        }

        private static void MaintainMaybachTuning(GameObject car)
        {
            Drivetrain dt = car.GetComponent<Drivetrain>();
            if (dt != null && dt.maxPower < 1000f)
            {
                TuneMaybachPerformance(car);
            }
        }

        private static void TuneAxle(Axle axle, bool front)
        {
            if (axle == null) return;
            axle.powered = true;
            axle.suspensionTravel = 0.20f;
            axle.suspensionRate = front ? 46000f : 50000f;
            axle.bumpRate = 7500f;
            axle.reboundRate = 7500f;
            axle.antiRollBarRate = 28000f;
            axle.brakeFrictionTorque = front ? 5600f : 4400f;
            axle.handbrakeFrictionTorque = front ? 0f : 6500f;
            if (front)
            {
                axle.maxSteeringAngle = 36f;
            }
            axle.forwardGripFactor = 2.6f;
            axle.sidewaysGripFactor = 2.45f;
            axle.tires = front ? CarDynamics.Tires.supersport_front : CarDynamics.Tires.supersport_rear;
        }

        private static void TopUpFuelAndResetStarter(Transform root)
        {
            Transform tankAt = root.Find("FuelTank");
            PlayMakerFSM data = tankAt == null ? null : FindFsm(tankAt, "Data");
            FsmFloat fuel = data == null ? null : data.FsmVariables.FindFsmFloat("FuelLevel");
            if (fuel != null)
            {
                fuel.Value = FullTankLitres;
            }

            Transform starterAt = root.Find("Starter");
            PlayMakerFSM starter = starterAt == null ? null : FindFsm(starterAt, "Starter");
            if (starter != null)
            {
                FsmBool starting = starter.FsmVariables.FindFsmBool("Starting");
                if (starting != null) starting.Value = false;
                FsmBool shutOff = starter.FsmVariables.FindFsmBool("ShutOff");
                if (shutOff != null) shutOff.Value = false;
            }
        }

        private void ApplyPaint(int paintIndex)
        {
            int idx = MaybachWire.ClampPaint(paintIndex);
            appliedPaint = idx;
            if (upperPaintMat != null)
            {
                upperPaintMat.color = UpperPaints[idx];
            }

            if (lowerPaintMat != null)
            {
                lowerPaintMat.color = LowerPaints[idx];
            }
        }

        private void CachePaintMaterials(Transform root)
        {
            Transform body = root.Find("MaybachBody");
            if (body == null) return;
            Transform upper = body.Find("body_upper");
            Transform lower = body.Find("body_lower");
            upperPaintMat = upper != null && upper.GetComponent<Renderer>() != null ? upper.GetComponent<Renderer>().material : null;
            lowerPaintMat = lower != null && lower.GetComponent<Renderer>() != null ? lower.GetComponent<Renderer>().material : null;
        }

        private static Material GetPartMaterial(Dictionary<string, Transform> parts, string name)
        {
            Transform t;
            if (!parts.TryGetValue(name, out t) || t == null) return null;
            Renderer r = t.GetComponent<Renderer>();
            return r == null ? null : r.material;
        }

        private void DespawnLocal()
        {
            if (instance != null)
            {
                UnityEngine.Object.Destroy(instance);
                instance = null;
            }

            upperPaintMat = null;
            lowerPaintMat = null;
            appliedPaint = -1;
        }

        private static void ComputeSpawnPose(Transform localPlayer, out Vector3 pos, out float yaw)
        {
            Vector3 flatForward = localPlayer.forward;
            flatForward.y = 0f;
            if (flatForward.sqrMagnitude < 0.001f)
            {
                flatForward = Vector3.forward;
            }
            flatForward.Normalize();

            pos = localPlayer.position + flatForward * 6.5f + Vector3.up * 0.85f;
            yaw = Quaternion.LookRotation(flatForward).eulerAngles.y + 90f;
        }

        private static void PlaceCar(GameObject car, Vector3 pos, float yaw)
        {
            car.transform.position = pos;
            car.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            Rigidbody[] bodies = car.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < bodies.Length; i++)
            {
                bodies[i].velocity = Vector3.zero;
                bodies[i].angularVelocity = Vector3.zero;
                if (bodies[i].transform == car.transform)
                {
                    bodies[i].isKinematic = false;
                }

                bodies[i].WakeUp();
            }
        }

        private static GameObject InstantiateCleanFerndale(Transform donor)
        {
            var aside = new List<ChildHome>();
            for (int i = donor.childCount - 1; i >= 0; i--)
            {
                Transform child = donor.GetChild(i);
                if (Array.IndexOf(FerndaleOwnChildren, child.name) < 0)
                {
                    aside.Add(new ChildHome(child));
                    child.parent = null;
                }
            }

            GameObject copy = null;
            try
            {
                copy = (GameObject)UnityEngine.Object.Instantiate(donor.gameObject);
            }
            finally
            {
                for (int i = 0; i < aside.Count; i++)
                {
                    aside[i].PutBack(donor);
                }
            }

            if (copy != null)
            {
                ES2Auto[] savers = copy.GetComponentsInChildren<ES2Auto>(true);
                for (int i = 0; i < savers.Length; i++)
                {
                    if (savers[i] != null) UnityEngine.Object.Destroy(savers[i]);
                }
            }

            return copy;
        }

        private VehicleDefinition FindBaseDefinition()
        {
            VehicleDefinition[] catalog = VehiclePresenter.Catalog;
            for (int i = 0; i < catalog.Length; i++)
            {
                if (catalog[i].Nick == BaseNick && string.IsNullOrEmpty(catalog[i].SharedKey))
                {
                    return catalog[i];
                }
            }

            return null;
        }

        private static PlayMakerFSM FindFsm(Transform at, string name)
        {
            PlayMakerFSM[] machines = at.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < machines.Length; i++)
            {
                if (machines[i].FsmName == name) return machines[i];
            }

            return null;
        }

        private void SyncTallies()
        {
            TallyReplication tallies = manager.Tallies;
            if (tallies == currentTallies) return;

            if (currentTallies != null)
            {
                currentTallies.StateWanted -= OnTallyState;
            }

            currentTallies = tallies;
            hasNetState = false;
            askedTallies = false;

            if (currentTallies != null)
            {
                currentTallies.StateWanted += OnTallyState;
            }
        }

        private void OnTallyState(string key, int[] values)
        {
            if (key != MaybachWire.TallyKey) return;
            MaybachState decoded;
            if (!MaybachWire.TryDecode(values, out decoded)) return;
            netState = decoded;
            hasNetState = true;
            if (decoded.TeleportSeq > localTeleportSeq)
            {
                localTeleportSeq = decoded.TeleportSeq;
            }
        }

        private void PublishState(bool spawned, int paint, Vector3 pos, float yaw, bool bumpedTeleport)
        {
            if (!IsConnected() || currentTallies == null) return;
            int seq = bumpedTeleport ? localTeleportSeq : appliedTeleportSeq;
            currentTallies.Set(MaybachWire.TallyKey, MaybachWire.Encode(new MaybachState
            {
                Spawned = spawned,
                PaintIndex = paint,
                TeleportSeq = seq,
                X = pos.x,
                Y = pos.y,
                Z = pos.z,
                YawDegrees = yaw,
            }));
        }

        private bool IsConnected()
        {
            return manager.Session != null && manager.Session.State == SessionState.Connected;
        }

        private void OnSpawnRequested() { spawnRequested = true; }
        private void OnTeleportRequested() { teleportRequested = true; }
        private void OnDespawnRequested() { despawnRequested = true; }
        private void OnPaintChanged() { desiredPaint = MaybachWire.ClampPaint(ModRuntime.MaybachPaintIndex); }

        public void Dispose()
        {
            ModRuntime.MaybachSpawnRequested -= OnSpawnRequested;
            ModRuntime.MaybachTeleportRequested -= OnTeleportRequested;
            ModRuntime.MaybachDespawnRequested -= OnDespawnRequested;
            ModRuntime.MaybachPaintChanged -= OnPaintChanged;

            if (currentTallies != null)
            {
                currentTallies.StateWanted -= OnTallyState;
                currentTallies = null;
            }
        }

        private struct ChildHome
        {
            private readonly Transform child;
            private readonly Vector3 position;
            private readonly Quaternion rotation;
            private readonly Vector3 scale;

            public ChildHome(Transform child)
            {
                this.child = child;
                position = child.localPosition;
                rotation = child.localRotation;
                scale = child.localScale;
            }

            public void PutBack(Transform parent)
            {
                if (child == null) return;
                child.parent = parent;
                child.localPosition = position;
                child.localRotation = rotation;
                child.localScale = scale;
            }
        }
    }
}
