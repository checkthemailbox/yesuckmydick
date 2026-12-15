using SummerSync.Core.Vehicles;
using SummerSync.Core.Weapons;
using Xunit;

namespace SummerSync.Core.Tests.Weapons
{
    public sealed class WeaponStateTests
    {
        [Fact]
        public void CatalogHasAllElevenWeaponsWithPositiveMagazines()
        {
            Assert.Equal(11, WeaponCatalog.All.Length);
            foreach (WeaponSpec spec in WeaponCatalog.All)
            {
                Assert.True(spec.MagSize > 0);
                Assert.True(spec.FireInterval > 0f);
                Assert.True(spec.ReloadDuration > 0f);
                Assert.False(string.IsNullOrEmpty(spec.ResourceName));
            }
        }

        [Fact]
        public void PistolSemiAutoConsumesAmmoAndReloadsInfinitely()
        {
            var loadout = new WeaponLoadout();
            Assert.True(loadout.Select(WeaponId.Pistol));
            loadout.Tick(1f);

            int mag = WeaponCatalog.Get(WeaponId.Pistol).MagSize;
            Assert.Equal(mag, loadout.LoadedAmmo);

            // Semi-auto holding trigger only fires once.
            Assert.Equal(WeaponFireOutcome.Fired, loadout.TryFire(true, true));
            loadout.Tick(1f);
            Assert.Equal(WeaponFireOutcome.None, loadout.TryFire(true, false));
            Assert.Equal(WeaponFireOutcome.None, loadout.TryFire(false, false));

            // Drain remaining rounds.
            for (int i = 1; i < mag; i++)
            {
                Assert.Equal(WeaponFireOutcome.Fired, loadout.TryFire(true, true));
                loadout.TryFire(false, false);
                loadout.Tick(1f);
            }

            Assert.Equal(0, loadout.LoadedAmmo);
            Assert.Equal(WeaponFireOutcome.DryFire, loadout.TryFire(true, true));

            // Reload fills back to full from infinite reserve.
            Assert.True(loadout.StartReload());
            Assert.True(loadout.IsReloading);
            Assert.False(loadout.Tick(0.5f));
            Assert.True(loadout.Tick(2.0f));
            Assert.False(loadout.IsReloading);
            Assert.Equal(mag, loadout.LoadedAmmo);
        }

        [Fact]
        public void SmgFullAutoFiresContinuouslyWhileHeld()
        {
            var loadout = new WeaponLoadout();
            loadout.Select(WeaponId.Smg);
            loadout.Tick(1f);

            Assert.Equal(WeaponFireOutcome.Fired, loadout.TryFire(true, true));
            Assert.Equal(WeaponFireOutcome.None, loadout.TryFire(true, false));
            loadout.Tick(0.1f);
            Assert.Equal(WeaponFireOutcome.Fired, loadout.TryFire(true, false));
            Assert.Equal(28, loadout.LoadedAmmo);
        }

        [Fact]
        public void RpgHoldsOneRocketAndCyclesAcrossAllWeapons()
        {
            var loadout = new WeaponLoadout();
            loadout.Select(WeaponId.Rpg);
            loadout.Tick(1f);

            Assert.Equal(1, loadout.LoadedAmmo);
            Assert.Equal(WeaponFireOutcome.Fired, loadout.TryFire(true, true));
            Assert.Equal(0, loadout.LoadedAmmo);

            Assert.True(loadout.Cycle(1));
            Assert.Equal(WeaponId.Vape, loadout.Active);
            Assert.True(loadout.Cycle(1));
            Assert.Equal(WeaponId.Sniper, loadout.Active);
            Assert.True(loadout.Cycle(1));
            Assert.Equal(WeaponId.GrenadeLauncher, loadout.Active);
            Assert.True(loadout.Cycle(1));
            Assert.Equal(WeaponId.Widowmaker, loadout.Active);
            Assert.True(loadout.Cycle(1));
            Assert.Equal(WeaponId.Flamethrower, loadout.Active);
            Assert.True(loadout.Cycle(1));
            Assert.Equal(WeaponId.PhysicsGun, loadout.Active);
            Assert.True(loadout.Cycle(1));
            Assert.Equal(WeaponId.Pistol, loadout.Active);
            Assert.True(loadout.Cycle(-1));
            Assert.Equal(WeaponId.PhysicsGun, loadout.Active);
        }

