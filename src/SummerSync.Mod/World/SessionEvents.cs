using System;
using System.Collections.Generic;
using MSCLoader;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.Players;
using SummerSync.Core.World;
using SummerSync.Unity.Players;
using SummerSync.Unity.Vehicles;
using UnityEngine;
using Random = UnityEngine.Random;

namespace SummerSync.Unity.World
{
    internal sealed class SessionEvents
    {
        private const SessionRules Defaults = SessionRules.Roamers | SessionRules.RunOvers;
        private const string RulesKey = "host/rules";
        private const string RobKey = "request/rob";
        private const string ShopKey = "host/till/0";
        private const string PubKey = "host/till/1";
        private const string MafiaKey = MafiaWire.Key;
        private const double HoldSeconds = 2;
        private const KeyCode RobberyKey = KeyCode.Z;
        private const float PromptRangeSquared = 2.3f * 2.3f;
        private const float EncounterRangeSquared = MafiaDriveBy.EncounterRange * MafiaDriveBy.EncounterRange;
        private const float EffectsRangeSquared = MafiaDriveBy.EffectsRange * MafiaDriveBy.EffectsRange;

        private static SessionEvents active;
        private static SettingsText status;
        private static string testStatus = "Drive-by test: not run";

        private readonly NetworkManager manager;
        private readonly PlayerPresenter players;
        private readonly TrafficSync traffic;
        private readonly StoreSync store;
        private readonly PubSync pub;
        private readonly MoneySync money;
        private readonly RoamingNpcSync npcs;
        private readonly DeathSync deaths;
        private readonly Dictionary<byte, int> requests = new Dictionary<byte, int>();
        private readonly int[] tillEnds = new int[2];

        private NetSession session;
        private TallyReplication tallies;
        private TillCooldown cooldowns = new TillCooldown();
        private Transform local;
        private SessionRules rules = Defaults;
        private bool hosting;
        private bool hudBlocked;
        private bool releaseRequired;
        private int nearTill = -1;
        private int heldTill = -1;
        private double heldAt;
        private string robberyNotice;
        private double noticeUntil;
        private readonly MafiaCarSpawner mafiaCars = new MafiaCarSpawner();
        private double nextMafiaScan;
        private int lastMafiaStart = -1;
        private int mafiaCar = -1;
        private bool mafiaSpawned;
        private byte mafiaTarget;
        private double mafiaStart;
        private int pulses;
        private bool mafiaNearby;
        private bool testQueued;

        private bool MafiaActive
        {
            get { return mafiaSpawned || mafiaCar >= 0; }
        }

        internal SessionEvents(NetworkManager manager, PlayerPresenter players, TrafficSync traffic, StoreSync store, PubSync pub, MoneySync money, RoamingNpcSync npcs, DeathSync deaths)
        {
            this.manager = manager;
            this.players = players;
            this.traffic = traffic;
            this.store = store;
            this.pub = pub;
            this.money = money;
            this.npcs = npcs;
            this.deaths = deaths;
            active = this;
            RefreshStatus();
        }

        internal static void Bind(SettingsText text)
        {
            status = text;
            RefreshStatus();
        }

        internal static bool Enabled(SessionRules flag)
        {
            return active == null || active.tallies == null
                ? flag == SessionRules.Roamers || flag == SessionRules.RunOvers
                : (active.rules & flag) != 0;
        }

        internal static void Toggle(SessionRules flag)
        {
            SessionEvents events = active;
            if (events == null || events.local == null || !events.IsHost() || (flag & SessionRules.All) != flag) return;
            events.ApplyRules(events.rules ^ flag);
            events.PublishRules();
            if ((flag & SessionRules.Mafia) != 0 && (events.rules & SessionRules.Mafia) == 0)
            {
                events.tallies.Set(MafiaKey, new[] { -1, 0, 0 });
            }
        }

