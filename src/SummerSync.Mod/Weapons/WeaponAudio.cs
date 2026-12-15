using System;
using System.IO;
using System.Reflection;
using SummerSync.Core.Weapons;
using UnityEngine;

namespace SummerSync.Unity.Weapons
{
    /// <summary>
    /// Loads real recorded firearm sound effects (16-bit PCM WAVs embedded inside SummerSync.dll:
    /// gunshots for all 5 weapons, RPG explosion, dry-fire click, and per-weapon real reload foley),
    /// with a safe procedural fallback if any embedded WAV is unavailable.
    /// </summary>
    internal static class WeaponAudio
    {
        private const int FallbackSampleRate = 22050;

        private static AudioClip pistolShot;
        private static AudioClip smgShot;
        private static AudioClip shotgunShot;
        private static AudioClip rifleShot;
        private static AudioClip rpgLaunch;
        private static AudioClip rpgExplosion;
        private static AudioClip dryClick;
        private static AudioClip pistolReload;
        private static AudioClip rifleReload;
        private static AudioClip shotgunReload;
        private static AudioClip rpgReload;
        private static AudioClip npcDeath;
        private static AudioClip vapeInhale;
        private static AudioClip vapeExhale;
        private static AudioClip sniperShot;
        private static AudioClip grenadeLaunch;
        private static AudioClip widowmakerShot;
        private static AudioClip flameLoop;
        private static AudioClip physGunLoop;
        private static AudioClip physGunFreeze;

        public static AudioClip ShotFor(WeaponId id)
        {
            EnsureLoaded();
            switch (id)
            {
                case WeaponId.Pistol: return pistolShot;
                case WeaponId.Smg: return smgShot;
                case WeaponId.Shotgun: return shotgunShot;
                case WeaponId.Rifle: return rifleShot;
                case WeaponId.Rpg: return rpgLaunch;
                case WeaponId.Sniper: return sniperShot;
                case WeaponId.GrenadeLauncher: return grenadeLaunch;
                case WeaponId.Widowmaker: return widowmakerShot;
                default: return pistolShot;
            }
        }

        public static AudioClip ReloadFor(WeaponId id)
        {
            EnsureLoaded();
            switch (id)
            {
                case WeaponId.Pistol: return pistolReload;
                case WeaponId.Smg: return pistolReload;
                case WeaponId.Shotgun: return shotgunReload;
                case WeaponId.Rifle: return rifleReload;
                case WeaponId.Rpg: return rpgReload;
                case WeaponId.Sniper: return rifleReload;
                case WeaponId.GrenadeLauncher: return shotgunReload;
                case WeaponId.Widowmaker: return rpgReload;
                case WeaponId.Flamethrower: return rpgReload;
                default: return pistolReload;
            }
        }

        public static AudioClip Explosion
        {
            get { EnsureLoaded(); return rpgExplosion; }
        }

        public static AudioClip DryClick
        {
            get { EnsureLoaded(); return dryClick; }
        }

        public static AudioClip NpcDeath
        {
            get { EnsureLoaded(); return npcDeath; }
        }

        public static AudioClip VapeInhale
        {
            get { EnsureLoaded(); return vapeInhale; }
        }

        public static AudioClip VapeExhale
        {
            get { EnsureLoaded(); return vapeExhale; }
        }

        public static AudioClip FlameLoop
        {
            get { EnsureLoaded(); return flameLoop; }
        }

        public static AudioClip PhysGunLoop
        {
            get { EnsureLoaded(); return physGunLoop; }
        }

        public static AudioClip PhysGunFreeze
        {
            get { EnsureLoaded(); return physGunFreeze; }
        }