        [Fact]
        public void NewWeaponsWireRoundTrip()
        {
            foreach (WeaponId wid in new[] { WeaponId.Sniper, WeaponId.GrenadeLauncher, WeaponId.Widowmaker, WeaponId.Flamethrower, WeaponId.PhysicsGun })
            {
                var src = new WeaponWireState
                {
                    Weapon = wid,
                    ShotSequence = 17,
                    Reloading = false,
                    Inhaling = true,
                    AimX = 0.1f,
                    AimY = 0.0f,
                    AimZ = 0.995f,
                };
                WeaponWireState dst;
                Assert.True(WeaponWire.TryDecode(WeaponWire.Encode(src), out dst));
                Assert.Equal(wid, dst.Weapon);
                Assert.True(dst.Inhaling);
            }
        }

        [Fact]
        public void VapeWireRoundTripsInhalingAndPodJuice()
        {
            var loadout = new WeaponLoadout();
            Assert.True(loadout.Select(WeaponId.Vape));
            Assert.Equal(100, loadout.LoadedAmmo);
            loadout.RecordVapePuff(12);
            Assert.Equal(88, loadout.LoadedAmmo);
            Assert.Equal(1, loadout.ShotSequence);

            var src = new WeaponWireState
            {
                Weapon = WeaponId.Vape,
                ShotSequence = 5,
                Reloading = false,
                Inhaling = true,
                AimX = 0f,
                AimY = 0.2f,
                AimZ = 0.98f,
            };

            WeaponWireState dst;
            Assert.True(WeaponWire.TryDecode(WeaponWire.Encode(src), out dst));
            Assert.Equal(WeaponId.Vape, dst.Weapon);
            Assert.True(dst.Inhaling);
            Assert.False(dst.Reloading);
        }

        [Fact]
        public void WeaponWireRoundTrips()
        {
            string key = WeaponWire.KeyFor(7);
            byte id;
            Assert.True(WeaponWire.TryParseKey(key, out id));
            Assert.Equal((byte)7, id);

            var src = new WeaponWireState
            {
                Weapon = WeaponId.Shotgun,
                ShotSequence = 42,
                Reloading = true,
                AimX = 0.25f,
                AimY = -0.1f,
                AimZ = 0.96f,
            };

            WeaponWireState dst;
            Assert.True(WeaponWire.TryDecode(WeaponWire.Encode(src), out dst));
            Assert.Equal(src.Weapon, dst.Weapon);
            Assert.Equal(src.ShotSequence, dst.ShotSequence);
            Assert.Equal(src.Reloading, dst.Reloading);
            Assert.InRange(dst.AimX, 0.249f, 0.251f);
            Assert.InRange(dst.AimY, -0.101f, -0.099f);
            Assert.InRange(dst.AimZ, 0.959f, 0.961f);
        }

        [Fact]
        public void MaybachWireRoundTrips()
        {
            var src = new MaybachState
            {
                Spawned = true,
                PaintIndex = 2,
                TeleportSeq = 9,
                X = -15.32f,
                Y = 0.85f,
                Z = 12.44f,
                YawDegrees = 183.4f,
            };

            MaybachState dst;
            Assert.True(MaybachWire.TryDecode(MaybachWire.Encode(src), out dst));
            Assert.True(dst.Spawned);
            Assert.Equal(2, dst.PaintIndex);
            Assert.Equal(9, dst.TeleportSeq);
            Assert.InRange(dst.X, -15.33f, -15.31f);
            Assert.InRange(dst.Y, 0.84f, 0.86f);
            Assert.InRange(dst.Z, 12.43f, 12.45f);
            Assert.InRange(dst.YawDegrees, 183.3f, 183.5f);
        }
    }
}