        internal static void TestMafia()
        {
            SessionEvents events = active;
            if (events == null || !events.IsHost())
            {
                SetTestStatus("Drive-by test: host session required");
                return;
            }

            if (events.local == null)
            {
                SetTestStatus("Drive-by test: enter the world first");
                return;
            }

            events.testQueued = true;
            SetTestStatus("Drive-by test: spawning a car on the road");
        }

        private static void SetTestStatus(string message)
        {
            testStatus = message;
            RefreshStatus();
        }

        internal void LateUpdate(Transform player, bool blocked)
        {
            NetSession next = manager.Session;
            bool connected = next != null && next.State == SessionState.Connected && (player != null || (tallies != null && session == next));
            bool host = connected && manager.Mode == NetworkMode.Host && next.Role == SessionRole.Host;
            bool client = connected && manager.Mode == NetworkMode.Client && next.Role == SessionRole.Client;
            TallyReplication nextTallies = host || client ? manager.Tallies : null;
            local = player;
            hudBlocked = blocked || deaths.LocalDying;
            if (nextTallies != tallies || (nextTallies != null && (next != session || host != hosting)))
            {
                ChangeWorld(next, nextTallies, host);
            }

            if (local == null)
            {
                nearTill = -1;
                heldTill = -1;
                releaseRequired = Input.GetKey(RobberyKey);
                requests.Clear();
                if (MafiaActive) ClearMafia();
            }
            if (local == null || !IsBound() || !session.IsClockSynced) return;
            double now = session.SessionTime;
            if (IsHost())
            {
                foreach (KeyValuePair<byte, int> request in requests)
                {
                    TryRob(request.Value, request.Key, now);
                }
                requests.Clear();
            }

            UpdateTill(now);
            if (IsHost() && testQueued) RunMafiaTest(now);
            if (IsHost()) FindMafia(now);
            UpdateMafia(now);
        }

        internal bool CanStartRobbery(Transform player)
        {
            if (!IsBound() || !session.IsClockSynced || player == null || deaths.LocalDying || (rules & SessionRules.Robberies) == 0) return false;
            int site = NearTill(player.position);
            return site >= 0 && session.SessionTime >= tillEnds[site];
        }

        private void ChangeWorld(NetSession next, TallyReplication nextTallies, bool host)
        {
            if (tallies != null)
            {
                tallies.StateWanted -= OnState;
                tallies.ChangeWanted -= OnChange;
                store.LootTaken -= CreditLoot;
            }

            store.CancelLoot();
            cooldowns = new TillCooldown();
            Array.Clear(tillEnds, 0, tillEnds.Length);
            requests.Clear();
            nearTill = -1;
            heldTill = -1;
            releaseRequired = Input.GetKey(RobberyKey);
            robberyNotice = null;
            lastMafiaStart = -1;
            testQueued = false;
            ClearMafia();
            tallies = nextTallies;
            session = nextTallies != null ? next : null;
            hosting = nextTallies != null && host;
            rules = hosting ? SessionRules.All : Defaults;

            if (tallies != null)
            {
                tallies.StateWanted += OnState;
                tallies.ChangeWanted += OnChange;
                if (IsHost())
                {
                    store.LootTaken += CreditLoot;
                    nextMafiaScan = session.SessionTime + 30;
                    PublishRules();
                    tallies.Set(MafiaKey, new[] { -1, 0, 0 });
                    tallies.Set(ShopKey, new[] { 0, 0, 0 });
                    tallies.Set(PubKey, new[] { 0, 0, 0 });
                }
                else
                {
                    tallies.RequestAll();
                }
            }

            RefreshStatus();
        }

        private bool IsBound()
        {
            return tallies != null && tallies == manager.Tallies && session == manager.Session && session.State == SessionState.Connected;
        }

        private bool IsHost()
        {
            return IsBound() && manager.Mode == NetworkMode.Host && session.Role == SessionRole.Host;
        }

