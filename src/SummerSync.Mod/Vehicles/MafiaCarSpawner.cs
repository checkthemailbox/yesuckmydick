using System;
using System.Collections.Generic;
using System.Globalization;
using HutongGames.PlayMaker;
using SummerSync.Core.Logging;
using SummerSync.Core.World;
using SummerSync.Unity.World;
using UnityEngine;

namespace SummerSync.Unity.Vehicles
{
    /// <summary>Where the host starts a spawned mafia car, as sent under "host/mafia" and described in logs.</summary>
    internal struct MafiaSpawnPlan
    {
        public int[] Payload;
        public string Label;
        public float Distance;
    }

    /// <summary>
    /// The temporary car of a mafia drive-by when no moving traffic is near a player. The host chooses a point
    /// on one of the game's road routes (HomeRoad, DirtRoad, Highway, Village or BusRoute) 22-40 m from the
    /// target and sends it under "host/mafia"; every game then builds the same car from the game's own highway
    /// traffic, pauses its driving scripts, and moves it past the target along that road. Nothing of the game's
    /// own traffic is borrowed, moved or switched on, and no car is ever spawned off the roads.
    /// </summary>
    internal sealed class MafiaCarSpawner
    {
        private const string TrafficRoot = "TRAFFIC";
        private const string RoutesPath = "Routes";
        private const string HighwayPath = "VehiclesHighway";
        private const float MinOtherPlayerDistance = 14f;

        // The highway cars in the order a clean-looking, simple donor is preferred; POLSA pulls a trailer and
        // MENACE has extra state machines, so both are kept for last.
        private static readonly string[] DonorOrder = { "VICTRO", "LAMORE", "FITTAN", "SVOBODA", "TRUCK", "MENACE", "POLSA" };

        private sealed class Route
        {
            public RoadPoint[] Points;
            public bool Closed;
        }

        private readonly Dictionary<int, Route> routes = new Dictionary<int, Route>();
        private Transform routesRoot;
        private bool routesLoaded;
        private GameObject container;
        private GameObject car;
        private FollowedCar followed;
        private MafiaStart start;
        private bool active;

        /// <summary>Whether this machine is showing a copy of the car (false if no donor car was found).</summary>
        internal bool CarVisible
        {
            get { return car != null; }
        }

