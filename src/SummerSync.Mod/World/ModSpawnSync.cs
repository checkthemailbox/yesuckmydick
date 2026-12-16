using System;
using System.Collections.Generic;
using System.Reflection;
using Harmony;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.World;
using SummerSync.Unity.Objects;
using UnityEngine;

namespace SummerSync.Unity.World
{
    /// <summary>
    /// Replicates objects made by BetterCheatBox's spawn menu and GrabAnything's duplicate key.
    ///
    /// A spawn event is a reliable host-relayed TallyReplication entry keyed by the template's deterministic scene
    /// path hash ("spawn/&lt;hash&gt;/&lt;owner&gt;/&lt;sequence&gt;"). Every receiving machine instantiates the same
    /// template at the same pose, registers it for object replication and marks it as expected for the player who
    /// made it, so normal ownership and physics take over from there. The host also keeps the events, so a player
    /// who joins later receives what was spawned before they arrived.
    /// </summary>
    internal sealed class ModSpawnSync
    {
        private const double PendingRetrySeconds = 0.5;
        private const double PendingGiveUpSeconds = 30.0;
        private const int SpawnsLogged = 12;

        private static ModSpawnSync active;
        private static bool cheatBoxClick;
        private static object cheatBoxInstance;
        private static object cheatBoxTp;
        private static HashSet<int> cheatBoxBefore;
        private static Type cheatBoxTpType;
        private static FieldInfo tpTransformField;
        private static FieldInfo tpTransformsField;

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly ObjectPresenter objects;
        private readonly GrabAnythingSync grab;

        private TallyReplication current;
        private Transform player;
        private double now;
        private double nextPending;
        private ushort sequence;
        private bool cheatBoxPatched;
        private bool cheatBoxFailed;
        private int spawnsSaid;
        private int missingSaid;
        private readonly HashSet<string> applied = new HashSet<string>();
        private readonly List<Pending> pending = new List<Pending>();

        public ModSpawnSync(Logger log, NetworkManager manager, ObjectPresenter objects, GrabAnythingSync grab)
        {
            this.log = log;
            this.manager = manager;
            this.objects = objects;
            this.grab = grab;
            active = this;
            sequence = (ushort)((Environment.TickCount & 0x3FFF) + 1);
        }

        public void LateUpdate(double now, Transform localPlayer)
        {
            this.now = now;
            EnsureCheatBoxPatched();

            TallyReplication tallies = manager.Tallies;
            if (tallies != current)
            {
                if (current != null)
                {
                    current.StateWanted -= OnStateWanted;
                }

                current = tallies;
                applied.Clear();
                pending.Clear();
                if (current != null)
                {
                    current.StateWanted += OnStateWanted;
                    current.RequestAll();
                }
            }

            if (localPlayer != player)
            {
                player = localPlayer;
                nextPending = now;
                if (localPlayer != null && current != null)
                {
                    current.RequestAll();
                }
            }

            if (current != null && pending.Count > 0 && now >= nextPending)
            {
                UpdatePending();
            }
        }

        /// <summary>
        /// Called by <see cref="GrabAnythingSync"/> after a duplicate was made here, and by the CheatBox patch after
        /// its spawn button was clicked. The local clone is registered under the original template's hash so a later
        /// duplicate of that clone still points at the original template.
        /// </summary>
        public void SendLocal(ulong templateHash, Vector3 position, Quaternion rotation, ModSpawnKind kind, GameObject localClone)
        {
            if (localClone != null && templateHash != 0UL && grab != null)
            {
                grab.RegisterSpawnedTemplate(localClone, templateHash);
            }

            if (templateHash == 0UL || current == null || manager.Session == null || manager.Session.State != SessionState.Connected)
            {
                return;
            }

            byte me = manager.Session.LocalPlayerId;
            ushort next = NextSequence();
            string key = ModSpawnWire.Key(templateHash, me, next);
            applied.Add(key);

            var state = new ModSpawnState
            {
                Owner = me,
                Kind = kind,
                Sequence = next,
                X = position.x,
                Y = position.y,
                Z = position.z,
                QX = rotation.x,
                QY = rotation.y,
                QZ = rotation.z,
                QW = rotation.w,
            };

            current.Set(key, ModSpawnWire.Pack(state));
            if (spawnsSaid < SpawnsLogged)
            {
                spawnsSaid++;
                log.Info(
                    LogCategory.Authority,
                    "Mod spawn sent: " + (kind == ModSpawnKind.CheatBox ? "BetterCheatBox" : "GrabAnything duplicate")
                    + " template " + templateHash.ToString("x16") + " at (" + Format(position.x) + ", " + Format(position.y) + ", " + Format(position.z) + ").");
            }
        }

        private ushort NextSequence()
        {
            sequence++;
            if (sequence < 1 || sequence > 32767)
            {
                sequence = 1;
            }

            return sequence;
        }

