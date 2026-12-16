using System;
using System.Collections.Generic;
using MSCLoader;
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
        private const string MafiaKey = "host/mafia";
        private const double HoldSeconds = 2;
        private const double MafiaDuration = 3;
        private const float PromptRangeSquared = 2.3f * 2.3f;
        private const float EncounterRangeSquared = 42f * 42f;
        private const float EffectsRangeSquared = 50f * 50f;

        private static SessionEvents active;
        private static SettingsText status;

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
        private double nextMafiaScan;
        private int lastMafiaStart = -1;
        private int mafiaCar = -1;
        private byte mafiaTarget;
        private double mafiaStart;
        private int pulses;
        private bool mafiaNearby;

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
                releaseRequired = Input.GetKey(KeyCode.F6);
                requests.Clear();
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
            releaseRequired = Input.GetKey(KeyCode.F6);
            robberyNotice = null;
            lastMafiaStart = -1;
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
                + " | Run-over deaths: " + RuleText(SessionRules.RunOvers));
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
                releaseRequired = Input.GetKey(KeyCode.F6);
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
            bool pressed = Input.GetKey(KeyCode.F6);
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

        private void FindMafia(double now)
        {
            if ((rules & SessionRules.Mafia) == 0 || mafiaCar >= 0 || now < nextMafiaScan) return;
            nextMafiaScan = now + 0.5;
            int bestCar = -1;
            byte target = session.LocalPlayerId;
            float nearest = EncounterRangeSquared;
            Transform self = PlayerBody(session.LocalPlayerId);
            IList<RemotePlayer> remotes = manager.Players == null ? null : manager.Players.Remotes;
            for (int i = 0; i < traffic.CarCount; i++)
            {
                if (!traffic.IsMoving(i)) continue;
                Vector3 at = traffic.PassingCar(i).position;
                float ownDistance = self == null ? float.PositiveInfinity : (at - self.position).sqrMagnitude;
                if (ownDistance <= nearest)
                {
                    nearest = ownDistance;
                    bestCar = i;
                    target = session.LocalPlayerId;
                }

                for (int p = 0; remotes != null && p < remotes.Count; p++)
                {
                    RemotePlayer remote = remotes[p];
                    Transform body = RemoteBody(remote);
                    if (body == null) continue;
                    float distance = (at - body.position).sqrMagnitude;
                    if (distance > nearest) continue;
                    nearest = distance;
                    bestCar = i;
                    target = remote.Id;
                }
            }

            if (bestCar < 0 || Random.Range(0, 6) != 0) return;
            int[] values = { bestCar, target, (int)(now * 1000) };
            nextMafiaScan = now + MafiaDuration + Random.Range(90f, 210f);
            ApplyMafia(values, false);
            tallies.Set(MafiaKey, values);
        }

        private void ApplyMafia(int[] values, bool catchingUp)
        {
            if (values.Length != 3) return;
            if (values[0] == -1)
            {
                ClearMafia();
                return;
            }
            if (values[0] < 0 || values[1] < byte.MinValue || values[1] > byte.MaxValue || values[2] <= lastMafiaStart) return;
            lastMafiaStart = values[2];
            if (catchingUp || (rules & SessionRules.Mafia) == 0 || !session.IsClockSynced) return;

            double start = values[2] / 1000.0;
            double age = session.SessionTime - start;
            if (age < -1 || age > 1) return;
            mafiaCar = values[0];
            mafiaTarget = (byte)values[1];
            mafiaStart = start;
            pulses = 0;
        }

        private void UpdateMafia(double now)
        {
            mafiaNearby = false;
            if (mafiaCar < 0 || now < mafiaStart) return;
            double age = now - mafiaStart;
            if (age >= MafiaDuration)
            {
                ClearMafia();
                return;
            }

            Transform car = traffic.PassingCar(mafiaCar);
            Transform target = PlayerBody(mafiaTarget);
            mafiaNearby = car != null && target != null && (car.position - local.position).sqrMagnitude <= EffectsRangeSquared
                && (car.position - target.position).sqrMagnitude <= EffectsRangeSquared;
            int due = Math.Min(4, 1 + (int)Math.Floor((age - 0.25) / 0.7));
            if (due <= pulses) return;
            pulses = due;
            if (mafiaNearby && age - (0.25 + (due - 1) * 0.7) <= 0.35)
            {
                npcs.ShowDriveBy(car.position + Vector3.up * 1.2f, target.position + Vector3.up, mafiaTarget == session.LocalPlayerId);
            }
        }

        private void ClearMafia()
        {
            mafiaCar = -1;
            mafiaNearby = false;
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
                DrawBox(Screen.height * 0.68f, "Hold F6 to rob till  |  " + percent + "%", 28f);
            }
            else if (releaseRequired)
            {
                DrawBox(Screen.height * 0.68f, "Release F6 to try again", 28f);
            }
            else
            {
                DrawBox(Screen.height * 0.68f, nearTill == 0
                    ? "Hold F6 to rob till  |  Load the counter first for free goods"
                    : "Hold F6 to rob pub till", 28f);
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
