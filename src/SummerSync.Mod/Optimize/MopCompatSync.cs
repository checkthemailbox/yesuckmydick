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
    /// optimizing areas far from EVERY player in the session while never disabling or freezing
    /// vehicles, places (Teimo, Fleetari, Yard, Inspection, Farm), items, or world objects that
    /// any remote player is currently near or using.
    /// </summary>
    internal sealed class MopCompatSync
    {
        private const string HarmonyId = "summersync.mopcompat";
        private const float VehicleActiveRadius = 175f;
        private const float VehiclePhysicsRadius = 80f;
        private const float ItemActiveRadius = 95f;
        private const float MinPlaceRadius = 220f;
        private const float MinWorldRadius = 260f;
        private const float YardRadius = 115f;

        // MSC player home yard center (matches MOP's Yard place anchor).
        private static readonly Vector3 YardCenter = new Vector3(-11f, 0f, 12f);

        private static readonly List<Vector3> RemotePlayers = new List<Vector3>();
        private static bool multiplayerActive;
        private static bool anyRemoteOutsideYard;
        private static bool anyRemoteAtYard;
        private static bool anyRemoteFarFromLocal;
        private static Vector3 localPlayerPos;

        private static bool probed;
        private static bool mopDetected;
        private static bool patched;
        private static int patchCount;
        private static MethodInfo placeGetToggleDistance;
        private static PropertyInfo vehicleTransformProp;
        private static PropertyInfo placeTransformProp;
        private static PropertyInfo genericTransformProp;
        private static PropertyInfo genericDistanceProp;
        private static PropertyInfo genericDisableOnProp;

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly PlayerPresenter players;
        private double nextProbeAt;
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
                multiplayerActive = false;
                return;
            }

            if (!loggedStatus)
            {
                loggedStatus = true;
                log.Info(LogCategory.General, "MOP detected (Mods/MOP.dll): multiplayer compatibility active (" + patchCount + " Harmony hooks installed; remote players' vehicles, places, and items stay awake).");
            }

            bool connected = localPlayer != null
                && manager != null
                && manager.Session != null
                && manager.Session.State == SessionState.Connected
                && manager.Session.Players.Count > 1;

            RemotePlayers.Clear();
            anyRemoteOutsideYard = false;
            anyRemoteAtYard = false;
            anyRemoteFarFromLocal = false;

            if (!connected || players == null)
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
                BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

                // 1. MOP.Vehicles.Vehicle
                Type vehicleType = mopAsm.GetType("MOP.Vehicles.Vehicle");
                if (vehicleType != null)
                {
                    vehicleTransformProp = vehicleType.GetProperty("transform", flags);
                    PatchPrefix(harmony, vehicleType.GetMethod("ToggleActive", flags), "BeforeVehicleToggleActive");
                    PatchPrefix(harmony, vehicleType.GetMethod("ToggleUnityCar", flags), "BeforeVehicleTogglePhysics");
                    PatchPrefix(harmony, vehicleType.GetMethod("ForceToggleUnityCar", flags), "BeforeVehicleTogglePhysics");
                }

                // 2. MOP.Places.Place
                Type placeType = mopAsm.GetType("MOP.Places.Place");
                if (placeType != null)
                {
                    placeTransformProp = placeType.GetProperty("transform", flags);
                    placeGetToggleDistance = placeType.GetMethod("GetToggleDistance", flags);
                    PatchPrefix(harmony, placeType.GetMethod("ToggleActive", flags), "BeforePlaceToggleActive");
                }

                // 3. MOP.Items.ItemBehaviour
                Type itemType = mopAsm.GetType("MOP.Items.ItemBehaviour");
                if (itemType != null)
                {
                    PatchPrefix(harmony, itemType.GetMethod("ToggleActive", flags), "BeforeItemToggle");
                    PatchPrefix(harmony, itemType.GetMethod("TogglePhysicsOnly", flags), "BeforeItemToggle");
                }

                // 4. MOP.WorldObjects.GenericObject subclasses
                Type genericType = mopAsm.GetType("MOP.WorldObjects.GenericObject");
                if (genericType != null)
                {
                    genericTransformProp = genericType.GetProperty("transform", flags);
                    genericDistanceProp = genericType.GetProperty("Distance", flags);
                    genericDisableOnProp = genericType.GetProperty("DisableOn", flags);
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
                        PatchPrefix(harmony, wt.GetMethod("Toggle", flags), "BeforeWorldObjectToggle");
                    }
                }

                // 5. MOP.Managers.SectorManager
                Type sectorMgrType = mopAsm.GetType("MOP.Managers.SectorManager");
                if (sectorMgrType != null)
                {
                    PatchPrefix(harmony, sectorMgrType.GetMethod("ToggleActive", flags), "BeforeSectorToggleActive");
                }
            }
            catch (Exception exception)
            {
                log.Warning(LogCategory.General, "MOP multiplayer hook setup failed partially: " + exception.Message);
            }
        }

        private static void PatchPrefix(HarmonyInstance harmony, MethodInfo target, string prefixName)
        {
            if (target == null) return;
            MethodInfo prefix = typeof(MopCompatSync).GetMethod(prefixName, BindingFlags.Static | BindingFlags.NonPublic);
            if (prefix == null) return;
            harmony.Patch(target, new HarmonyMethod(prefix), null, null);
            patchCount++;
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
                    // Ignore dynamic or reflection-restricted assemblies.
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

        private static bool BeforeVehicleToggleActive(object __instance, ref bool enabled)
        {
            if (!multiplayerActive || enabled || __instance == null || vehicleTransformProp == null)
            {
                return true;
            }

            var tr = vehicleTransformProp.GetValue(__instance, null) as Transform;
            if (tr != null && AnyRemoteWithin(tr.position, VehicleActiveRadius))
            {
                enabled = true;
            }

            return true;
        }

        private static bool BeforeVehicleTogglePhysics(object __instance, ref bool enabled)
        {
            if (!multiplayerActive || enabled || __instance == null || vehicleTransformProp == null)
            {
                return true;
            }

            var tr = vehicleTransformProp.GetValue(__instance, null) as Transform;
            if (tr != null && AnyRemoteWithin(tr.position, VehiclePhysicsRadius))
            {
                enabled = true;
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

        private static bool BeforeItemToggle(Component __instance, ref bool enabled)
        {
            if (!multiplayerActive || enabled || __instance == null)
            {
                return true;
            }

            if (AnyRemoteWithin(__instance.transform.position, ItemActiveRadius))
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
            // When another player is outside while the local player enters an indoor sector, skip MOP's
            // indoor sector cull so shared world objects stay visible/synced for both players.
            if (multiplayerActive && anyRemoteFarFromLocal)
            {
                return false;
            }

            return true;
        }
    }
}