        private void OnStateWanted(string key, int[] values)
        {
            ulong hash;
            byte keyOwner;
            ushort keySequence;
            if (!ModSpawnWire.TryParseKey(key, out hash, out keyOwner, out keySequence))
            {
                return;
            }

            ModSpawnState state;
            if (!ModSpawnWire.TryUnpack(values, out state) || state.Owner != keyOwner || state.Sequence != keySequence)
            {
                return;
            }

            byte me = manager.Session == null ? (byte)0 : manager.Session.LocalPlayerId;
            if (state.Owner == me || applied.Contains(key))
            {
                return;
            }

            Apply(key, hash, state);
        }

        private void Apply(string key, ulong hash, ModSpawnState state)
        {
            Transform template = grab == null ? null : grab.ResolveTemplate(hash);
            if (template == null)
            {
                QueuePending(key, hash, state);
                return;
            }

            SpawnFromTemplate(key, hash, template, state);
        }

        private void SpawnFromTemplate(string key, ulong hash, Transform template, ModSpawnState state)
        {
            applied.Add(key);
            GameObject clone;
            try
            {
                clone = UnityEngine.Object.Instantiate(
                    template.gameObject,
                    new Vector3(state.X, state.Y, state.Z),
                    new Quaternion(state.QX, state.QY, state.QZ, state.QW)) as GameObject;
            }
            catch (Exception exception)
            {
                log.Warning(LogCategory.Authority, "Instantiating mod-spawned template '" + template.name + "' failed: " + exception.Message);
                return;
            }

            if (clone == null)
            {
                return;
            }

            if (grab != null)
            {
                grab.RegisterSpawnedTemplate(clone, hash);
            }

            if (objects != null)
            {
                objects.Expect(clone, state.Owner, now);
                objects.ScanSoon(now);
            }

            if (spawnsSaid < SpawnsLogged)
            {
                spawnsSaid++;
                log.Info(
                    LogCategory.Authority,
                    "Mod spawn received: '" + template.name + "' from player " + state.Owner + " ("
                    + (state.Kind == ModSpawnKind.CheatBox ? "BetterCheatBox" : "GrabAnything duplicate") + ") at ("
                    + Format(state.X) + ", " + Format(state.Y) + ", " + Format(state.Z) + ").");
            }
        }

        private void QueuePending(string key, ulong hash, ModSpawnState state)
        {
            for (int i = 0; i < pending.Count; i++)
            {
                if (pending[i].Key == key)
                {
                    pending[i].At = now;
                    return;
                }
            }

            pending.Add(new Pending { Key = key, Hash = hash, State = state, At = now });
            nextPending = now + PendingRetrySeconds;
        }

        private void UpdatePending()
        {
            nextPending = now + PendingRetrySeconds;
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                Pending entry = pending[i];
                Transform template = grab == null ? null : grab.ResolveTemplate(entry.Hash);
                if (template != null)
                {
                    pending.RemoveAt(i);
                    SpawnFromTemplate(entry.Key, entry.Hash, template, entry.State);
                    continue;
                }

                if (now - entry.At >= PendingGiveUpSeconds)
                {
                    pending.RemoveAt(i);
                    if (missingSaid < SpawnsLogged)
                    {
                        missingSaid++;
                        log.Warning(
                            LogCategory.Authority,
                            "A mod-spawned object from player " + entry.State.Owner + " was not made here: its template "
                            + entry.Hash.ToString("x16") + " was not found in this world.");
                    }
                }
            }
        }

        // ---- BetterCheatBox hook -------------------------------------------------------------------------

