import argparse
import asyncio
import struct


HEADER = struct.Struct("<3scI")
MAGIC = b"LK2"
HOST = 1
TIMEOUT = 90


class Relay(asyncio.DatagramProtocol):
    def __init__(self):
        self.addresses = {}
        self.ids = {}
        self.last_seen = {}
        self.serial = HOST

    def connection_made(self, transport):
        self.transport = transport

    def drop(self, peer):
        if peer == HOST:
            self.addresses.clear()
            self.ids.clear()
            self.last_seen.clear()
        else:
            del self.ids[self.addresses.pop(peer)]
            del self.last_seen[peer]
        print("left", peer, flush=True)

    def expire(self, now):
        for peer in tuple(self.last_seen):
            if now - self.last_seen[peer] > TIMEOUT:
                self.drop(peer)
                if peer == HOST:
                    break

    def datagram_received(self, data, address):
        if not HEADER.size <= len(data) <= HEADER.size + 1200:
            return
        magic, role, destination = HEADER.unpack_from(data)
        if magic != MAGIC or role not in (b"H", b"G", b"X"):
            return
        peer = self.ids.get(address)
        if role == b"X":
            if peer and len(data) == HEADER.size:
                self.drop(peer)
            return
        if peer is None:
            if role == b"H":
                if HOST in self.addresses:
                    return
                peer = HOST
            else:
                if HOST not in self.addresses or len(self.addresses) >= 4:
                    return
                self.serial += 1
                peer = self.serial
            self.ids[address] = peer
            self.addresses[peer] = address
            print("joined", peer, flush=True)
        if (peer == HOST) != (role == b"H"):
            return
        self.last_seen[peer] = asyncio.get_running_loop().time()
        if destination == 0 and len(data) == HEADER.size:
            self.transport.sendto(HEADER.pack(MAGIC, b"A", peer), address)
            return
        if destination == 0 or len(data) == HEADER.size:
            return
        if (peer == HOST) == (destination == HOST) or destination not in self.addresses:
            return
        self.transport.sendto(HEADER.pack(MAGIC, role, peer) + data[HEADER.size:],
                              self.addresses[destination])


async def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--bind", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=27842)
    args = parser.parse_args()
    loop = asyncio.get_running_loop()
    transport, relay = await loop.create_datagram_endpoint(Relay, local_addr=(args.bind, args.port))
    print("LakeSync UDP", *transport.get_extra_info("sockname")[:2], flush=True)
    try:
        while True:
            await asyncio.sleep(2)
            relay.expire(loop.time())
    finally:
        transport.close()


if __name__ == "__main__":
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        pass
