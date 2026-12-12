using System;
using System.Diagnostics;
using System.Threading;
using LakeSync;

class Probe
{
    static Frame Wait(Link link, Func<Frame, bool> ready)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 2000)
        {
            if (link.Error != null) throw new Exception(link.Error);
            Frame f = link.Latest;
            if (f != null && ready(f)) return f;
            Thread.Sleep(5);
        }
        throw new Exception("Missing snapshot");
    }

    static void Send(Link link, ulong target, uint epoch, float x, int count = 1)
    {
        Frame f = new Frame {Day = 3, Hour = 15, Hours = 15, Minutes = 22, Time = 40};
        for (ulong i = 1; i <= (ulong)count; i++)
            f.Bodies.Add(i, new State(0, epoch, new float[] {x,2,3,0,0,0,1,4,5,6,7,8,9}));
        link.Publish(f.Encode(new float[] {1,2,3,0,0,0,1}, target));
    }

    static void Main(string[] args)
    {
        int port = int.Parse(args[0]);
        Link a = new Link("127.0.0.1", port, 42);
        uint first = Wait(a, f => f.Leader == f.Self).Self;
        Send(a, 0, 0, 2, 256);
        Wait(a, f => f.Bodies.Count == 256);
        Link b = new Link("127.0.0.1", port, 42);
        uint second = Wait(b, f => f.Players.ContainsKey(first) && f.Bodies[256].Pose[12] == 9
            && f.Day == 3 && f.Minutes == 22).Self;
        for (int i = 0; i < 80; i++)
        {
            Send(a, 0, 1, 2 + i / 20f, 256);
            if (i % 20 == 0) Send(b, 0, 0, 0, 0);
            Thread.Sleep(i == 40 ? 350 : 9);
        }
        Wait(b, f => f.Bodies[256].Pose[0] == 2 + 79 / 20f);
        Send(a, 0, 1, 2, 256);
        Wait(b, f => f.Bodies[1].Pose[0] == 2 && f.Bodies[256].Pose[0] == 2);
        Send(b, 1, 1, 50);
        Wait(a, f => f.Bodies[1].Owner == second && f.Bodies[1].Pose[0] == 2);
        Send(b, 1, 2, 5);
        Wait(a, f => f.Bodies[1].Pose[0] == 5);
        Send(a, 1, 1, 99, 2);
        Wait(b, f => f.Bodies[2].Pose[0] == 99 && f.Bodies[1].Pose[0] == 5);
        b.Stop();
        Wait(a, f => f.Players.Count == 0 && f.Bodies[1].Epoch == 3);
        Send(a, 0, 1, 77, 2);
        Wait(a, f => f.Bodies[2].Pose[0] == 77 && f.Bodies[1].Pose[0] == 5);
        Link c = new Link("127.0.0.1", port, 42);
        Wait(c, f => f.Bodies[1].Pose[0] == 5);
        a.Stop();
        Wait(c, f => f.Leader == f.Self && f.Bodies[1].Owner == f.Self);
        Link mismatch = new Link("127.0.0.1", port, 99);
        if (!SpinWait.SpinUntil(() => mismatch.Error != null, 1500) || mismatch.Latest != null)
            throw new Exception("Mismatched world accepted");
        Send(c, 0, 4, float.NaN);
        if (!SpinWait.SpinUntil(() => c.Error != null, 1500))
            throw new Exception("Invalid pose accepted");
        c.Stop();
        mismatch.Stop();
        Console.WriteLine("PASS: 256 bodies, stalled publisher, late join, contention, stale writes, disconnect, migration, mismatched registry, NaN");
    }
}
