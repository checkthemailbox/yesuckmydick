using System;
using System.Collections.Generic;
using System.Reflection;
using Harmony;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Unity.Players;
using UnityEngine;

namespace SummerSync.Unity.Optimize
{
    /// <summary>
    /// Multiplayer compatibility bridge for MOP (Modern Optimization Plugin, Mods/MOP.dll).
    /// Uses runtime reflection + 0Harmony (no compile-time reference to MOP.dll) so MOP keeps
    /// optimizing distant Places, WorldObjects, DynamicDrawDistance, and Sectors while NEVER:
    /// - freezing vehicles (e.g. Satsuma's <c>rb.constraints = FreezePosition</c> / disabled <c>CarDynamics</c>+<c>Axles</c>)
    ///   or un-kinematicing vehicles driven by another player;
    /// - spawning static <c>MOP_Dumb-*</c> LOD ghost clones of items or vehicles;
    /// - disabling, freezing, or teleporting synced loose items back to stale positions.
    /// </summary>
    internal sealed class MopCompatSync
    {
        private const string HarmonyId = "summersync.mopcompat";
        private const float MinPlaceRadius = 220f;
        private const float MinWorldRadius = 260f;
        private const float YardRadius = 115f;

        // MSC player home yard center (matches MOP's Yard place anchor).
        private static readonly Vector3 YardCenter = new Vector3(-11f, 0f, 12f);

        private static readonly List<Vector3> RemotePlayers = new List<Vector3>();
        private static bool sessionActive;
        private static bool multiplayerActive;
        private static bool anyRemoteOutsideYard;
        private static bool anyRemoteAtYard;
        private static bool anyRemoteFarFromLocal;
        private static Vector3 localPlayerPos;

        private static bool probed;
        private static bool mopDetected;
        private static bool patched;
        private static int patchCount;

        private static Type hypervisorType;
        private static PropertyInfo hypervisorInstanceProp;
        private static MethodInfo hypervisorDumbParentGetter;
        private static MethodInfo hypervisorItemsDoneMethod;
        private static Type satsumaType;
        private static PropertyInfo satsumaInstanceProp;
        private static MethodInfo satsumaToggleElementsMethod;

        private static MethodInfo placeGetToggleDistance;
        private static PropertyInfo placeTransformProp;
        private static PropertyInfo genericTransformProp;
        private static PropertyInfo genericDistanceProp;
        private static PropertyInfo genericDisableOnProp;

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly PlayerPresenter players;
        private double nextProbeAt;
        private double nextWakeAt;
        private bool wasSessionActive;
        private bool wasItemsInitDone;
        private bool loggedStatus;

        public MopCompatSync(Logger log, NetworkManager manager, PlayerPresenter players)
        {
            this.log = log;
            this.manager = manager;
            this.players = players;
        }

        public static bool IsMopLoaded
        {
            get { return mopDetected; }
        }

        public void LateUpdate(double now, Transform localPlayer)
        {
            if (!probed && now >= nextProbeAt)
            {
                nextProbeAt = now + 2.0;
                TryDetectAndPatch();
            }

            if (!mopDetected)
            {
                sessionActive = false;
                multiplayerActive = false;
                wasSessionActive = false;
                wasItemsInitDone = false;
                return;
            }

            if (!loggedStatus)
            {
                loggedStatus = true;
                log.Info(
                    LogCategory.General,
                    "MOP detected (Mods/MOP.dll): multiplayer compatibility active (" + patchCount
                    + " Harmony hooks installed; vehicles & items protected from MOP freezing/LOD ghosts, places & world objects stay multi-player aware).");
            }

            bool inSession = localPlayer != null
                && manager != null
                && manager.Session != null
                && manager.Session.State != SessionState.Idle;

            sessionActive = inSession;

            RemotePlayers.Clear();
            anyRemoteOutsideYard = false;
            anyRemoteAtYard = false;
            anyRemoteFarFromLocal = false;

            if (!inSession)
            {
                multiplayerActive = false;
                wasSessionActive = false;
                wasItemsInitDone = false;
                return;
            }

            bool itemsDone = IsMopItemsInitialized();
            if (!wasSessionActive || (itemsDone && !wasItemsInitDone) || now >= nextWakeAt)
            {
                wasSessionActive = true;
                if (itemsDone) wasItemsInitDone = true;
                nextWakeAt = now + 4.0;
                ClearMopGhostsAndUnfreezeVehicles();
            }

            if (players == null || manager.Session.State != SessionState.Connected || manager.Session.Players.Count <= 1)
            {
                multiplayerActive = false;
                return;
            }

            localPlayerPos = localPlayer.position;
            players.CopyOthersPositions(RemotePlayers);
            multiplayerActive = RemotePlayers.Count > 0;

            for (int i = 0; i < RemotePlayers.Count; i++)
            {
                Vector3 rp = RemotePlayers[i];
                float yd = Vector3.Distance(rp, YardCenter);
                if (yd <= YardRadius) anyRemoteAtYard = true;
                else anyRemoteOutsideYard = true;

                if ((rp - localPlayerPos).sqrMagnitude > 28f * 28f)
                {
                    anyRemoteFarFromLocal = true;
                }
            }
        }

