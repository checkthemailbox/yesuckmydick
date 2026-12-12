using System;
using System.Collections.Generic;
using BepInEx;
using HutongGames.PlayMaker;
using UnityEngine;

namespace LakeSync
{
    [BepInPlugin("local.lakesync.coop", "LakeSync", "0.1.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        static readonly string[] Cars = {
            "SATSUMA(557kg, 248)", "HAYOSIKO(1500kg, 250)", "GIFU(750/450psi)",
            "FERNDALE(1630kg)", "KEKMET(350-400psi)", "RCO_RUSCKO12(270)", "BOAT"
        };
        readonly SortedDictionary<ulong, Rigidbody> bodies = new SortedDictionary<ulong, Rigidbody>();
        readonly Dictionary<Rigidbody, ulong> ids = new Dictionary<Rigidbody, ulong>();
        readonly Dictionary<ulong, uint> epochs = new Dictionary<ulong, uint>();
        readonly Dictionary<uint, Transform> avatars = new Dictionary<uint, Transform>();
        readonly HashSet<Rigidbody> frozen = new HashSet<Rigidbody>();
        Transform player;
        FsmGameObject held;
        FsmString vehicle;
        FsmInt day, hour;
        FsmFloat time, hours, minutes;
        Link link;
        Frame frame;
        ulong manual;
        ulong lastTarget;
        bool lastGranted;
        string host;
        int port;
        float received;

        void Awake()
        {
            host = Config.Bind("Server", "Host", "127.0.0.1", "IPv4").Value;
            port = Config.Bind("Server", "Port", 27842, "TCP").Value;
        }

        static ulong Key(string name)
        {
            ulong key = 14695981039346656037UL;
            foreach (char c in name) key = unchecked((key ^ c) * 1099511628211UL);
            return key;
        }

        void Connect()
        {
            GameObject local = GameObject.Find("PLAYER");
            if (!local) return;
            player = local.transform;
            FsmVariables globals = PlayMakerGlobals.Instance.Variables;
            held = globals.FindFsmGameObject("ItemInHand");
            vehicle = globals.FindFsmString("PlayerCurrentVehicle");
            day = globals.FindFsmInt("GlobalDay");
            hour = globals.FindFsmInt("GlobalHour");
            time = globals.FindFsmFloat("GlobalTime");
            hours = globals.FindFsmFloat("ClockHours");
            minutes = globals.FindFsmFloat("ClockMinutes");

            Dictionary<ulong, Rigidbody> unique = new Dictionary<ulong, Rigidbody>();
            foreach (Rigidbody rb in FindObjectsOfType(typeof(Rigidbody)))
            {
                bool car = Array.IndexOf(Cars, rb.name) >= 0;
                if (!car && rb.tag != "ITEM" && rb.tag != "PART") continue;
                ulong key = Key((car ? "vehicle" : rb.tag) + ":" + rb.name);
                unique[key] = unique.ContainsKey(key) ? null : rb;
            }
            foreach (string car in Cars)
            {
                ulong id = Key("vehicle:" + car);
                Rigidbody rb;
                if (unique.TryGetValue(id, out rb) && rb && !rb.isKinematic)
                {
                    bodies.Add(id, rb);
                    ids.Add(rb, id);
                }
            }
            foreach (KeyValuePair<ulong, Rigidbody> pair in new SortedDictionary<ulong, Rigidbody>(unique))
            {
                if (bodies.Count == 256) break;
                Rigidbody rb = pair.Value;
                if (!rb || ids.ContainsKey(rb) || rb.isKinematic || rb.GetComponent<Joint>()) continue;
                bodies.Add(pair.Key, rb);
                ids.Add(rb, pair.Key);
            }
            Logger.LogInfo("Registered bodies: " + bodies.Count);
            received = Time.realtimeSinceStartup;
            ulong manifest = Key("250908-04");
            foreach (ulong id in bodies.Keys) manifest = unchecked((manifest ^ id) * 1099511628211UL);
            link = new Link(host, port, manifest);
        }

        void OnDestroy() { Disconnect(); }

        void Disconnect()
        {
            if (link != null) link.Stop();
            link = null;
            frame = null;
            manual = 0;
            lastTarget = 0;
            lastGranted = false;
            foreach (Rigidbody rb in frozen) if (rb) rb.isKinematic = false;
            foreach (Transform t in avatars.Values) RemoveAvatar(t);
            avatars.Clear();
            frozen.Clear();
            bodies.Clear();
            ids.Clear();
            epochs.Clear();
        }

        static void RemoveAvatar(Transform t)
        {
            if (!t) return;
            Destroy(t.GetComponent<Renderer>().sharedMaterial);
            Destroy(t.gameObject);
        }

        ulong Target()
        {
            if (manual != 0) return manual;
            ulong id;
            if (held != null && held.Value)
            {
                Rigidbody rb = held.Value.GetComponentInParent<Rigidbody>();
                if (rb && ids.TryGetValue(rb, out id)) return id;
            }
            if (vehicle != null && !String.IsNullOrEmpty(vehicle.Value))
            {
                string name = vehicle.Value.ToUpperInvariant();
                if (name == "RUSCKO") name = "RCO_RUSCKO12";
                foreach (string car in Cars)
                    if (car.Split('(')[0] == name) return Key("vehicle:" + car);
            }
            return 0;
        }

        static float[] Pose(Transform t, Rigidbody rb)
        {
            Vector3 p = t.position;
            Quaternion q = t.rotation;
            if (!rb) return new float[] { p.x, p.y, p.z, q.x, q.y, q.z, q.w };
            Vector3 v = rb.velocity, a = rb.angularVelocity;
            return new float[] { p.x, p.y, p.z, q.x, q.y, q.z, q.w, v.x, v.y, v.z, a.x, a.y, a.z };
        }

        static Vector3 Vec(float[] p, int i)
        {
            return new Vector3(p[i], p[i+1], p[i+2]);
        }

        static void Follow(Transform t, float[] p, float blend, float age)
        {
            Vector3 target = Vec(p, 0);
            if (p.Length == 13) target += Vec(p, 7) * Mathf.Min(age, 0.1f);
            if ((target - t.position).sqrMagnitude > 16) blend = 1;
            t.position = Vector3.Lerp(t.position, target, blend);
            t.rotation = Quaternion.Slerp(t.rotation, new Quaternion(p[3], p[4], p[5], p[6]), blend);
        }

        void Exchange()
        {
            Frame outgoing = new Frame();
            bool leader = frame.Self == frame.Leader;
            if (day != null && hour != null && time != null && hours != null && minutes != null)
            {
                if (!leader && frame.Day > 0)
                {
                    day.Value = frame.Day;
                    hour.Value = frame.Hour;
                    time.Value = frame.Time;
                    hours.Value = frame.Hours;
                    minutes.Value = frame.Minutes;
                }
                outgoing.Day = day.Value;
                outgoing.Hour = hour.Value;
                outgoing.Time = time.Value;
                outgoing.Hours = hours.Value;
                outgoing.Minutes = minutes.Value;
            }
            foreach (uint id in new List<uint>(avatars.Keys))
                if (!frame.Players.ContainsKey(id))
                {
                    RemoveAvatar(avatars[id]);
                    avatars.Remove(id);
                }
            foreach (uint id in frame.Players.Keys)
                if (!avatars.ContainsKey(id))
                {
                    GameObject obj = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                    obj.name = "LakeSync " + id;
                    obj.GetComponent<Collider>().enabled = false;
                    obj.transform.localScale = new Vector3(.55f, .87f, .55f);
                    obj.GetComponent<Renderer>().material.color = new Color(.25f, .4f + id * .23f % .6f, .95f);
                    avatars.Add(id, obj.transform);
                    Follow(obj.transform, frame.Players[id], 1, 0);
                }
            foreach (KeyValuePair<ulong, Rigidbody> pair in bodies)
            {
                Rigidbody rb = pair.Value;
                if (!rb) continue;
                ulong id = pair.Key;
                State s;
                if (!frame.Bodies.TryGetValue(id, out s))
                {
                    if (leader && outgoing.Bodies.Count < 256)
                        outgoing.Bodies.Add(id, new State(frame.Self, 0, Pose(rb.transform, rb)));
                    continue;
                }
                if (s.Owner != frame.Self)
                {
                    if (!rb.isKinematic)
                    {
                        frozen.Add(rb);
                        rb.isKinematic = true;
                    }
                    epochs[id] = s.Epoch;
                    continue;
                }
                uint epoch;
                if (!epochs.TryGetValue(id, out epoch) || epoch != s.Epoch)
                {
                    if (frozen.Remove(rb)) rb.isKinematic = false;
                    if (s.Epoch > 1) Follow(rb.transform, s.Pose, 1, 0);
                    if (s.Epoch > 1 && !rb.isKinematic)
                    {
                        rb.velocity = Vec(s.Pose, 7);
                        rb.angularVelocity = Vec(s.Pose, 10);
                    }
                    epochs[id] = s.Epoch;
                }
                if (outgoing.Bodies.Count < 256)
                    outgoing.Bodies.Add(id, new State(frame.Self, s.Epoch, Pose(rb.transform, rb)));
            }
            ulong target = Target();
            State state;
            bool granted = frame.Bodies.TryGetValue(target, out state) && state.Owner == frame.Self;
            if (target != lastTarget || granted != lastGranted)
            {
                lastTarget = target;
                lastGranted = granted;
                Logger.LogInfo("Target " + target + " local physics: " + granted);
            }
            link.Publish(outgoing.Encode(Pose(player, null), target));
        }

        void LateUpdate()
        {
            if (Input.GetKeyDown(KeyCode.F8))
            {
                if (link != null) Disconnect();
                else Connect();
                return;
            }
            if (link == null) return;
            float now = Time.realtimeSinceStartup;
            if (!player || link.Error != null || now - received > 5)
            {
                Logger.LogWarning(link.Error ?? "Scene changed or connection timed out");
                Disconnect();
                return;
            }
            if (Input.GetKeyDown(KeyCode.F7) && Camera.main)
            {
                RaycastHit hit;
                ulong id;
                if (Physics.Raycast(Camera.main.ViewportPointToRay(new Vector3(.5f, .5f, 0)), out hit, 6)
                    && hit.rigidbody && ids.TryGetValue(hit.rigidbody, out id)) manual = id;
            }
            if (Input.GetKeyDown(KeyCode.F6)) manual = 0;
            Frame next = link.Latest;
            if (next == null) return;
            if (frame != next)
            {
                if (frame == null) Logger.LogInfo("Connected as " + next.Self);
                frame = next;
                received = now;
                Exchange();
            }
            float blend = 1 - Mathf.Exp(-25 * Time.unscaledDeltaTime);
            foreach (KeyValuePair<uint, float[]> p in frame.Players)
                Follow(avatars[p.Key], p.Value, blend, 0);
            foreach (KeyValuePair<ulong, State> pair in frame.Bodies)
            {
                Rigidbody rb;
                if (pair.Value.Owner != frame.Self && bodies.TryGetValue(pair.Key, out rb) && rb)
                    Follow(rb.transform, pair.Value.Pose, blend, now - received);
            }
        }
    }
}
