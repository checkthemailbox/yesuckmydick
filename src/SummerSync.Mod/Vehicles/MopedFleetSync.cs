using System;
using System.Collections.Generic;
using HutongGames.PlayMaker;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.Vehicles;
using SummerSync.Core.World;
using UnityEngine;

namespace SummerSync.Unity.Vehicles
{
    /// <summary>
    /// The extra Jonnez mopeds at the house: one for everyone in the session, counted once for the session's
    /// highest number of players. Every machine of a build that knows them makes the same numbered copies when
    /// the host's tally says how many there are; the copies then pair by their keys like every other vehicle.
    /// Nobody's copy is removed when a player leaves, so a moped is never deleted under someone riding it.
    /// </summary>
    internal sealed class MopedFleetSync
    {
        internal const string CountKey = "lakesync/mopeds";
        private const string BaseNick = "jonnez";
        private const int HardLimit = 32;
        private const float FullTankLitres = 3.5f;
        private static readonly Vector3 Anchor = new Vector3(-19.73f, -0.367f, 6.077f);
        private static readonly Quaternion Parked = new Quaternion(0f, 0f, 0.08301217f, 0.99654853f);
        private static readonly string[] OwnChildren =
        {
            "MESH", "LOD", "FuelTank", "Kickstand", "Colliders", "DeadBody", "Starter", "CoG", "Wheels", "StagingWheel", "TrafficTrigger", "ItemTrigger",
        };

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly VehiclePresenter vehicles;
        private readonly HashSet<int> registered = new HashSet<int>();
        private readonly HashSet<int> failed = new HashSet<int>();
        private readonly Dictionary<int, GameObject> spawned = new Dictionary<int, GameObject>();
        private TallyReplication current;
        private GameObject template;
        private bool templateFailed;
        private int highest;
        private bool hostKnows;
        private bool hostPublished;
        private bool asked;

        public MopedFleetSync(Logger log, NetworkManager manager, VehiclePresenter vehicles)
        {
            this.log = log;
            this.manager = manager;
            this.vehicles = vehicles;
        }

        public bool LateUpdate(double now, Transform localPlayer)
        {
            TallyReplication tallies = manager.Tallies;
            if (tallies != current)
            {
                if (current != null)
                {
                    current.StateWanted -= OnStateWanted;
                }

                current = tallies;
                hostKnows = false;
                hostPublished = false;
                asked = false;
                highest = localPlayer == null ? 0 : ExistingHighest();
                if (current != null)
                {
                    current.StateWanted += OnStateWanted;
                }
            }

            if (localPlayer == null)
            {
                registered.Clear();
                failed.Clear();
                spawned.Clear();
                template = null;
                templateFailed = false;
                if (current == null)
                {
                    highest = 0;
                    hostPublished = false;
                }

                return false;
            }

            if (current == null || manager.Session == null || manager.Session.State != SessionState.Connected)
            {
                return false;
            }

            if (manager.Session.Role == SessionRole.Host)
            {
                int players = Math.Max(1, manager.Session.Players.Count);
                if (players > highest)
                {
                    highest = Math.Min(players, HardLimit);
                    hostPublished = false;
                }

                if (!hostPublished && highest > 0)
                {
                    hostPublished = true;
                    current.Set(CountKey, new[] { highest });
                }
            }
            else if (!asked)
            {
                asked = true;
                current.RequestAll();
            }

            if (manager.Session.Role != SessionRole.Host && !hostKnows)
            {
                return false;
            }

            bool changed = false;
            int wanted = Math.Max(1, Math.Min(highest, HardLimit));
            if (wanted >= 2)
            {
                PrepareTemplate();
            }

            for (int index = 2; index <= wanted; index++)
            {
                changed |= EnsureCopy(index);
            }

            return changed;
        }

        private void OnStateWanted(string name, int[] values)
        {
            if (name != CountKey || values == null || values.Length == 0)
            {
                return;
            }

            hostKnows = true;
            highest = Math.Max(highest, Math.Max(1, Math.Min(values[0], HardLimit)));
        }

        private bool EnsureCopy(int index)
        {
            GameObject already;
            if (spawned.TryGetValue(index, out already) && already != null)
            {
                return false;
            }

            if (failed.Contains(index))
            {
                return false;
            }

            string rootName = RootName(index);
            string nick = BaseNick + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string key = Key(index);
            VehicleDefinition definition = vehicles.RegisterCopyOf(BaseNick, rootName, nick, key);
            if (definition == null)
            {
                return false;
            }

            bool first = registered.Add(index);
            Transform existing = VehiclePresenter.FindRoot(rootName);
            if (existing != null)
            {
                spawned[index] = existing.gameObject;
                return first;
            }

            VehicleDefinition source = BaseDefinition();
            Transform donor = source == null ? null : VehiclePresenter.FindRoot(source.RootName);
            if (donor == null || !donor.gameObject.activeInHierarchy)
            {
                return first;
            }

            Transform blank = Template(donor);
            if (blank == null)
            {
                return first;
            }

            try
            {
                GameObject copy = InstantiateWithoutForeignChildren(blank);
                copy.name = rootName;
                copy.transform.position = Place(index);
                copy.transform.rotation = Parked;
                ResetBodies(copy);
                ResetState(copy.transform, definition);
                copy.SetActive(true);
                spawned[index] = copy;
                log.Info(LogCategory.Vehicle, "Moped " + index + " of " + Math.Max(1, highest) + " made at the house as '" + rootName + "'.");
                return true;
            }
            catch (Exception exception)
            {
                failed.Add(index);
                log.Error(LogCategory.Vehicle, "Making moped copy '" + rootName + "' failed. " + exception);
                return first;
            }
        }

