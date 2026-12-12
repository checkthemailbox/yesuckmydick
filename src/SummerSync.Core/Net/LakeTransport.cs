using System;
using System.Net;

namespace SummerSync.Core.Net
{
    public sealed class LakeTransport : ITransport, IDisposable
    {
        public const ulong Host = 1;
        private const int Header = 8;
        private readonly UdpTransport socket;
        private readonly ulong relay;
        private readonly byte[] packet = new byte[Header + 1201];
        private readonly byte role;
        private int lastPing;
        private int lastReply = Environment.TickCount;
        private bool closed;
        public bool Registered { get; private set; }
        public bool TimedOut => unchecked((uint)(Environment.TickCount - lastReply)) > (Registered ? 90000u : 15000u);

        public LakeTransport(IPAddress address, int port, bool host)
        {
            relay = UdpTransport.PeerId(address, port);
            socket = new UdpTransport(IPAddress.IsLoopback(address) ? IPAddress.Loopback : IPAddress.Any, 0);
            role = (byte)(host ? 'H' : 'G');
            Write(role, 0, 0);
        }

        public int MaxDatagramSize => 1200;

        private void Write(byte kind, ulong target, int count)
        {
            packet[0] = (byte)'L';
            packet[1] = (byte)'K';
            packet[2] = (byte)'2';
            packet[3] = kind;
            for (int i = 0; i < 4; i++) packet[4 + i] = (byte)(target >> (8 * i));
            socket.Send(relay, packet, Header + count);
            if (target == 0) lastPing = Environment.TickCount;
        }

        public void Send(ulong peer, byte[] data, int count)
        {
            if (count < 1 || count > MaxDatagramSize || peer > uint.MaxValue) return;
            Buffer.BlockCopy(data, 0, packet, Header, count);
            Write(role, peer, count);
        }

        public bool Receive(byte[] buffer, out int count, out ulong peer)
        {
            if (unchecked((uint)(Environment.TickCount - lastPing)) > 2000) Write(role, 0, 0);
            for (int i = 0; i < 16; i++)
            {
                if (!socket.Receive(packet, out int size, out ulong from)) break;
                if (from != relay || size < Header || size > Header + MaxDatagramSize ||
                    packet[0] != 'L' || packet[1] != 'K' || packet[2] != '2') continue;
                peer = BitConverter.ToUInt32(packet, 4);
                if (size == Header)
                {
                    if (packet[3] == 'A' && peer != 0 && (peer == Host) == (role == 'H'))
                    {
                        Registered = true;
                        lastReply = Environment.TickCount;
                    }
                    continue;
                }
                if (role == 'H' ? packet[3] != 'G' || peer <= Host : packet[3] != 'H' || peer != Host)
                    continue;
                count = size - Header;
                Buffer.BlockCopy(packet, Header, buffer, 0, count);
                return true;
            }
            count = 0;
            peer = 0;
            return false;
        }

        public void Dispose()
        {
            if (closed) return;
            closed = true;
            Write((byte)'X', 0, 0);
            socket.Dispose();
        }
    }
}