        private static void RefreshStatus()
        {
            if (status == null) return;
            string role = active != null && active.IsHost() ? "Host" : "Host only";
            status.SetValue(role + " | Mafia drive-bys: " + RuleText(SessionRules.Mafia)
                + " | Robberies: " + RuleText(SessionRules.Robberies)
                + "\nExtra pedestrians: " + RuleText(SessionRules.Roamers)
                + " | Run-over deaths: " + RuleText(SessionRules.RunOvers)
                + "\n" + testStatus);
        }

        private static string RuleText(SessionRules flag)
        {
            return Enabled(flag) ? "On" : "Off";
        }

        private void PublishRules()
        {
            tallies.Set(RulesKey, new[] { (int)rules, 0 });
        }

        private void ApplyRules(SessionRules next)
        {
            rules = next;
            if ((rules & SessionRules.Robberies) == 0)
            {
                store.CancelLoot();
                requests.Clear();
                nearTill = -1;
                heldTill = -1;
                releaseRequired = Input.GetKey(RobberyKey);
                robberyNotice = null;
            }

            if ((rules & SessionRules.Mafia) == 0) ClearMafia();
            RefreshStatus();
        }

        private void OnState(string key, int[] values)
        {
            if (!IsBound() || manager.Mode != NetworkMode.Client || session.Role != SessionRole.Client) return;
            if (key == RulesKey && values.Length == 2)
            {
                ApplyRules((SessionRules)values[0] & SessionRules.All);
            }
            else if (key == ShopKey || key == PubKey)
            {
                ApplyTill(key == ShopKey ? 0 : 1, values, tallies.CatchingUp);
            }
            else if (key == MafiaKey)
            {
                ApplyMafia(values, tallies.CatchingUp);
            }
        }

        private void OnChange(string key, int[] values, byte sender)
        {
            if (key == RobKey && values.Length == 1 && values[0] >= 1 && values[0] <= 2
                && local != null && IsHost() && !tallies.CatchingUp && (rules & SessionRules.Robberies) != 0)
            {
                requests[sender] = values[0] - 1;
            }
        }

        private Transform Register(int site)
        {
            return site == 0 ? store.Register : pub.Register;
        }

        private int NearTill(Vector3 position)
        {
            int nearest = -1;
            float best = PromptRangeSquared;
            for (int site = 0; site < tillEnds.Length; site++)
            {
                Transform register = Register(site);
                if (register == null || !register.gameObject.activeInHierarchy) continue;
                float distance = (register.position - position).sqrMagnitude;
                if (distance <= best)
                {
                    best = distance;
                    nearest = site;
                }
            }
            return nearest;
        }

        private void UpdateTill(double now)
        {
            bool pressed = Input.GetKey(RobberyKey);
            if (!pressed)
            {
                heldTill = -1;
                releaseRequired = false;
            }

            nearTill = !hudBlocked && (rules & SessionRules.Robberies) != 0 ? NearTill(local.position) : -1;
            if (nearTill < 0 || now < tillEnds[nearTill] || (heldTill >= 0 && heldTill != nearTill))
            {
                heldTill = -1;
                releaseRequired = pressed;
                return;
            }

            if (!pressed || releaseRequired) return;
            if (heldTill < 0)
            {
                heldTill = nearTill;
                heldAt = now;
            }
            if (now - heldAt < HoldSeconds) return;

            int site = heldTill;
            releaseRequired = true;
            heldTill = -1;
            if (IsHost()) TryRob(site, session.LocalPlayerId, now);
            else tallies.Tell(RobKey, null, new[] { site + 1 });
        }