        /// <summary>Whether that player stands within the road limit of a road or the highway.</summary>
        internal bool IsNearRoad(Transform target)
        {
            if (target == null) return false;
            EnsureRoutes();
            Vector3 at = target.position;
            float limitSquared = MafiaDriveBy.MaxPassDistance * MafiaDriveBy.MaxPassDistance;
            for (int r = 0; r < MafiaDriveBy.RoadRouteIds.Length; r++)
            {
                Route route;
                if (!routes.TryGetValue(MafiaDriveBy.RoadRouteIds[r], out route)) continue;
                RoadPoint[] points = route.Points;
                for (int i = 0; i < points.Length; i++)
                {
                    float dx = points[i].X - at.x;
                    float dz = points[i].Z - at.z;
                    if (dx * dx + dz * dz <= limitSquared) return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Host: picks a start on <paramref name="wantedRoute"/> (or any road route when it is negative) that
        /// appears 22-40 m from the target, drives past it within the three seconds on the road, and stays clear
        /// of every player and parked vehicle. Returns false when the target is not near a road or highway.
        /// </summary>
        internal bool TryPrepareRouteStart(Transform target, int wantedRoute, float roll, double now, int targetId, IList<Vector3> crowdedAt, out MafiaSpawnPlan plan)
        {
            plan = default(MafiaSpawnPlan);
            if (target == null) return false;
            EnsureRoutes();
            Vector3 at = target.position;
            float maxTravel = MafiaDriveBy.DriveSpeed * (float)MafiaDriveBy.Duration;
            float ideal = (MafiaDriveBy.MinSpawnDistance + MafiaDriveBy.MaxSpawnDistance) * 0.5f;
            bool found = false;
            int bestRoute = -1;
            float bestScore = float.MaxValue;
            MafiaRouteSpawn best = default(MafiaRouteSpawn);
            int routeCount = wantedRoute >= 0 ? 1 : MafiaDriveBy.RoadRouteIds.Length;

            for (int r = 0; r < routeCount; r++)
            {
                int id = wantedRoute >= 0 ? wantedRoute : MafiaDriveBy.RoadRouteIds[r];
                if (!MafiaDriveBy.IsRoadRoute(id)) continue;
                Route route;
                if (!routes.TryGetValue(id, out route)) continue;
                MafiaRouteSpawn spawn;
                if (!MafiaDriveBy.TryPickRouteSpawn(route.Points, route.Closed, at.x, at.z, MafiaDriveBy.MinSpawnDistance, MafiaDriveBy.MaxSpawnDistance, MafiaDriveBy.MaxPassDistance, maxTravel, roll, out spawn)) continue;
                MafiaSpot startSpot;
                if (!MafiaDriveBy.TrySampleRoute(route.Points, route.Closed, spawn.StartIndex, spawn.Direction, spawn.LaneOffset, 0f, 0.0, MafiaDriveBy.CarHeight, out startSpot)) continue;
                if (TooCloseToPlayers(startSpot.X, startSpot.Z, crowdedAt)) continue;
                if (BlockedByVehicle(startSpot.X, startSpot.Y, startSpot.Z)) continue;
                float score = spawn.PassDistance + Math.Abs(spawn.Distance - ideal) * 0.35f + spawn.Distance * 0.05f;
                if (!found || score < bestScore)
                {
                    found = true;
                    bestScore = score;
                    bestRoute = id;
                    best = spawn;
                }
            }

            if (!found) return false;
            plan.Payload = MafiaWire.PackRoute(bestRoute, best.StartIndex, best.Direction, best.LaneOffset, MafiaDriveBy.DriveSpeed, targetId, now);
            plan.Label = MafiaDriveBy.RouteNames[bestRoute];
            plan.Distance = best.Distance;
            return true;
        }

        /// <summary>Every game: begins showing the car the host described and places it at the event's start pose.</summary>
        internal void Begin(MafiaStart value)
        {
            Clear();
            start = value;
            active = true;
            if (value.Kind == MafiaWire.KindRoute) EnsureRoutes();
            SpawnClone();
            Update(value.StartSeconds);
        }

        /// <summary>Every game: moves the car to where it is at <paramref name="now"/> in the session clock.</summary>
        internal void Update(double now)
        {
            if (!active) return;
            MafiaSpot spot;
            if (!Evaluate(now - start.StartSeconds, out spot)) return;
            if (car != null)
            {
                car.transform.position = new Vector3(spot.X, spot.Y, spot.Z);
                car.transform.rotation = Quaternion.Euler(0f, spot.Yaw, 0f);
            }

            if (followed != null)
            {
                followed.KeepOff();
                followed.ShowControls(start.Speed, 1500f + start.Speed * 110f, false);
            }
        }

        /// <summary>Every game: where the car is at <paramref name="now"/>, even when no copy could be shown.</summary>
        internal bool TryGetPosition(double now, out Vector3 position)
        {
            position = Vector3.zero;
            MafiaSpot spot;
            if (!Evaluate(now - start.StartSeconds, out spot)) return false;
            position = new Vector3(spot.X, spot.Y, spot.Z);
            return true;
        }

        /// <summary>Removes the temporary car and forgets the event.</summary>
        internal void Clear()
        {
            active = false;
            followed = null;
            car = null;
            if (container != null)
            {
                container.SetActive(false);
                UnityEngine.Object.Destroy(container);
                container = null;
            }
        }

        private bool Evaluate(double age, out MafiaSpot spot)
        {
            spot = default(MafiaSpot);
            if (!active || start.Kind != MafiaWire.KindRoute) return false;
            Route route;
            if (!routes.TryGetValue(start.RouteId, out route)) return false;
            return MafiaDriveBy.TrySampleRoute(route.Points, route.Closed, start.StartIndex, start.Direction, start.LaneOffset, start.Speed, age, MafiaDriveBy.CarHeight, out spot);
        }

        private void SpawnClone()
        {
            if (car != null) return;
            if (start.Kind != MafiaWire.KindRoute) return;
            Transform donor = FindDonor();
            if (donor == null)
            {
                ModRuntime.Log.Warning(LogCategory.Vehicle, "Mafia drive-by: no highway traffic car was found to copy; the drive-by runs without a visible car.");
                return;
            }

            try
            {
                // Copy the donor without touching the donor itself: toggling a live highway car off and on would
                // restart its PlayMaker scripts. The copy is switched off at once, before any frame runs it.
                GameObject copy = (GameObject)UnityEngine.Object.Instantiate(donor.gameObject);
                if (copy == null) return;
                copy.SetActive(false);
                container = new GameObject("SummerSyncMafiaDriveBy");
                container.SetActive(false);
                copy.name = "MafiaDriveByCar";
                copy.transform.parent = container.transform;
                ES2Auto[] savers = copy.GetComponentsInChildren<ES2Auto>(true);
                for (int i = 0; i < savers.Length; i++)
                {
                    if (savers[i] != null) UnityEngine.Object.Destroy(savers[i]);
                }

                // The show car is moved by the mod; its death trigger must not kill anyone it passes.
                Transform death = copy.transform.Find("DeathColl");
                if (death != null) death.gameObject.SetActive(false);

                // Keep the game's route driving scripts from even starting on the copy.
                PlayMakerFSM[] machines = copy.GetComponentsInChildren<PlayMakerFSM>(true);
                for (int i = 0; i < machines.Length; i++)
                {
                    if (Array.IndexOf(TrafficSync.DrivingMachines, machines[i].FsmName) >= 0) machines[i].enabled = false;
                }

                container.SetActive(true);
                copy.SetActive(true);
                Rigidbody body = copy.GetComponent<Rigidbody>();
                if (body == null)
                {
                    Clear();
                    return;
                }

                car = copy;
                followed = new FollowedCar(copy.transform, body, TrafficSync.DrivingMachines);
                followed.StartFollowing();
            }
            catch (Exception exception)
            {
                ModRuntime.Log.Warning(LogCategory.Vehicle, "Mafia drive-by: could not copy a highway traffic car for the drive-by (" + exception.Message + "); it runs without a visible car.");
                Clear();
            }
        }

        private void EnsureRoutes()
        {
            GameObject traffic = GameObject.Find("/" + TrafficRoot);
            Transform root = traffic == null ? null : traffic.transform.Find(RoutesPath);
            if (root == null)
            {
                routes.Clear();
                routesRoot = null;
                routesLoaded = false;
                return;
            }

            if (routesLoaded && root == routesRoot) return;
            routesRoot = root;
            routesLoaded = true;
            routes.Clear();
            for (int id = 0; id < MafiaDriveBy.RouteNames.Length; id++)
            {
                Transform routeAt = root.Find(MafiaDriveBy.RouteNames[id]);
                if (routeAt == null) continue;
                var ordered = new List<KeyValuePair<int, Transform>>();
                for (int i = 0; i < routeAt.childCount; i++)
                {
                    Transform child = routeAt.GetChild(i);
                    int index;
                    if (!int.TryParse(child.name, NumberStyles.Integer, CultureInfo.InvariantCulture, out index)) continue;
                    ordered.Add(new KeyValuePair<int, Transform>(index, child));
                }

                if (ordered.Count < 2) continue;
                ordered.Sort((a, b) => a.Key.CompareTo(b.Key));
                var points = new RoadPoint[ordered.Count];
                for (int i = 0; i < ordered.Count; i++)
                {
                    Vector3 p = ordered[i].Value.position;
                    points[i] = new RoadPoint(p.x, p.y, p.z);
                }

                float total = 0f;
                for (int i = 1; i < points.Length; i++)
                {
                    total += MafiaDriveBy.HorizontalDistance(points[i - 1].X, points[i - 1].Z, points[i].X, points[i].Z);
                }

                float average = total / (points.Length - 1);
                float gap = MafiaDriveBy.HorizontalDistance(points[0].X, points[0].Z, points[points.Length - 1].X, points[points.Length - 1].Z);
                var route = new Route();
                route.Points = points;
                route.Closed = gap <= Math.Max(15f, average * 2.2f);
                routes[id] = route;
            }
        }

        private static bool TooCloseToPlayers(float x, float z, IList<Vector3> crowdedAt)
        {
            if (crowdedAt == null) return false;
            float minimum = MinOtherPlayerDistance * MinOtherPlayerDistance;
            for (int i = 0; i < crowdedAt.Count; i++)
            {
                float dx = crowdedAt[i].x - x;
                float dz = crowdedAt[i].z - z;
                if (dx * dx + dz * dz < minimum) return true;
            }

            return false;
        }

        // A parked or moving vehicle, or a player, where the show car would appear.
        private static bool BlockedByVehicle(float x, float y, float z)
        {
            Collider[] hits = Physics.OverlapSphere(new Vector3(x, y + 1.0f, z), 2.0f);
            for (int i = 0; i < hits.Length; i++)
            {
                Collider collider = hits[i];
                if (collider == null || collider.isTrigger) continue;
                if (collider.attachedRigidbody != null) return true;
                if (collider.GetComponent<CharacterController>() != null) return true;
            }

            return false;
        }

        private static Transform FindDonor()
        {
            GameObject traffic = GameObject.Find("/" + TrafficRoot);
            Transform highway = traffic == null ? null : traffic.transform.Find(HighwayPath);
            if (highway == null) return null;
            Transform fallback = null;
            for (int p = 0; p < DonorOrder.Length; p++)
            {
                for (int i = 0; i < highway.childCount; i++)
                {
                    Transform child = highway.GetChild(i);
                    if (child.name != DonorOrder[p] || !UsableDonor(child)) continue;
                    if (HasTrailer(child))
                    {
                        if (fallback == null) fallback = child;
                        continue;
                    }

                    return child;
                }
            }

            if (fallback != null) return fallback;
            for (int i = 0; i < highway.childCount; i++)
            {
                Transform child = highway.GetChild(i);
                if (UsableDonor(child)) return child;
            }

            return null;
        }

        private static bool UsableDonor(Transform child)
        {
            return child.GetComponent<Rigidbody>() != null
                && child.GetComponent<CarDynamics>() != null
                && child.GetComponent<Drivetrain>() != null;
        }

        private static bool HasTrailer(Transform child)
        {
            for (int c = 0; c < child.childCount; c++)
            {
                if (child.GetChild(c).GetComponent<CarDynamics>() != null) return true;
            }

            return false;
        }
    }
}