        private void TryDetectAndPatch()
        {
            Assembly mopAsm = FindMopAssembly();
            if (mopAsm == null)
            {
                return;
            }

            probed = true;
            mopDetected = true;
            if (patched) return;
            patched = true;

            try
            {
                HarmonyInstance harmony = HarmonyInstance.Create(HarmonyId);
                BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                BindingFlags allInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                BindingFlags statFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

                // 0. MOP.Hypervisor — prevent MOP's loop from culling/ghosting/kinematic-freezing items & vehicles in sessions.
                hypervisorType = mopAsm.GetType("MOP.Hypervisor");
                if (hypervisorType != null)
                {
                    hypervisorInstanceProp = hypervisorType.GetProperty("Instance", statFlags);
                    hypervisorDumbParentGetter = hypervisorType.GetMethod("get_DumbObjectParent", allInst);
                    hypervisorItemsDoneMethod = hypervisorType.GetMethod("IsItemInitializationDone", allInst);
                    PatchPrefix(harmony, hypervisorType.GetMethod("IsEnabled", allInst), "BeforeHypervisorKeepAwake");
                    PatchPrefix(harmony, hypervisorType.GetMethod("IsVehicleEnabled", allInst), "BeforeHypervisorKeepAwake");
                    PatchPrefix(harmony, hypervisorType.GetMethod("IsVehiclePhysicsEnabled", allInst), "BeforeHypervisorKeepAwake");
                }

                // 1. MOP.Vehicles.Vehicle (base) + EVERY subclass override so Satsuma / Boat / Hayosiko / etc. never freeze or un-kinematic synced cars!
                Type vehicleType = mopAsm.GetType("MOP.Vehicles.Vehicle");
                if (vehicleType != null)
                {
                    PatchPrefix(harmony, vehicleType.GetMethod("ToggleActive", flags), "BeforeForceEnableInSession");
                    PatchPrefix(harmony, vehicleType.GetMethod("ToggleUnityCar", flags), "BeforeSkipInSession");
                    PatchPrefix(harmony, vehicleType.GetMethod("ForceToggleUnityCar", flags), "BeforeSkipInSession");
                    PatchPrefix(harmony, vehicleType.GetMethod("Freeze", flags), "BeforeSkipInSession");
                    PatchPrefix(harmony, vehicleType.GetMethod("ToggleLOD", flags), "BeforeDisableLodInSession");
                }

                satsumaType = mopAsm.GetType("MOP.Vehicles.Cases.Satsuma");
                if (satsumaType != null)
                {
                    satsumaInstanceProp = satsumaType.GetProperty("Instance", statFlags);
                    satsumaToggleElementsMethod = satsumaType.GetMethod("ToggleElements", allInst);
                    PatchPrefix(harmony, satsumaType.GetMethod("ToggleActive", flags), "BeforeForceEnableInSession");
                    PatchPrefix(harmony, satsumaType.GetMethod("ToggleUnityCar", flags), "BeforeSkipInSession");
                    PatchPrefix(harmony, satsumaType.GetMethod("ForceToggleUnityCar", flags), "BeforeSkipInSession");
                    PatchPrefix(harmony, satsumaType.GetMethod("ForceRotation", flags), "BeforeSkipInSession");
                    PatchPrefix(harmony, satsumaType.GetMethod("ToggleElements", flags), "BeforeSatsumaToggleElements");
                }

                PatchSubclassMethod(harmony, mopAsm, "MOP.Vehicles.Cases.Boat", "ToggleActive", flags, "BeforeForceEnableInSession");
                PatchSubclassMethod(harmony, mopAsm, "MOP.Vehicles.Cases.Boat", "ToggleUnityCar", flags, "BeforeSkipInSession");
                PatchSubclassMethod(harmony, mopAsm, "MOP.Vehicles.Cases.Boat", "ForceToggleUnityCar", flags, "BeforeSkipInSession");
                PatchSubclassMethod(harmony, mopAsm, "MOP.Vehicles.Cases.Boat", "ToggleBoatPhysics", flags, "BeforeSkipInSession");
                PatchSubclassMethod(harmony, mopAsm, "MOP.Vehicles.Cases.Combine", "ToggleCombineActive", flags, "BeforeForceEnableInSession");
                PatchSubclassMethod(harmony, mopAsm, "MOP.Vehicles.Cases.Flatbed", "ToggleActive", flags, "BeforeForceEnableInSession");
                PatchSubclassMethod(harmony, mopAsm, "MOP.Vehicles.Cases.Flatbed", "ToggleByKekmet", flags, "BeforeForceEnableInSession");
                PatchSubclassMethod(harmony, mopAsm, "MOP.Vehicles.Cases.Hayosiko", "ToggleFull", flags, "BeforeForceEnableInSession");
                PatchSubclassMethod(harmony, mopAsm, "MOP.Vehicles.Cases.Hayosiko", "TogglePartial", flags, "BeforeForceEnableInSession");
                PatchSubclassMethod(harmony, mopAsm, "MOP.Vehicles.Cases.Kekmet", "ToggleActive", flags, "BeforeForceEnableInSession");

                // 2. MOP.LOD.LodObject + MOP.Items.ItemBehaviour + ItemFreezer — zero ghost dummy clones and zero item position/physics corruption!
                Type lodType = mopAsm.GetType("MOP.LOD.LodObject");
                if (lodType != null)
                {
                    PatchPrefix(harmony, lodType.GetMethod("ToggleActive", allInst), "BeforeDisableLodInSession");
                }

                Type itemType = mopAsm.GetType("MOP.Items.ItemBehaviour");
                if (itemType != null)
                {
                    PatchPrefix(harmony, itemType.GetMethod("ToggleActive", allInst), "BeforeSkipDisableInSession");
                    PatchPrefix(harmony, itemType.GetMethod("TogglePhysicsOnly", allInst), "BeforeSkipInSession");
                    PatchPrefix(harmony, itemType.GetMethod("ToggleLOD", allInst), "BeforeDisableLodInSession");
                    PatchPrefix(harmony, itemType.GetMethod("Freeze", allInst), "BeforeSkipInSession");
                }

                Type freezerType = mopAsm.GetType("MOP.Items.ItemFreezer");
                if (freezerType != null)
                {
                    PatchPrefix(harmony, freezerType.GetMethod("Update", allInst), "BeforeSkipInSession");
                }

                // 3. MOP.Places.Place — keep places active near ANY player while still culling empty distant areas for FPS!
                Type placeType = mopAsm.GetType("MOP.Places.Place");
                if (placeType != null)
                {
                    placeTransformProp = placeType.GetProperty("transform", allInst);
                    placeGetToggleDistance = placeType.GetMethod("GetToggleDistance", allInst);
                    PatchPrefix(harmony, placeType.GetMethod("ToggleActive", allInst), "BeforePlaceToggleActive");
                }

                // 4. MOP.WorldObjects.GenericObject subclasses — keep buildings/signs/trees/traffic awake near ANY player!
                Type genericType = mopAsm.GetType("MOP.WorldObjects.GenericObject");
                if (genericType != null)
                {
                    genericTransformProp = genericType.GetProperty("transform", allInst);
                    genericDistanceProp = genericType.GetProperty("Distance", allInst);
                    genericDisableOnProp = genericType.GetProperty("DisableOn", allInst);
                }

                string[] worldToggleTypes =
                {
                    "MOP.WorldObjects.SimpleObjectToggle",
                    "MOP.WorldObjects.RendererToggle",
                    "MOP.WorldObjects.MultipleRenderersToggle",
                };
                for (int i = 0; i < worldToggleTypes.Length; i++)
                {
                    Type wt = mopAsm.GetType(worldToggleTypes[i]);
                    if (wt != null)
                    {
                        PatchPrefix(harmony, wt.GetMethod("Toggle", allInst), "BeforeWorldObjectToggle");
                    }
                }

                // 5. MOP.Managers.SectorManager
                Type sectorMgrType = mopAsm.GetType("MOP.Managers.SectorManager");
                if (sectorMgrType != null)
                {
                    PatchPrefix(harmony, sectorMgrType.GetMethod("ToggleActive", allInst), "BeforeSectorToggleActive");
                }
            }
            catch (Exception exception)
            {
                log.Warning(LogCategory.General, "MOP multiplayer hook setup failed partially: " + exception.Message);
            }
        }