        private void TryRob(int site, byte who, double now)
        {
            if (local == null || !IsHost() || site < 0 || site >= tillEnds.Length || (rules & SessionRules.Robberies) == 0) return;
            Transform register = Register(site);
            Transform robber = PlayerBody(who);
            if (register == null || robber == null || !cooldowns.Ready(site, now, (robber.position - register.position).sqrMagnitude, rules)) return;

            int amount = Random.Range(220, 501);
            if (!money.Credit(amount)) return;
            if (site == 0) store.ArmLoot(ModRuntime.Network.Now);
            cooldowns.Paid(site, now);
            int[] result = { (int)Math.Ceiling(now + TillCooldown.Seconds), amount, who };
            ApplyTill(site, result, false);
            tallies.Set(site == 0 ? ShopKey : PubKey, result);
        }

        private void CreditLoot(float amount)
        {
            if (local != null && IsHost() && (rules & SessionRules.Robberies) != 0) money.Credit(amount);
        }

        private void ApplyTill(int site, int[] values, bool catchingUp)
        {
            if (values.Length != 3 || values[0] < 0) return;
            int previous = tillEnds[site];
            if (values[0] != 0 && values[0] <= previous) return;
            tillEnds[site] = values[0];
            if (catchingUp || (rules & SessionRules.Robberies) == 0 || values[0] == 0
                || values[1] < 220 || values[1] > 500 || !session.IsClockSynced) return;

            double now = session.SessionTime;
            if (now > values[0] - TillCooldown.Seconds + 6) return;
            robberyNotice = (site == 0 ? "Shop" : "Pub") + " till robbed: " + values[1] + " mk";
            if (site == 0) robberyNotice += "\nCheck out within 45s: up to 750 mk back";
            noticeUntil = now + 6;
        }

        private Transform PlayerBody(byte id)
        {
            if (id == session.LocalPlayerId)
            {
                return local != null && local.gameObject.activeInHierarchy && !deaths.LocalDying ? local : null;
            }

            RemotePlayer remote = manager.Players == null ? null : manager.Players.Find(id);
            return RemoteBody(remote);
        }

        private Transform RemoteBody(RemotePlayer remote)
        {
            PlayerAvatar avatar;
            return remote != null && remote.Visible && remote.InWorld && !deaths.IsDead(remote.Id)
                && players.TryGetAvatar(remote.Id, out avatar) && avatar != null && avatar.IsShown ? avatar.RootTransform : null;
        }

        private void RunMafiaTest(double now)
        {
            testQueued = false;
            if ((rules & SessionRules.Mafia) == 0)
            {
                SetTestStatus("Drive-by test: mafia drive-bys are off");
                return;
            }

            if (MafiaActive)
            {
                SetTestStatus("Drive-by test: one is already active");
                return;
            }

            Transform self = PlayerBody(session.LocalPlayerId);
            if (self == null)
            {
                SetTestStatus("Drive-by test: player unavailable");
                return;
            }

            List<Vector3> crowded = PlayerPositions();
            MafiaSpawnPlan plan;
            if (!mafiaCars.TryPrepareRouteStart(self, -1, Random.value, now, session.LocalPlayerId, crowded, out plan))
            {
                SetTestStatus("Drive-by test: no road or highway nearby");
                return;
            }

            AnnounceSpawn("test", plan);
            StartMafia(now, plan.Payload);
            SetTestStatus(mafiaCars.CarVisible
                ? "Drive-by test: car spawned " + Mathf.RoundToInt(plan.Distance) + "m away on " + plan.Label
                : "Drive-by test: started, no car model");
        }