        private void EnsureCheatBoxPatched()
        {
            if (cheatBoxPatched || cheatBoxFailed || CheatBoxCompat.Mod == null)
            {
                return;
            }

            MethodInfo target = CheatBoxCompat.SpawnAtPlayer;
            if (target == null)
            {
                cheatBoxFailed = true;
                log.Warning(LogCategory.Authority, "BetterCheatBox was found, but its SpawnAtPlayer method was not: its spawns stay local.");
                return;
            }

            try
            {
                HarmonyInstance harmony = HarmonyInstance.Create("summersync.cheatbox");
                MethodInfo prefix = typeof(ModSpawnSync).GetMethod("BeforeCheatBoxSpawn", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo postfix = typeof(ModSpawnSync).GetMethod("AfterCheatBoxSpawn", BindingFlags.Static | BindingFlags.NonPublic);
                harmony.Patch(target, new HarmonyMethod(prefix), new HarmonyMethod(postfix));
                cheatBoxPatched = true;
                log.Info(LogCategory.Authority, "BetterCheatBox detected: spawns from its menu will sync to everyone in the session.");
            }
            catch (Exception exception)
            {
                cheatBoxFailed = true;
                log.Warning(LogCategory.Authority, "BetterCheatBox spawn sync could not hook SpawnAtPlayer: " + exception.Message);
            }
        }

        private static void BeforeCheatBoxSpawn(object __instance, object __0)
        {
            if (active == null || __0 == null || Event.current == null)
            {
                return;
            }

            Event ev = Event.current;
            if (ev.type != EventType.MouseUp || ev.button != 0)
            {
                return;
            }

            cheatBoxClick = false;
            cheatBoxInstance = null;
            cheatBoxTp = null;
            cheatBoxBefore = null;
            try
            {
                active.BeginCheatBoxSpawn(__instance, __0);
            }
            catch (Exception exception)
            {
                active.LogCheatBoxFailure(exception);
            }
        }

        private static void AfterCheatBoxSpawn(object __instance, object __0)
        {
            if (active == null)
            {
                return;
            }

            bool clicked = cheatBoxClick;
            object instance = cheatBoxInstance;
            object tp = cheatBoxTp;
            HashSet<int> before = cheatBoxBefore;
            cheatBoxClick = false;
            cheatBoxInstance = null;
            cheatBoxTp = null;
            cheatBoxBefore = null;
            if (!clicked)
            {
                return;
            }

            // Only the button under the mouse was clicked; the other rows drawn on this MouseUp event returned
            // without making anything.
            if (Event.current != null && !GUILayoutUtility.GetLastRect().Contains(Event.current.mousePosition))
            {
                return;
            }

            try
            {
                active.CompleteCheatBoxSpawn(instance, tp, before);
            }
            catch (Exception exception)
            {
                active.LogCheatBoxFailure(exception);
            }
        }

        private void LogCheatBoxFailure(Exception exception)
        {
            if (cheatBoxFailed)
            {
                return;
            }

            cheatBoxFailed = true;
            log.Warning(LogCategory.Authority, "BetterCheatBox spawn sync failed: " + exception.Message);
        }

        private void BeginCheatBoxSpawn(object instance, object tp)
        {
            List<Transform> templates = TemplatesOf(tp);
            if (templates.Count == 0)
            {
                return;
            }

            cheatBoxInstance = instance;
            cheatBoxTp = tp;
            cheatBoxBefore = new HashSet<int>();

            var names = new HashSet<string>();
            for (int i = 0; i < templates.Count; i++)
            {
                names.Add(templates[i].name + "(Clone)");
            }

            Transform[] all = UnityEngine.Object.FindObjectsOfType<Transform>();
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t != null && names.Contains(t.name))
                {
                    cheatBoxBefore.Add(t.gameObject.GetInstanceID());
                }
            }

            cheatBoxClick = true;
        }

        private void CompleteCheatBoxSpawn(object instance, object tp, HashSet<int> before)
        {
            List<Transform> templates = TemplatesOf(tp);
            if (templates.Count == 0)
            {
                return;
            }

            int amount = CheatBoxCompat.SpawnAmount(instance);
            var fresh = new List<Transform>();
            Transform[] all = UnityEngine.Object.FindObjectsOfType<Transform>();
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t != null && (before == null || !before.Contains(t.gameObject.GetInstanceID())))
                {
                    fresh.Add(t);
                }
            }

            var used = new bool[fresh.Count];
            for (int t = 0; t < templates.Count; t++)
            {
                Transform template = templates[t];
                ulong hash = grab == null ? 0UL : grab.HashTemplate(template);
                if (hash == 0UL)
                {
                    continue;
                }

                int sent = 0;
                for (int i = 0; i < fresh.Count && sent < amount; i++)
                {
                    if (used[i])
                    {
                        continue;
                    }

                    Transform clone = fresh[i];
                    if (clone.name != template.name + "(Clone)")
                    {
                        continue;
                    }

                    used[i] = true;
                    sent++;
                    SendLocal(hash, clone.position, clone.rotation, ModSpawnKind.CheatBox, clone.gameObject);
                }
            }
        }

        private static List<Transform> TemplatesOf(object tp)
        {
            var list = new List<Transform>();
            if (tp == null)
            {
                return list;
            }

            Type type = tp.GetType();
            if (cheatBoxTpType != type || tpTransformField == null || tpTransformsField == null)
            {
                cheatBoxTpType = type;
                tpTransformField = type.GetField("transform", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                tpTransformsField = type.GetField("transforms", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }

            if (tpTransformsField != null)
            {
                Transform[] many = tpTransformsField.GetValue(tp) as Transform[];
                if (many != null)
                {
                    for (int i = 0; i < many.Length; i++)
                    {
                        if (many[i] != null)
                        {
                            list.Add(many[i]);
                        }
                    }

                    return list;
                }
            }

            if (tpTransformField != null)
            {
                Transform one = tpTransformField.GetValue(tp) as Transform;
                if (one != null)
                {
                    list.Add(one);
                }
            }

            return list;
        }

        private static string Format(float value)
        {
            return value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }

        private sealed class Pending
        {
            public string Key;
            public ulong Hash;
            public ModSpawnState State;
            public double At;
        }
    }
}