        private void PrepareTemplate()
        {
            if (template != null || templateFailed)
            {
                return;
            }

            VehicleDefinition source = BaseDefinition();
            Transform donor = source == null ? null : VehiclePresenter.FindRoot(source.RootName);
            if (donor != null && donor.gameObject.activeInHierarchy)
            {
                Template(donor);
            }
        }

        private Transform Template(Transform donor)
        {
            if (template != null)
            {
                return template.transform;
            }

            if (templateFailed)
            {
                return null;
            }

            try
            {
                GameObject blank = InstantiateWithoutForeignChildren(donor);
                blank.name = "SummerSync Jonnez template";
                blank.transform.position = Anchor;
                blank.transform.rotation = Parked;
                ResetBodies(blank);
                blank.SetActive(false);
                template = blank;
                log.Info(LogCategory.Vehicle, "A clean Jonnez copy is kept inactive for the session's extra mopeds.");
                return blank.transform;
            }
            catch (Exception exception)
            {
                templateFailed = true;
                log.Error(LogCategory.Vehicle, "Keeping a clean Jonnez copy for the session's extra mopeds failed. " + exception);
                return null;
            }
        }

        private static GameObject InstantiateWithoutForeignChildren(Transform donor)
        {
            var aside = new List<ChildHome>();
            for (int i = donor.childCount - 1; i >= 0; i--)
            {
                Transform child = donor.GetChild(i);
                if (Array.IndexOf(OwnChildren, child.name) < 0)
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
                RemoveForeignChildren(copy.transform);
                StripSaveComponents(copy);
            }

            return copy;
        }

        private static void StripSaveComponents(GameObject copy)
        {
            ES2Auto[] savers = copy.GetComponentsInChildren<ES2Auto>(true);
            for (int i = 0; i < savers.Length; i++)
            {
                if (savers[i] != null)
                {
                    UnityEngine.Object.Destroy(savers[i]);
                }
            }
        }

        private static int ExistingHighest()
        {
            int found = 1;
            for (int index = 2; index <= HardLimit; index++)
            {
                if (VehiclePresenter.FindRoot(RootName(index)) != null)
                {
                    found = index;
                }
            }

            return found;
        }

        private VehicleDefinition BaseDefinition()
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

        private static Vector3 Place(int index)
        {
            int slot = index - 2;
            float[] along = { 1.7f, -1.7f, 3.4f, -3.4f };
            int row = slot / along.Length;
            return Anchor + new Vector3(-1.2f - 1.2f * row, 0f, along[slot % along.Length]);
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
                if (child == null)
                {
                    return;
                }

                child.parent = parent;
                child.localPosition = position;
                child.localRotation = rotation;
                child.localScale = scale;
            }
        }

        private static void RemoveForeignChildren(Transform root)
        {
            var foreign = new List<GameObject>();
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (Array.IndexOf(OwnChildren, child.name) < 0)
                {
                    foreign.Add(child.gameObject);
                }
            }

            for (int i = 0; i < foreign.Count; i++)
            {
                UnityEngine.Object.Destroy(foreign[i]);
            }
        }

        private static void ResetBodies(GameObject copy)
        {
            Rigidbody[] bodies = copy.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < bodies.Length; i++)
            {
                bodies[i].velocity = Vector3.zero;
                bodies[i].angularVelocity = Vector3.zero;
                if (bodies[i].transform == copy.transform)
                {
                    bodies[i].isKinematic = false;
                    bodies[i].interpolation = RigidbodyInterpolation.None;
                }

                bodies[i].WakeUp();
            }
        }

        private static void ResetState(Transform root, VehicleDefinition definition)
        {
            Transform tankAt = root.Find("FuelTank");
            PlayMakerFSM data = tankAt == null ? null : Machine(tankAt, "Data");
            FsmFloat fuel = data == null ? null : data.FsmVariables.FindFsmFloat("FuelLevel");
            if (fuel != null)
            {
                fuel.Value = FullTankLitres;
            }

            Transform starterAt = definition.StarterPath == null ? null : root.Find(definition.StarterPath);
            PlayMakerFSM starter = starterAt == null ? null : Machine(starterAt, definition.StarterMachine);
            if (starter != null)
            {
                FsmBool starting = starter.FsmVariables.FindFsmBool("Starting");
                if (starting != null)
                {
                    starting.Value = false;
                }

                FsmBool shutOff = starter.FsmVariables.FindFsmBool("ShutOff");
                if (shutOff != null)
                {
                    shutOff.Value = false;
                }
            }
        }

        private static PlayMakerFSM Machine(Transform at, string name)
        {
            PlayMakerFSM[] machines = at.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < machines.Length; i++)
            {
                if (machines[i].FsmName == name)
                {
                    return machines[i];
                }
            }

            return null;
        }

        internal static string RootName(int index)
        {
            return "JONNEZ ES(Clone) LS" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        internal static string Key(int index)
        {
            return "lakesync-jonnez-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