        private void FindMafia(double now)
        {
            if ((rules & SessionRules.Mafia) == 0 || MafiaActive || now < nextMafiaScan) return;
            nextMafiaScan = now + MafiaDriveBy.ScanInterval;

            // Only players on or near a road or the highway take part: no drive-by is started off-road.
            var bodies = new List<Transform>();
            var ids = new List<byte>();
            CollectPlayers(bodies, ids);
            var roadBodies = new List<Transform>();
            var roadIds = new List<byte>();
            for (int i = 0; i < bodies.Count; i++)
            {
                if (!mafiaCars.IsNearRoad(bodies[i])) continue;
                roadBodies.Add(bodies[i]);
                roadIds.Add(ids[i]);
            }

            if (roadBodies.Count == 0) return;
            int bestCar = -1;
            byte target = 0;
            float nearest = EncounterRangeSquared;
            for (int i = 0; i < traffic.CarCount; i++)
            {
                if (!traffic.IsMoving(i)) continue;
                Vector3 at = traffic.PassingCar(i).position;
                for (int p = 0; p < roadBodies.Count; p++)
                {
                    float distance = (at - roadBodies[p].position).sqrMagnitude;
                    if (distance > nearest) continue;
                    nearest = distance;
                    bestCar = i;
                    target = roadIds[p];
                }
            }

            if (Random.Range(0, 6) != 0) return;

            // Live traffic has its turn when there is some; otherwise, and half the time even then, a mafia
            // car is spawned on a road near a player, or randomly on the highway.
            if (bestCar >= 0 && Random.Range(0, 2) != 0)
            {
                StartMafia(now, MafiaWire.PackTraffic(bestCar, target, now));
                return;
            }

            int chosen = Random.Range(0, roadBodies.Count);
            Transform chosenBody = roadBodies[chosen];
            byte chosenId = roadIds[chosen];
            var crowded = new List<Vector3>(bodies.Count);
            for (int i = 0; i < bodies.Count; i++) crowded.Add(bodies[i].position);
            float roll = Random.value;
            MafiaSpawnPlan plan;
            bool highwayFirst = Random.Range(0, 2) == 0;
            if (highwayFirst && mafiaCars.TryPrepareRouteStart(chosenBody, MafiaDriveBy.HighwayRouteId, roll, now, chosenId, crowded, out plan))
            {
                AnnounceSpawn("highway", plan);
                StartMafia(now, plan.Payload);
                return;
            }

            if (mafiaCars.TryPrepareRouteStart(chosenBody, -1, roll, now, chosenId, crowded, out plan))
            {
                AnnounceSpawn("near player", plan);
                StartMafia(now, plan.Payload);
                return;
            }

            if (bestCar >= 0) StartMafia(now, MafiaWire.PackTraffic(bestCar, target, now));
        }

        private List<Vector3> PlayerPositions()
        {
            var bodies = new List<Transform>();
            var ids = new List<byte>();
            CollectPlayers(bodies, ids);
            var positions = new List<Vector3>(bodies.Count);
            for (int i = 0; i < bodies.Count; i++) positions.Add(bodies[i].position);
            return positions;
        }

        private void CollectPlayers(List<Transform> bodies, List<byte> ids)
        {
            Transform self = PlayerBody(session.LocalPlayerId);
            if (self != null)
            {
                bodies.Add(self);
                ids.Add(session.LocalPlayerId);
            }

            IList<RemotePlayer> remotes = manager.Players == null ? null : manager.Players.Remotes;
            for (int p = 0; remotes != null && p < remotes.Count; p++)
            {
                Transform body = RemoteBody(remotes[p]);
                if (body == null) continue;
                bodies.Add(body);
                ids.Add(remotes[p].Id);
            }
        }

        private static void AnnounceSpawn(string reason, MafiaSpawnPlan plan)
        {
            ModRuntime.Log.Info(LogCategory.Vehicle, "Mafia drive-by (" + reason + "): spawned a car on " + plan.Label + ", "
                + Mathf.RoundToInt(plan.Distance) + " m from the target player.");
        }

        private void StartMafia(double now, int[] values)
        {
            nextMafiaScan = MafiaDriveBy.NextScan(now, Random.value);
            ApplyMafia(values, false);
            tallies.Set(MafiaKey, values);
        }

