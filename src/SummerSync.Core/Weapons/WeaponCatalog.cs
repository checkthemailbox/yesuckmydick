namespace SummerSync.Core.Weapons
{
    public enum WeaponId
    {
        None = 0,
        Pistol = 1,
        Smg = 2,
        Shotgun = 3,
        Rifle = 4,
        Rpg = 5,
        Vape = 6,
        Sniper = 7,
        GrenadeLauncher = 8,
        Widowmaker = 9,
        Flamethrower = 10,
        PhysicsGun = 11,
    }

    public enum WeaponReloadStyle
    {
        Magazine = 0,
        PumpTube = 1,
        RpgTube = 2,
        VapePod = 3,
        DrumCylinder = 4,
        FuelTank = 5,
        LaserCell = 6,
    }

    public sealed class WeaponSpec
    {
        public WeaponId Id { get; private set; }
        public string Name { get; private set; }
        public string ShortName { get; private set; }
        public string ResourceName { get; private set; }
        public int MagSize { get; private set; }
        public float FireInterval { get; private set; }
        public float ReloadDuration { get; private set; }
        public bool FullAuto { get; private set; }
        public int Pellets { get; private set; }
        public float SpreadDegrees { get; private set; }
        public float Range { get; private set; }
        public float HitImpulse { get; private set; }
        public float RecoilKick { get; private set; }
        public float RecoilPitch { get; private set; }
        public bool IsExplosive { get; private set; }
        public float ProjectileSpeed { get; private set; }
        public float BlastRadius { get; private set; }
        public float BlastForce { get; private set; }
        public WeaponReloadStyle ReloadStyle { get; private set; }
        public float EjectDelay { get; private set; }
        public bool RedShell { get; private set; }
        public bool IsVape { get { return Id == WeaponId.Vape; } }
        public bool IsSniper { get { return Id == WeaponId.Sniper; } }
        public bool IsGrenadeLauncher { get { return Id == WeaponId.GrenadeLauncher; } }
        public bool IsWidowmaker { get { return Id == WeaponId.Widowmaker; } }
        public bool IsFlamethrower { get { return Id == WeaponId.Flamethrower; } }
        public bool IsPhysicsGun { get { return Id == WeaponId.PhysicsGun; } }

        public WeaponSpec(
            WeaponId id,
            string name,
            string shortName,
            string resourceName,
            int magSize,
            float fireInterval,
            float reloadDuration,
            bool fullAuto,
            int pellets,
            float spreadDegrees,
            float range,
            float hitImpulse,
            float recoilKick,
            float recoilPitch,
            bool isExplosive,
            float projectileSpeed,
            float blastRadius,
            float blastForce,
            WeaponReloadStyle reloadStyle,
            float ejectDelay,
            bool redShell)
        {
            Id = id;
            Name = name;
            ShortName = shortName;
            ResourceName = resourceName;
            MagSize = magSize;
            FireInterval = fireInterval;
            ReloadDuration = reloadDuration;
            FullAuto = fullAuto;
            Pellets = pellets;
            SpreadDegrees = spreadDegrees;
            Range = range;
            HitImpulse = hitImpulse;
            RecoilKick = recoilKick;
            RecoilPitch = recoilPitch;
            IsExplosive = isExplosive;
            ProjectileSpeed = projectileSpeed;
            BlastRadius = blastRadius;
            BlastForce = blastForce;
            ReloadStyle = reloadStyle;
            EjectDelay = ejectDelay;
            RedShell = redShell;
        }
    }

    public static class WeaponCatalog
    {
        public const int WeaponCount = 11;

        public static readonly WeaponSpec[] All =
        {
            new WeaponSpec(
                WeaponId.Pistol,
                "9mm Pistol",
                "PISTOL",
                "SummerSync.models.gun_pistol.ssmesh",
                12,
                0.18f,
                1.35f,
                false,
                1,
                0.75f,
                140f,
                140f,
                0.045f,
                7.5f,
                false,
                0f,
                0f,
                0f,
                WeaponReloadStyle.Magazine,
                0.02f,
                false),
            new WeaponSpec(
                WeaponId.Smg,
                "9mm SMG",
                "SMG",
                "SummerSync.models.gun_smg.ssmesh",
                30,
                0.085f,
                1.75f,
                true,
                1,
                1.85f,
                130f,
                110f,
                0.032f,
                4.2f,
                false,
                0f,
                0f,
                0f,
                WeaponReloadStyle.Magazine,
                0.015f,
                false),
            new WeaponSpec(
                WeaponId.Shotgun,
                "12ga Pump Shotgun",
                "SHOTGUN",
                "SummerSync.models.gun_shotgun.ssmesh",
                6,
                0.78f,
                1.85f,
                false,
                8,
                5.4f,
                85f,
                135f,
                0.095f,
                14.5f,
                false,
                0f,
                0f,
                0f,
                WeaponReloadStyle.PumpTube,
                0.28f,
                true),
            new WeaponSpec(
                WeaponId.Rifle,
                "RK-62 7.62 Rifle",
                "RK-62",
                "SummerSync.models.gun_rifle.ssmesh",
                30,
                0.105f,
                1.95f,
                true,
                1,
                1.25f,
                260f,
                220f,
                0.055f,
                6.8f,
                false,
                0f,
                0f,
                0f,
                WeaponReloadStyle.Magazine,
                0.02f,
                false),
            new WeaponSpec(
                WeaponId.Rpg,
                "RPG-7 Launcher",
                "RPG-7",
                "SummerSync.models.gun_rpg.ssmesh",
                1,
                1.10f,
                2.35f,
                false,
                1,
                0.35f,
                420f,
                400f,
                0.14f,
                18.0f,
                true,
                46f,
                11.5f,
                18000f,
                WeaponReloadStyle.RpgTube,
                0f,
                false),
            new WeaponSpec(
                WeaponId.Vape,
                "Sub-Ohm Box Vape",
                "VAPE",
                "SummerSync.models.gun_vape.ssmesh",
                100,
                0.25f,
                1.40f,
                true,
                0,
                0f,
                0f,
                0f,
                0f,
                0f,
                false,
                0f,
                0f,
                0f,
                WeaponReloadStyle.VapePod,
                0f,
                false),
            new WeaponSpec(
                WeaponId.Sniper,
                "Sako TRG-42 Sniper",
                "SNIPER",
                "SummerSync.models.gun_sniper.ssmesh",
                5,
                1.20f,
                2.35f,
                false,
                1,
                0.06f,
                650f,
                460f,
                0.105f,
                13.5f,
                false,
                0f,
                0f,
                0f,
                WeaponReloadStyle.Magazine,
                0.34f,
                false),
            new WeaponSpec(
                WeaponId.GrenadeLauncher,
                "MGL-6 40mm Launcher",
                "GL-40",
                "SummerSync.models.gun_grenade_launcher.ssmesh",
                6,
                0.56f,
                2.45f,
                false,
                1,
                0.85f,
                240f,
                340f,
                0.085f,
                11.5f,
                true,
                29f,
                9.2f,
                14000f,
                WeaponReloadStyle.DrumCylinder,
                0f,
                false),
            new WeaponSpec(
                WeaponId.Widowmaker,
                "Widowmaker Laser",
                "WIDOW",
                "SummerSync.models.gun_widowmaker.ssmesh",
                120,
                0.055f,
                2.20f,
                true,
                1,
                1.35f,
                320f,
                175f,
                0.018f,
                1.8f,
                false,
                0f,
                0f,
                0f,
                WeaponReloadStyle.LaserCell,
                0f,
                false),
            new WeaponSpec(
                WeaponId.Flamethrower,
                "M2A1 Flamethrower",
                "FLAME",
                "SummerSync.models.gun_flamethrower.ssmesh",
                100,
                0.055f,
                2.30f,
                true,
                1,
                3.2f,
                13.5f,
                18f,
                0.012f,
                0.9f,
                false,
                0f,
                0f,
                0f,
                WeaponReloadStyle.FuelTank,
                0f,
                false),
            new WeaponSpec(
                WeaponId.PhysicsGun,
                "GMod Physics Gun",
                "PHYSGUN",
                "SummerSync.models.gun_physgun.ssmesh",
                100,
                0.10f,
                0.80f,
                true,
                0,
                0f,
                45f,
                0f,
                0f,
                0f,
                false,
                0f,
                0f,
                0f,
                WeaponReloadStyle.LaserCell,
                0f,
                false),
        };

        public static WeaponSpec Get(WeaponId id)
        {
            int index = (int)id - 1;
            if (index < 0 || index >= All.Length)
            {
                return null;
            }

            return All[index];
        }

        public static bool IsValid(WeaponId id)
        {
            return id >= WeaponId.Pistol && id <= WeaponId.PhysicsGun;
        }
    }
}
