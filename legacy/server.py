import argparse
import asyncio
import math
import struct
from dataclasses import dataclass


MAGIC = b"LAKE\x01"
PLAYER = struct.Struct("<I7f")
HEADER = struct.Struct("<7fQHiifff")
UPDATE = struct.Struct("<QI13f")
FRAME = struct.Struct("<IIBHiifff")
BODY = struct.Struct("<QII13f")
MAX_BODIES = 256


def check(pose):
    if not all(abs(v) < 10000 for v in pose):
        raise ValueError("out of bounds")
    if not 0.99 < sum(v*v for v in pose[3:7]) < 1.01:
        raise ValueError("rotation")


@dataclass
class Body:
    owner: int
    epoch: int
    pose: tuple


class World:
    def __init__(self):
        self.players = {}
        self.bodies = {}
        self.claims = {}
        self.serial = 0
        self.clock = (0, 0, 0, 0, 0)
        self.manifest = None

    def join(self, manifest):
        if self.manifest is not None and self.manifest != manifest:
            raise ValueError("object registry mismatch")
        self.manifest = manifest
        if len(self.players) >= 8:
            raise ValueError("full")
        self.serial += 1
        self.players[self.serial] = None
        return self.serial

    def assign(self):
        leader = next(iter(self.players), 0)
        for key, body in self.bodies.items():
            owner = self.claims.get(key, leader)
            if body.owner != owner:
                body.owner = owner
                body.epoch += 1

    def leave(self, peer):
        del self.players[peer]
        self.claims = {k: v for k, v in self.claims.items() if v != peer}
        self.assign()

    def apply(self, peer, player, target, updates, clock):
        check(player)
        self.players[peer] = player
        leader = next(iter(self.players))
        if peer == leader and all(abs(v) < 1000000 for v in clock):
            self.clock = clock
        for key, epoch, *pose in updates:
            check(pose)
            body = self.bodies.get(key)
            if not body:
                if peer == leader and epoch == 0 and key and len(self.bodies) < MAX_BODIES:
                    self.bodies[key] = Body(peer, 1, tuple(pose))
            elif (peer, epoch) == (body.owner, body.epoch):
                body.pose = tuple(pose)
        for key in list(self.claims):
            if self.claims[key] == peer and key != target:
                del self.claims[key]
        if target in self.bodies and target not in self.claims:
            if math.dist(player[:3], self.bodies[target].pose[:3]) <= 8:
                self.claims[target] = peer
        self.assign()

    def snapshot(self, peer):
        others = [PLAYER.pack(k, *p) for k, p in self.players.items() if k != peer and p]
        data = bytearray(FRAME.pack(peer, next(iter(self.players)), len(others), len(self.bodies), *self.clock))
        for p in others:
            data.extend(p)
        for key, b in self.bodies.items():
            data.extend(BODY.pack(key, b.owner, b.epoch, *b.pose))
        return data


async def serve(world, reader, writer):
    peer = None

    async def read(n):
        return await asyncio.wait_for(reader.readexactly(n), 5)

    async def receive():
        while True:
            header = HEADER.unpack(await read(HEADER.size))
            target, count = header[7:9]
            if count > MAX_BODIES:
                raise ValueError("too many bodies")
            raw = await read(count * UPDATE.size)
            world.apply(peer, header[:7], target, UPDATE.iter_unpack(raw), header[9:])
            await asyncio.sleep(0.015)

    async def send():
        while True:
            writer.write(world.snapshot(peer))
            await asyncio.wait_for(writer.drain(), 3)
            await asyncio.sleep(0.05)

    tasks = []
    try:
        if await read(len(MAGIC)) != MAGIC:
            return
        peer = world.join(await read(8))
        print("joined", peer, flush=True)
        tasks = [asyncio.create_task(receive()), asyncio.create_task(send())]
        done, _ = await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
        for task in done:
            task.result()
    except ValueError as exc:
        print("rejected:", exc, flush=True)
    except (OSError, asyncio.IncompleteReadError, asyncio.TimeoutError):
        pass
    finally:
        for task in tasks:
            task.cancel()
        if peer is not None:
            world.leave(peer)
            print("left", peer, flush=True)
        writer.close()
        await asyncio.gather(*tasks, return_exceptions=True)


async def main():
    args = argparse.ArgumentParser()
    args.add_argument("--bind", default="127.0.0.1")
    args.add_argument("--port", type=int, default=27842)
    options = args.parse_args()
    world = World()
    server = await asyncio.start_server(lambda r, w: serve(world, r, w), options.bind, options.port)
    print("LakeSync", server.sockets[0].getsockname(), flush=True)
    async with server:
        await server.serve_forever()


if __name__ == "__main__":
    asyncio.run(main())
