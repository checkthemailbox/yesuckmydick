using System;
using System.Globalization;

namespace SummerSync.Core.Weapons
{
    public enum WeaponFireOutcome
    {
        None = 0,
        Fired = 1,
        DryFire = 2,
    }

    /// <summary>
    /// Tracks equipped weapon, per-weapon loaded magazines (infinite reserve ammo), fire cooldowns,
    /// and reload progress. Pure logic, shared between Unity and unit tests.
    /// </summary>
    public sealed class WeaponLoadout
    {
        private readonly int[] loaded;
        private WeaponId active = WeaponId.None;
        private WeaponId lastSelected = WeaponId.Pistol;
        private float fireCooldown;
        private float reloadRemaining;
        private float reloadDuration;
        private bool triggerWasDown;
        private int shotSequence;

        public WeaponLoadout()
        {
            loaded = new int[WeaponCatalog.All.Length];
            RefillAll();
        }

        public WeaponId Active
        {
            get { return active; }
        }

        public WeaponId LastSelected
        {
            get { return lastSelected; }
        }

        public WeaponSpec ActiveSpec
        {
            get { return WeaponCatalog.Get(active); }
        }

        public bool IsEquipped
        {
            get { return active != WeaponId.None; }
        }

        public bool IsReloading
        {
            get { return reloadRemaining > 0f; }
        }

        public float ReloadProgress
        {
            get
            {
                if (reloadRemaining <= 0f || reloadDuration <= 0f)
                {
                    return 0f;
                }

                float p = 1f - (reloadRemaining / reloadDuration);
                if (p < 0f) return 0f;
                if (p > 1f) return 1f;
                return p;
            }
        }

        public int LoadedAmmo
        {
            get { return GetLoaded(active); }
        }

        public int MagSize
        {
            get
            {
                WeaponSpec spec = ActiveSpec;
                return spec == null ? 0 : spec.MagSize;
            }
        }

        public int ShotSequence
        {
            get { return shotSequence; }
        }

        public int GetLoaded(WeaponId id)
        {
            int index = (int)id - 1;
            if (index < 0 || index >= loaded.Length)
            {
                return 0;
            }

            return loaded[index];
        }

        public void RefillAll()
        {
            for (int i = 0; i < WeaponCatalog.All.Length; i++)
            {
                loaded[i] = WeaponCatalog.All[i].MagSize;
            }
        }

        public bool Select(WeaponId id)
        {
            if (id != WeaponId.None && !WeaponCatalog.IsValid(id))
            {
                return false;
            }

            if (active == id)
            {
                return false;
            }

            active = id;
            if (id != WeaponId.None)
            {
                lastSelected = id;
            }

            reloadRemaining = 0f;
            reloadDuration = 0f;
            fireCooldown = 0.22f;
            triggerWasDown = false;
            return true;
        }

        public bool ToggleEquip()
        {
            return active == WeaponId.None ? Select(lastSelected) : Select(WeaponId.None);
        }

        public bool Cycle(int step)
        {
            if (step == 0)
            {
                return false;
            }

            int count = WeaponCatalog.All.Length;
            int current = active == WeaponId.None ? ((int)lastSelected - 1) : ((int)active - 1);
            if (active == WeaponId.None)
            {
                return Select(lastSelected);
            }

            int next = (current + step) % count;
            if (next < 0)
            {
                next += count;
            }

            return Select((WeaponId)(next + 1));
        }

        public bool StartReload()
        {
            WeaponSpec spec = ActiveSpec;
            if (spec == null || IsReloading)
            {
                return false;
            }

            int index = (int)active - 1;
            if (loaded[index] >= spec.MagSize)
            {
                return false;
            }

            reloadDuration = spec.ReloadDuration;
            reloadRemaining = spec.ReloadDuration;
            return true;
        }

