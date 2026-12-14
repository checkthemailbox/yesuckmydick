using System;
using System.Collections.Generic;
using System.Globalization;

namespace SummerSync.Core.World
{
    public sealed class RadioDial : IDisposable
    {
        private const string Prefix = "lake/radio1/";
        private const string Everyone = Prefix + "all";
        private int[] broadcast;
        private readonly Dictionary<ushort, int[]> choices = new Dictionary<ushort, int[]>();
        private readonly TallyReplication tallies;
        private readonly int[] lengths;
        private readonly int[] order;
        private readonly int[] slots;
        private readonly long cycle;

        public RadioDial(int[] milliseconds, TallyReplication tallies)
        {
            if (milliseconds.Length == 0) throw new ArgumentException("Empty radio playlist");
            lengths = milliseconds;
            order = new int[lengths.Length];
            slots = new int[lengths.Length];
            uint seed = 71923;
            for (int i = 0; i < lengths.Length; i++)
            {
                if (lengths[i] <= 0) throw new ArgumentException("Invalid track length");
                cycle += lengths[i];
                seed = unchecked(seed * 1664525U + 1013904223U);
                int other = (int)(seed % (i + 1));
                order[i] = order[other];
                order[other] = i;
            }

            for (int i = 0; i < order.Length; i++) slots[order[i]] = i;
            this.tallies = tallies;
            if (tallies == null) return;
            tallies.StateWanted += Receive;
            var known = new List<KeyValuePair<string, int[]>>();
            tallies.ReadKnown(known);
            foreach (var pair in known) Receive(pair.Key, pair.Value);
            tallies.RequestAll();
        }

        public void Dispose()
        {
            if (tallies != null) tallies.StateWanted -= Receive;
        }

        private void Receive(string name, int[] data)
        {
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) || data.Length != 3 || data[0] < 0 || data[0] >= lengths.Length
                || data[1] < 0 || data[2] < 0 || data[2] >= 1000) return;
            ushort car;
            if (name == Everyone) broadcast = data;
            else if (ushort.TryParse(name.Substring(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out car)) choices[car] = data;
        }

        public void Select(ushort car, int track, double now)
        {
            Send(Prefix + car.ToString(CultureInfo.InvariantCulture), track, now);
        }

        public void Force(int track, double now)
        {
            Send(Everyone, track, now);
        }

        private void Send(string key, int track, double now)
        {
            if (track < 0 || track >= lengths.Length) return;
            long time = (long)(now * 1000);
            int[] data = { track, (int)(time / 1000), (int)(time % 1000) };
            Receive(key, data);
            if (tallies != null) tallies.Set(key, data);
        }

        public int Playing(ushort car, double now, bool enabled, out float position, out bool forced)
        {
            long elapsed = (long)(now * 1000);
            if (broadcast != null)
            {
                long offset = elapsed - broadcast[1] * 1000L - broadcast[2];
                if (offset >= -500 && offset < lengths[broadcast[0]])
                {
                    forced = true;
                    position = Math.Max(0L, offset) / 1000f;
                    return broadcast[0];
                }
            }

            forced = false;
            if (!enabled)
            {
                position = 0;
                return -1;
            }

            int[] choice;
            int slot = 0;
            if (choices.TryGetValue(car, out choice))
            {
                slot = slots[choice[0]];
                elapsed = Math.Max(0L, elapsed - choice[1] * 1000L - choice[2]);
            }

            elapsed %= cycle;
            while (elapsed >= lengths[order[slot]])
            {
                elapsed -= lengths[order[slot]];
                slot = (slot + 1) % order.Length;
            }

            position = elapsed / 1000f;
            return order[slot];
        }
    }
}
