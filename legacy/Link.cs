using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;

namespace LakeSync
{
    internal sealed class State
    {
        public uint Owner, Epoch;
        public float[] Pose;

        public State(uint owner, uint epoch, float[] pose)
        {
            Owner = owner;
            Epoch = epoch;
            Pose = pose;
        }

        public static float[] Read(BinaryReader r, int count)
        {
            float[] p = new float[count];
            for (int i = 0; i < count; i++)
            {
                p[i] = r.ReadSingle();
                if (!(Math.Abs(p[i]) < 10000)) throw new IOException("Invalid pose");
            }
            return p;
        }
    }

    internal sealed class Frame
    {
        public uint Self, Leader;
        public int Day, Hour;
        public float Time, Hours, Minutes;
        public Dictionary<uint, float[]> Players = new Dictionary<uint, float[]>();
        public Dictionary<ulong, State> Bodies = new Dictionary<ulong, State>();

        public Frame() {}

        public Frame(BinaryReader r)
        {
            Self = r.ReadUInt32();
            Leader = r.ReadUInt32();
            int players = r.ReadByte(), count = r.ReadUInt16();
            if (players > 7 || count > 256) throw new IOException("Invalid frame");
            Day = r.ReadInt32();
            Hour = r.ReadInt32();
            Time = r.ReadSingle();
            Hours = r.ReadSingle();
            Minutes = r.ReadSingle();
            for (int i = 0; i < players; i++)
                Players.Add(r.ReadUInt32(), State.Read(r, 7));
            for (int i = 0; i < count; i++)
                Bodies.Add(r.ReadUInt64(), new State(r.ReadUInt32(), r.ReadUInt32(), State.Read(r, 13)));
        }

        public byte[] Encode(float[] player, ulong claim)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                BinaryWriter w = new BinaryWriter(stream);
                foreach (float v in player) w.Write(v);
                w.Write(claim);
                w.Write((ushort)Bodies.Count);
                w.Write(Day);
                w.Write(Hour);
                w.Write(Time);
                w.Write(Hours);
                w.Write(Minutes);
                foreach (KeyValuePair<ulong, State> pair in Bodies)
                {
                    w.Write(pair.Key);
                    w.Write(pair.Value.Epoch);
                    foreach (float v in pair.Value.Pose) w.Write(v);
                }
                return stream.ToArray();
            }
        }
    }

    internal sealed class Link
    {
        public volatile Frame Latest;
        public volatile string Error;
        private volatile bool stopped;
        private byte[] pending;
        private readonly TcpClient client = new TcpClient();

        public Link(string host, int port, ulong manifest)
        {
            Thread worker = new Thread(new ThreadStart(delegate { Run(host, port, manifest); }));
            worker.IsBackground = true;
            worker.Start();
        }

        public void Publish(byte[] bytes)
        {
            Interlocked.Exchange(ref pending, bytes);
        }

        public void Stop()
        {
            stopped = true;
            client.Close();
        }

        private void Run(string host, int port, ulong manifest)
        {
            try
            {
                client.Connect(host, port);
                client.NoDelay = true;
                client.ReceiveTimeout = client.SendTimeout = 4000;
                NetworkStream stream = client.GetStream();
                BinaryReader reader = new BinaryReader(stream);
                stream.Write(new byte[] {76, 65, 75, 69, 1}, 0, 5);
                new BinaryWriter(stream).Write(manifest);
                while (!stopped)
                {
                    Latest = new Frame(reader);
                    byte[] bytes = Interlocked.Exchange(ref pending, null);
                    if (bytes != null) stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch (Exception e) { Error = e.Message; }
            finally { client.Close(); }
        }
    }
}