        /// <summary>
        /// Advances cooldowns and reload timers. Returns true on the exact tick a reload completes.
        /// </summary>
        public bool Tick(float dt)
        {
            if (dt <= 0f)
            {
                return false;
            }

            if (fireCooldown > 0f)
            {
                fireCooldown -= dt;
                if (fireCooldown < 0f)
                {
                    fireCooldown = 0f;
                }
            }

            if (reloadRemaining > 0f)
            {
                reloadRemaining -= dt;
                if (reloadRemaining <= 0f)
                {
                    reloadRemaining = 0f;
                    reloadDuration = 0f;
                    WeaponSpec spec = ActiveSpec;
                    if (spec != null)
                    {
                        loaded[(int)active - 1] = spec.MagSize;
                    }

                    return true;
                }
            }

            return false;
        }

        public WeaponFireOutcome TryFire(bool triggerHeld, bool triggerPressed)
        {
            WeaponSpec spec = ActiveSpec;
            if (spec == null)
            {
                triggerWasDown = triggerHeld;
                return WeaponFireOutcome.None;
            }

            bool wantsShot = spec.FullAuto
                ? (triggerHeld || triggerPressed)
                : (triggerPressed || (triggerHeld && !triggerWasDown));
            triggerWasDown = triggerHeld;

            if (!wantsShot || IsReloading || fireCooldown > 0f)
            {
                return WeaponFireOutcome.None;
            }

            int index = (int)active - 1;
            if (loaded[index] <= 0)
            {
                fireCooldown = 0.25f;
                return WeaponFireOutcome.DryFire;
            }

            loaded[index]--;
            fireCooldown = spec.FireInterval;
            shotSequence++;
            return WeaponFireOutcome.Fired;
        }

        /// <summary>Consumes pod juice / battery percent and emits a synced action sequence (e.g. vape exhale).</summary>
        public void RecordVapePuff(int juiceUsed)
        {
            if (active != WeaponId.Vape)
            {
                return;
            }

            int index = (int)active - 1;
            loaded[index] = Math.Max(0, loaded[index] - Math.Max(1, juiceUsed));
            shotSequence++;
        }
    }

    /// <summary>
    /// Compact TallyReplication wire codec for a player's equipped gun and shots:
    /// key "gun/&lt;playerId&gt;" -> [weaponId, shotSequence, flags, dirX_1000, dirY_1000, dirZ_1000].
    /// </summary>
    public struct WeaponWireState
    {
        public WeaponId Weapon;
        public int ShotSequence;
        public bool Reloading;
        public bool Inhaling;
        public float AimX;
        public float AimY;
        public float AimZ;
    }

    public static class WeaponWire
    {
        public const string KeyPrefix = "gun/";
        private const int Scale = 1000;

        public static string KeyFor(byte playerId)
        {
            return KeyPrefix + playerId.ToString(CultureInfo.InvariantCulture);
        }

        public static bool TryParseKey(string key, out byte playerId)
        {
            playerId = 0;
            if (string.IsNullOrEmpty(key) || !key.StartsWith(KeyPrefix, StringComparison.Ordinal))
            {
                return false;
            }

            return byte.TryParse(
                key.Substring(KeyPrefix.Length),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out playerId);
        }

        public static int[] Encode(WeaponWireState state)
        {
            int flags = (state.Reloading ? 1 : 0) | (state.Inhaling ? 2 : 0);
            return new[]
            {
                (int)state.Weapon,
                state.ShotSequence,
                flags,
                (int)Math.Round(state.AimX * Scale),
                (int)Math.Round(state.AimY * Scale),
                (int)Math.Round(state.AimZ * Scale),
            };
        }

        public static bool TryDecode(int[] values, out WeaponWireState state)
        {
            state = default(WeaponWireState);
            if (values == null || values.Length < 6)
            {
                return false;
            }

            int rawWeapon = values[0];
            if (rawWeapon < 0 || rawWeapon > (int)WeaponId.PhysicsGun)
            {
                rawWeapon = 0;
            }

            state.Weapon = (WeaponId)rawWeapon;
            state.ShotSequence = values[1];
            state.Reloading = (values[2] & 1) != 0;
            state.Inhaling = (values[2] & 2) != 0;
            state.AimX = values[3] / (float)Scale;
            state.AimY = values[4] / (float)Scale;
            state.AimZ = values[5] / (float)Scale;
            return true;
        }
    }
}
