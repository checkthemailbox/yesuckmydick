using System;

namespace SummerSync.Core.World
{
    [Flags]
    public enum SessionRules
    {
        None = 0,
        Mafia = 1,
        Robberies = 2,
        Roamers = 4,
        RunOvers = 8,
        All = 15,
    }

    public sealed class TillCooldown
    {
        public const int Seconds = 300;
        private readonly double[] until = new double[2];

        public bool Ready(int site, double now, float distanceSquared, SessionRules rules)
        {
            return site >= 0 && site < until.Length && (rules & SessionRules.Robberies) != 0 && distanceSquared <= 9f && now >= until[site];
        }

        public void Paid(int site, double now)
        {
            until[site] = now + Seconds;
        }

        public static int StolenUnits(int reserved, int before, int after, int takenBefore, int takenAfter)
        {
            return Math.Max(0, Math.Min(reserved, before - after) - Math.Max(0, takenBefore - takenAfter));
        }
    }
}