        private static void EnsureLoaded()
        {
            if (pistolShot != null) return;

            pistolShot = LoadEmbeddedWav("SummerSync.sounds.gun_pistol_shot.wav", "ss_pistol_shot")
                ?? BuildFallbackBang("ss_pistol_fb", 0.30f, 180f, 15f, 101);
            smgShot = LoadEmbeddedWav("SummerSync.sounds.gun_smg_shot.wav", "ss_smg_shot")
                ?? BuildFallbackBang("ss_smg_fb", 0.22f, 230f, 20f, 202);
            shotgunShot = LoadEmbeddedWav("SummerSync.sounds.gun_shotgun_shot.wav", "ss_shotgun_shot")
                ?? BuildFallbackBang("ss_shotgun_fb", 0.55f, 95f, 6.5f, 303);
            rifleShot = LoadEmbeddedWav("SummerSync.sounds.gun_rifle_shot.wav", "ss_rifle_shot")
                ?? BuildFallbackBang("ss_rifle_fb", 0.40f, 145f, 11f, 404);
            rpgLaunch = LoadEmbeddedWav("SummerSync.sounds.gun_rpg_launch.wav", "ss_rpg_launch")
                ?? BuildFallbackBang("ss_rpg_fb", 0.75f, 80f, 4.5f, 505);
            rpgExplosion = LoadEmbeddedWav("SummerSync.sounds.gun_rpg_explosion.wav", "ss_rpg_boom")
                ?? BuildFallbackBang("ss_boom_fb", 1.25f, 52f, 2.6f, 606);
            dryClick = LoadEmbeddedWav("SummerSync.sounds.gun_dry_click.wav", "ss_dry_click")
                ?? BuildFallbackBang("ss_dry_fb", 0.08f, 1400f, 55f, 707);
            pistolReload = LoadEmbeddedWav("SummerSync.sounds.gun_pistol_reload.wav", "ss_pistol_reload")
                ?? dryClick;
            rifleReload = LoadEmbeddedWav("SummerSync.sounds.gun_rifle_reload.wav", "ss_rifle_reload")
                ?? pistolReload;
            shotgunReload = LoadEmbeddedWav("SummerSync.sounds.gun_shotgun_reload.wav", "ss_shotgun_reload")
                ?? pistolReload;
            rpgReload = LoadEmbeddedWav("SummerSync.sounds.gun_rpg_reload.wav", "ss_rpg_reload")
                ?? pistolReload;
            npcDeath = LoadEmbeddedWav("SummerSync.sounds.npc_death_hi.wav", "ss_npc_death_hi")
                ?? dryClick;
            vapeInhale = LoadEmbeddedWav("SummerSync.sounds.vape_inhale.wav", "ss_vape_inhale")
                ?? dryClick;
            vapeExhale = LoadEmbeddedWav("SummerSync.sounds.vape_exhale.wav", "ss_vape_exhale")
                ?? dryClick;
            sniperShot = LoadEmbeddedWav("SummerSync.sounds.gun_sniper.wav", "ss_sniper_shot")
                ?? rifleShot;
            grenadeLaunch = LoadEmbeddedWav("SummerSync.sounds.gun_grenade_launch.wav", "ss_gl_shot")
                ?? rpgLaunch;
            widowmakerShot = LoadEmbeddedWav("SummerSync.sounds.gun_widowmaker.wav", "ss_widow_shot")
                ?? smgShot;
            flameLoop = LoadEmbeddedWav("SummerSync.sounds.gun_flame_loop.wav", "ss_flame_loop")
                ?? vapeInhale;
            physGunLoop = LoadEmbeddedWav("SummerSync.sounds.gun_physgun_loop.wav", "ss_physgun_loop")
                ?? vapeInhale;
            physGunFreeze = LoadEmbeddedWav("SummerSync.sounds.gun_physgun_freeze.wav", "ss_physgun_freeze")
                ?? dryClick;
        }

        private static AudioClip LoadEmbeddedWav(string resourceName, string clipName)
        {
            try
            {
                Assembly asm = typeof(WeaponAudio).Assembly;
                using (Stream stream = asm.GetManifestResourceStream(resourceName))
                {
                    if (stream == null) return null;
                    using (var reader = new BinaryReader(stream))
                    {
                        if (reader.ReadUInt32() != 0x46464952u) return null; // "RIFF"
                        reader.ReadUInt32(); // file size
                        if (reader.ReadUInt32() != 0x45564157u) return null; // "WAVE"

                        int channels = 1;
                        int sampleRate = 22050;
                        int bitsPerSample = 16;
                        byte[] pcmBytes = null;

                        while (stream.Position + 8 <= stream.Length)
                        {
                            uint chunkId = reader.ReadUInt32();
                            int chunkSize = reader.ReadInt32();
                            if (chunkSize < 0 || stream.Position + chunkSize > stream.Length)
                            {
                                break;
                            }

                            if (chunkId == 0x20746D66u) // "fmt "
                            {
                                long start = stream.Position;
                                ushort audioFormat = reader.ReadUInt16();
                                channels = reader.ReadUInt16();
                                sampleRate = reader.ReadInt32();
                                reader.ReadInt32(); // byte rate
                                reader.ReadUInt16(); // block align
                                bitsPerSample = reader.ReadUInt16();
                                stream.Position = start + chunkSize;
                                if (audioFormat != 1 || bitsPerSample != 16 || channels < 1 || channels > 2)
                                {
                                    return null;
                                }
                            }
                            else if (chunkId == 0x61746164u) // "data"
                            {
                                pcmBytes = reader.ReadBytes(chunkSize);
                                break;
                            }
                            else
                            {
                                stream.Position += chunkSize;
                            }

                            if ((chunkSize & 1) != 0 && stream.Position < stream.Length)
                            {
                                stream.Position++;
                            }
                        }

                        if (pcmBytes == null || pcmBytes.Length < 4)
                        {
                            return null;
                        }

                        int sampleCount = pcmBytes.Length / 2;
                        var samples = new float[sampleCount];
                        for (int i = 0; i < sampleCount; i++)
                        {
                            short s = (short)(pcmBytes[i * 2] | (pcmBytes[i * 2 + 1] << 8));
                            samples[i] = s / 32768f;
                        }

                        int frameCount = sampleCount / channels;
                        AudioClip clip = AudioClip.Create(clipName, frameCount, channels, sampleRate, false);
                        clip.SetData(samples, 0);
                        return clip;
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static AudioClip BuildFallbackBang(string name, float duration, float hz, float decay, uint seed)
        {
            int count = (int)(FallbackSampleRate * duration);
            var data = new float[count];
            uint rng = seed;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)FallbackSampleRate;
                rng = rng * 1664525u + 1013904223u;
                float noise = ((rng >> 9) / 4194304f) - 1f;
                float env = Mathf.Exp(-t * decay);
                float tone = Mathf.Sin(6.283185f * hz * t) * 0.45f + noise * 0.55f;
                data[i] = Mathf.Clamp(tone * env, -1f, 1f);
            }

            AudioClip clip = AudioClip.Create(name, count, 1, FallbackSampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
