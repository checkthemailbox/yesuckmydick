using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using SummerSync.Core.Logging;
using SummerSync.Unity.Net;

namespace SummerSync.Unity.World
{
    internal sealed class RadioLibrary : IDisposable
    {
        private const string Url = "https://raw.githubusercontent.com/checkthemailbox/mscsongs/f0d75d11f180d2027671dc7ff5847cbda9198c61/";
        private readonly Logger log;
        private readonly string folder;
        private readonly string cache;
        private readonly List<Track> tracks = new List<Track>();
        private SteamDownload download;
        private Track pending;
        private double deadline;

        public RadioLibrary(string root, string settings, Logger log)
        {
            this.log = log;
            folder = Path.Combine(root, "LakeSyncRadio");
            cache = Path.Combine(settings, "LakeRadio-v1");
            using (var reader = new StreamReader(typeof(RadioLibrary).Assembly.GetManifestResourceStream("LakeSync.radio.tsv")))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string[] fields = line.Split('\t');
                    tracks.Add(new Track { FileName = fields[0], Length = int.Parse(fields[1], CultureInfo.InvariantCulture), Hash = fields[2], Title = fields[3] });
                }
            }

            Lengths = tracks.ConvertAll(track => track.Length).ToArray();
        }

        public int[] Lengths { get; private set; }
        public string Title(int index) { return tracks[index].Title; }
        public string Status(int index) { return tracks[index].Error != null ? "Download unavailable" : tracks[index].Path == null ? "Loading" : ""; }

        public string Get(int index, double now)
        {
            Track track = tracks[index];
            if (pending != track)
            {
                Dispose();
                pending = track;
            }

            if (track.Busy || track.Path != null) return track.Path;
            if (track.Error != null)
            {
                if (now < track.RetryAt) return null;
                if (track.RetryAt == 0)
                {
                    log.Warning(LogCategory.Fsm, "Radio: " + track.FileName + ": " + track.Error);
                    track.RetryAt = now + 60;
                    return null;
                }
                track.Error = null;
                track.RetryAt = 0;
                track.Checked = false;
            }

            if (!track.Checked)
            {
                track.Checked = true;
                Verify(track, null);
                return null;
            }

            if (download == null)
            {
                download = new SteamDownload(Url + track.FileName);
                deadline = now + 100;
            }
            download.Update();
            if (!download.Done && now < deadline) return null;
            byte[] bytes = download.Bytes;
            if (bytes == null) track.Error = download.Error ?? "Timeout";
            download.Dispose();
            download = null;
            if (bytes != null) Verify(track, bytes);
            return null;
        }

        private void Verify(Track track, byte[] bytes)
        {
            track.Busy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    string target = Path.Combine(cache, track.Hash + ".ogg");
                    using (var sha = SHA256.Create())
                    {
                        if (bytes == null)
                        {
                            foreach (string path in new[] { Path.Combine(folder, track.FileName), target })
                            {
                                if (!File.Exists(path)) continue;
                                using (var input = File.OpenRead(path))
                                {
                                    if (Matches(sha.ComputeHash(input), track.Hash))
                                    {
                                        track.Path = path;
                                        return;
                                    }
                                }
                            }
                            return;
                        }

                        if (!Matches(sha.ComputeHash(bytes), track.Hash)) throw new IOException("Wrong track checksum");
                    }

                    Directory.CreateDirectory(cache);
                    File.WriteAllBytes(target, bytes);
                    track.Path = target;
                }
                catch (Exception ex)
                {
                    track.Error = ex.Message;
                }
                finally
                {
                    track.Busy = false;
                }
            });
        }

        private static bool Matches(byte[] digest, string expected)
        {
            return string.Equals(BitConverter.ToString(digest).Replace("-", ""), expected, StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            if (download != null) download.Dispose();
            download = null;
            pending = null;
        }

        private sealed class Track
        {
            public string FileName;
            public int Length;
            public string Title;
            public string Hash;
            public volatile bool Busy;
            public bool Checked;
            public string Path;
            public string Error;
            public double RetryAt;
        }
    }
}