        private void ApplyMafia(int[] values, bool catchingUp)
        {
            MafiaStart start;
            if (!MafiaWire.TryUnpack(values, out start)) return;
            if (start.Kind == MafiaWire.KindClear)
            {
                ClearMafia();
                return;
            }

            if (start.StartMs <= lastMafiaStart) return;
            lastMafiaStart = start.StartMs;
            if (catchingUp || (rules & SessionRules.Mafia) == 0 || !session.IsClockSynced) return;

            double age = session.SessionTime - start.StartSeconds;
            double maxAge = start.Kind == MafiaWire.KindTraffic ? 1.0 : MafiaDriveBy.Duration;
            if (age < -1 || age > maxAge) return;

            ClearMafia();
            if (start.Kind == MafiaWire.KindTraffic)
            {
                mafiaCar = start.TrafficCar;
            }
            else
            {
                mafiaSpawned = true;
                mafiaCars.Begin(start);
            }

            mafiaTarget = (byte)start.Target;
            mafiaStart = start.StartSeconds;
            pulses = 0;
        }

        private void UpdateMafia(double now)
        {
            mafiaNearby = false;
            if (!MafiaActive || now < mafiaStart) return;
            if (mafiaSpawned) mafiaCars.Update(now);
            double age = now - mafiaStart;
            if (MafiaDriveBy.IsOver(age))
            {
                ClearMafia();
                return;
            }

            Vector3 carPosition = Vector3.zero;
            bool hasCar;
            if (mafiaSpawned)
            {
                hasCar = mafiaCars.TryGetPosition(now, out carPosition);
            }
            else
            {
                Transform car = traffic.PassingCar(mafiaCar);
                hasCar = car != null;
                if (hasCar) carPosition = car.position;
            }

            Transform target = PlayerBody(mafiaTarget);
            mafiaNearby = hasCar && target != null && (carPosition - local.position).sqrMagnitude <= EffectsRangeSquared
                && (carPosition - target.position).sqrMagnitude <= EffectsRangeSquared;
            int due = MafiaDriveBy.PulsesDue(age);
            if (due <= pulses) return;
            pulses = due;
            if (mafiaNearby && age - MafiaDriveBy.PulseBoundary(due) <= MafiaDriveBy.PulseWindow)
            {
                npcs.ShowDriveBy(carPosition + Vector3.up * 1.2f, target.position + Vector3.up, mafiaTarget == session.LocalPlayerId);
            }
        }

        private void ClearMafia()
        {
            mafiaCar = -1;
            mafiaSpawned = false;
            mafiaNearby = false;
            mafiaCars.Clear();
        }

        internal void OnGUI()
        {
            if (local == null || hudBlocked || !IsBound() || !session.IsClockSynced || Event.current.type != EventType.Repaint) return;
            double now = session.SessionTime;
            if (mafiaNearby) DrawBox(38f, "MAFIA DRIVE-BY", 26f);
            if (robberyNotice != null && now < noticeUntil) DrawBox(75f, robberyNotice, 46f);
            if (nearTill < 0) return;
            if (now < tillEnds[nearTill])
            {
                DrawBox(Screen.height * 0.68f, "Till cooldown: " + Math.Ceiling(tillEnds[nearTill] - now) + "s", 28f);
            }
            else if (heldTill >= 0)
            {
                int percent = Mathf.Clamp((int)((now - heldAt) * 100 / HoldSeconds), 0, 100);
                DrawBox(Screen.height * 0.68f, "Hold Z to rob till  |  " + percent + "%", 28f);
            }
            else if (releaseRequired)
            {
                DrawBox(Screen.height * 0.68f, "Release Z to try again", 28f);
            }
            else
            {
                DrawBox(Screen.height * 0.68f, nearTill == 0
                    ? "Hold Z to rob till  |  Load the counter first for free goods"
                    : "Hold Z to rob pub till", 28f);
            }
        }

        private static void DrawBox(float y, string text, float height)
        {
            float width = Mathf.Min(460f, Screen.width - 16f);
            GUI.Box(new Rect((Screen.width - width) * 0.5f, y, width, height), text);
        }

        internal void Dispose()
        {
            ChangeWorld(null, null, false);
            local = null;
            if (active != this) return;
            active = null;
        }
    }
}
