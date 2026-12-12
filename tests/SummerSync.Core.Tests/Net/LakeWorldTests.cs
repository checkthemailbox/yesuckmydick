using System.Diagnostics;
using System.Net;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.Objects;
using SummerSync.Core.Vehicles;
using SummerSync.Core.World;

namespace SummerSync.Core.Tests.Net;

public class LakeWorldTests
{
    [Fact]
    public async Task Three_peers_converge_over_the_real_relay()
    {
        var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.GetFullPath("../../../../../relay.py", AppContext.BaseDirectory));
        start.ArgumentList.Add("--port");
        start.ArgumentList.Add("0");
        using var relay = Process.Start(start)!;
        var peers = Enumerable.Range(1, 3).Select(i => new NetworkManager(new Logger(), seed: i)
            { ModVersion = "lake0200", GameVersion = "250908-04" }).ToArray();
        try
        {
            string line = (await relay.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)))!;
            int port = int.Parse(line.Split(' ')[^1]);
            var host = peers[0];
            host.StartHost(new LakeTransport(IPAddress.Loopback, port, true), "lake", "host");
            for (int i = 1; i < peers.Length; i++)
                peers[i].StartClient(new LakeTransport(IPAddress.Loopback, port, false), "lake", LakeTransport.Host, "guest" + i);

            var parts = SatsumaCatalog.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data/satsuma/parts.json")));
            var catalog = SatsumaAssembly.Build(parts, Array.Empty<string>(), Array.Empty<float>());
            Assert.Equal(244, catalog.Count);
            Assert.Equal(385, catalog.TotalBolts);
            string job = JobDefinition.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data/jobs/shit1.json"))).ValueKey(0);
            const string product = "store/coffee";
            int door = catalog.Find("DatabaseBody/Door_Left");
            var cash = new float[] { 1000, 0, 0 };
            var records = peers.Select(_ => new Dictionary<string, int[]>()).ToArray();
            records[0][product] = new[] { 0, 0 };
            records[0][job] = new[] { 2000 };
            host.Tallies.ChangeWanted += (key, change, _) =>
            {
                int[] before = records[0][key];
                int[] after = before.Zip(change, (a, b) => a + b).ToArray();
                records[0][key] = after;
                host.Tallies.Tell(key, before, after);
            };
            for (int i = 0; i < peers.Length; i++)
            {
                var peer = peers[i];
                peer.Conditions.LossPercent = 5;
                peer.Conditions.LatencyMs = 35;
                peer.Conditions.JitterMs = 15;
                peer.Conditions.DuplicatePercent = 3;
                peer.Traffic.Define(1, 81);
                peer.Npcs.Define(new[] { "bus" });
                peer.People.Define(new[] { "walker" });
                var record = records[i];
                peer.Tallies.StateWanted += (key, values) => record[key] = values;
                peer.Assembly.Define(catalog);
            }

            var cars = new[] { new TrafficCar { Active = true, Pose = BodyPose.At(20, 2, 0), Speed = 19 } };
            var storm = new WeatherState { Kind = WeatherState.Thunder, X = 85, Cloud = 3, ThunderForce = 100 };
            double now = 0;
            async Task Advance(int ticks)
            {
                for (int tick = 0; tick < ticks; tick++)
                {
                    now += 1.0 / 60;
                    host.World.SetWeather(storm, 0);
                    host.Traffic.Report(now, TrafficWire.GroupHighway, cars);
                    host.Npcs.Report(now, 0, cars);
                    host.People.Report(now, 0, cars);
                    for (int i = 0; i < peers.Length; i++)
                    {
                        peers[i].Update(now);
                        cash[i] = peers[i].Wallet.Sync(cash[i]);
                    }
                    await Task.Delay(2);
                }
            }

            await Advance(150);
            foreach (var peer in peers)
            {
                Assert.Equal(SessionState.Connected, peer.Session.State);
                peer.Assembly.Load(new AssemblyModel(catalog));
                peer.Assembly.RequestAll();
            }
            await Advance(150);
            Assert.All(peers, p => Assert.True(p.Assembly.Synced));
            Assert.True(peers[1].Assembly.Report(AssemblyStep.Install(door, 0, 42)));
            await Advance(90);
            Assert.True(peers[1].Assembly.Report(AssemblyStep.Tighten(door, 0)));
            Assert.True(peers[2].Assembly.Report(AssemblyStep.Tighten(door, 2)));
            cash[1] -= 45;
            cash[2] += 300;
            peers[1].Tallies.Tell(product, new[] { 0, 0 }, new[] { 0, 1 });
            peers[2].Tallies.Tell(job, new[] { 2000 }, new[] { 500 });
            await Advance(240);
            Assert.All(cash, value => Assert.Equal(1255f, value));
            foreach (var peer in peers)
            {
                Assert.Equal(1, peer.Assembly.Model.Stage(door, 0));
                Assert.Equal(0, peer.Assembly.Model.Stage(door, 1));
                Assert.Equal(1, peer.Assembly.Model.Stage(door, 2));
                Assert.Equal(0, peer.Assembly.PendingCount);
            }
            for (int i = 1; i < peers.Length; i++)
            {
                Assert.Equal(new[] { 0, 1 }, records[i][product]);
                Assert.Equal(500, records[i][job][0]);
                Assert.True(peers[i].World.TryGetWeather(out var weather, out _));
                Assert.True(storm.SameFront(weather));
                Assert.Equal(19, peers[i].Traffic.Latest(0).Speed);
                Assert.True(peers[i].Npcs.IsActive(0));
                Assert.True(peers[i].People.IsActive(0));
            }
        }
        finally
        {
            foreach (var peer in peers) peer.Stop();
            if (!relay.HasExited) relay.Kill();
            await relay.WaitForExitAsync();
        }
    }
}