        private static void PatchSubclassMethod(HarmonyInstance harmony, Assembly asm, string typeName, string methodName, BindingFlags flags, string prefixName)
        {
            Type t = asm.GetType(typeName);
            if (t == null) return;
            PatchPrefix(harmony, t.GetMethod(methodName, flags), prefixName);
        }

        private static void PatchPrefix(HarmonyInstance harmony, MethodInfo target, string prefixName)
        {
            if (target == null) return;
            MethodInfo prefix = typeof(MopCompatSync).GetMethod(prefixName, BindingFlags.Static | BindingFlags.NonPublic);
            if (prefix == null) return;
            harmony.Patch(target, new HarmonyMethod(prefix), null, null);
            patchCount++;
        }

        private static bool IsMopItemsInitialized()
        {
            if (hypervisorInstanceProp == null || hypervisorItemsDoneMethod == null) return false;
            try
            {
                object inst = hypervisorInstanceProp.GetValue(null, null);
                if (inst == null) return false;
                return Convert.ToBoolean(hypervisorItemsDoneMethod.Invoke(inst, null));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void ClearMopGhostsAndUnfreezeVehicles()
        {
            try
            {
                // 1. Deactivate any MOP_Dumb-* static ghost clones so no ghost items or ghost cars ever linger!
                if (hypervisorInstanceProp != null && hypervisorDumbParentGetter != null)
                {
                    object inst = hypervisorInstanceProp.GetValue(null, null);
                    if (inst != null)
                    {
                        var dumbParent = hypervisorDumbParentGetter.Invoke(inst, null) as Transform;
                        if (dumbParent != null)
                        {
                            for (int i = 0; i < dumbParent.childCount; i++)
                            {
                                Transform child = dumbParent.GetChild(i);
                                if (child != null && child.gameObject.activeSelf)
                                {
                                    child.gameObject.SetActive(false);
                                }
                            }
                        }
                    }
                }

                // 2. Make sure MOP's Satsuma elements (ButtonShifter, CarSimulation, AirIntake, etc.) stay awake.
                if (satsumaInstanceProp != null && satsumaToggleElementsMethod != null)
                {
                    object sat = satsumaInstanceProp.GetValue(null, null);
                    if (sat != null)
                    {
                        satsumaToggleElementsMethod.Invoke(sat, new object[] { 0f });
                    }
                }

                // 3. Clear any FreezePosition constraints or disabled CarDynamics/Axles left over from MOP's load pass
                //    (without touching rb.isKinematic, which VehiclePresenter owns for remote-driven vehicles!).
                CarDynamics[] cars = UnityEngine.Object.FindObjectsOfType<CarDynamics>();
                for (int i = 0; i < cars.Length; i++)
                {
                    CarDynamics cd = cars[i];
                    if (cd == null) continue;
                    if (!cd.enabled) cd.enabled = true;
                    Axles ax = cd.GetComponent<Axles>();
                    if (ax != null && !ax.enabled) ax.enabled = true;
                    Rigidbody rb = cd.GetComponent<Rigidbody>();
                    if (rb != null)
                    {
                        if (rb.constraints != RigidbodyConstraints.None)
                        {
                            rb.constraints = RigidbodyConstraints.None;
                        }
                        if (!rb.isKinematic && !rb.useGravity)
                        {
                            rb.useGravity = true;
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
        }

        private static Assembly FindMopAssembly()
        {
            Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
            for (int i = 0; i < loaded.Length; i++)
            {
                try
                {
                    if (loaded[i].GetType("MOP.Hypervisor", false) != null)
                    {
                        return loaded[i];
                    }
                }
                catch (Exception)
                {
                }
            }

            return null;
        }

        private static bool AnyRemoteWithin(Vector3 point, float radius)
        {
            float r2 = radius * radius;
            for (int i = 0; i < RemotePlayers.Count; i++)
            {
                if ((RemotePlayers[i] - point).sqrMagnitude <= r2)
                {
                    return true;
                }
            }

            return false;
        }

        // --- Harmony Prefix Hooks ---

        private static bool BeforeHypervisorKeepAwake(ref bool __result)
        {
            if (sessionActive)
            {
                __result = true;
                return false;
            }

            return true;
        }

        private static bool BeforeSkipInSession()
        {
            return !sessionActive;
        }

        private static bool BeforeSkipDisableInSession(bool enabled)
        {
            if (sessionActive && !enabled)
            {
                return false;
            }

            return true;
        }

        private static bool BeforeForceEnableInSession(ref bool enabled)
        {
            if (sessionActive && !enabled)
            {
                enabled = true;
            }

            return true;
        }

        private static bool BeforeDisableLodInSession(ref bool enabled)
        {
            if (sessionActive)
            {
                enabled = false;
            }

            return true;
        }

        private static bool BeforeSatsumaToggleElements(ref float distance)
        {
            if (sessionActive)
            {
                distance = 0f;
            }

            return true;
        }

        private static bool BeforePlaceToggleActive(object __instance, ref bool enabled)
        {
            if (!multiplayerActive || enabled || __instance == null || placeTransformProp == null)
            {
                return true;
            }

            var tr = placeTransformProp.GetValue(__instance, null) as Transform;
            if (tr == null) return true;

            float radius = MinPlaceRadius;
            if (placeGetToggleDistance != null)
            {
                try
                {
                    radius = Mathf.Max(radius, Convert.ToSingle(placeGetToggleDistance.Invoke(__instance, null)));
                }
                catch (Exception)
                {
                }
            }

            if (AnyRemoteWithin(tr.position, radius))
            {
                enabled = true;
            }

            return true;
        }

        private static bool BeforeWorldObjectToggle(object __instance, ref bool enabled)
        {
            if (!multiplayerActive || enabled || __instance == null || genericTransformProp == null)
            {
                return true;
            }

            var tr = genericTransformProp.GetValue(__instance, null) as Transform;
            if (tr == null) return true;

            int disableOn = 0;
            if (genericDisableOnProp != null)
            {
                try { disableOn = Convert.ToInt32(genericDisableOnProp.GetValue(__instance, null)); }
                catch (Exception) { }
            }

            // MOP DisableOn flags: Distance=1, PlayerInHome=2, PlayerAwayFromHome=4 (keep active if ANY player needs it).
            if ((disableOn & 2) != 0 && anyRemoteOutsideYard)
            {
                enabled = true;
                return true;
            }

            if ((disableOn & 4) != 0 && anyRemoteAtYard)
            {
                enabled = true;
                return true;
            }

            float dist = MinWorldRadius;
            if (genericDistanceProp != null)
            {
                try { dist = Mathf.Max(dist, Convert.ToSingle(genericDistanceProp.GetValue(__instance, null))); }
                catch (Exception) { }
            }

            if (AnyRemoteWithin(tr.position, dist))
            {
                enabled = true;
            }

            return true;
        }

        private static bool BeforeSectorToggleActive()
        {
            if (multiplayerActive && anyRemoteFarFromLocal)
            {
                return false;
            }

            return true;
        }
    }
}
