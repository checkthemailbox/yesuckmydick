using System;
using SummerSync.Core.Weapons;
using UnityEngine;

namespace SummerSync.Unity.Weapons
{
    /// <summary>
    /// Synthesizes crisp punchy gunfire, dry-fire, reload, pump-rack, and RPG explosion AudioClips
    /// at runtime (no external WAV assets required).
    /// </summary>
    internal static class WeaponAudio
    {
        private const int SampleRate = 22050;

        private static AudioClip pistolShot;
        private static AudioClip smgShot;
        private static AudioClip shotgunShot;
        private static AudioClip rifleShot;
        private static AudioClip rpgLaunch;
        private static AudioClip rpgExplosion;
        private static AudioClip dryClick;
        private static AudioClip reloadMag;
        private static AudioClip reloadRack;

        public static AudioClip ShotFor(WeaponId id)
        {
            EnsureBuilt();
            switch (id)
            {
                case WeaponId.Pistol: return pistolShot;
                case WeaponId.Smg: return smgShot;
                case WeaponId.Shotgun: return shotgunShot;
                case WeaponId.Rifle: return rifleShot;
                case WeaponId.Rpg: return rpgLaunch;
                default: return pistolShot;
            }
        }

        public static AudioClip Explosion
        {
            get { EnsureBuilt(); return rpgExplosion; }
        }

        public static AudioClip DryClick
        {
            get { EnsureBuilt(); return dryClick; }
        }

        public static AudioClip ReloadMag
        {
            get { EnsureBuilt(); return reloadMag; }
        }

        public static AudioClip ReloadRack
        {
            get { EnsureBuilt(); return reloadRack; }
        }

        private static void EnsureBuilt()
        {
            if (pistolShot != null) return;
            pistolShot = BuildGunshot("ss_pistol", 0.34f, 190f, 16f, 0.85f, 101);
            smgShot = BuildGunshot("ss_smg", 0.24f, 240f, 22f, 0.78f, 202);
            shotgunShot = BuildGunshot("ss_shotgun", 0.62f, 95f, 6.5f, 1.0f, 303);
            rifleShot = BuildGunshot("ss_rifle", 0.44f, 145f, 11.5f, 0.94f, 404);
            rpgLaunch = BuildRpgLaunch("ss_rpg_launch");
            rpgExplosion = BuildExplosion("ss_rpg_boom");
            dryClick = BuildClick("ss_dry_click", 0.08f, 1450f, 505);
            reloadMag = BuildClick("ss_reload_mag", 0.14f, 520f, 606);
            reloadRack = BuildRack("ss_reload_rack");
        }

        private static AudioClip BuildGunshot(string name, float duration, float punchHz, float decay, float gain, uint seed)
        {
            int count = (int)(SampleRate * duration);
            var data = new float[count];
            uint rng = seed;
            float lp = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                rng = rng * 1664525u + 1013904223u;
                float noise = ((rng >> 9) / 4194304f) - 1f;
                lp = lp * 0.55f + noise * 0.45f;

                float crack = Mathf.Exp(-t * decay * 3.2f) * noise;
                float body = Mathf.Exp(-t * decay) * lp;
                float punch = Mathf.Exp(-t * decay * 1.4f) * Mathf.Sin(6.283185f * punchHz * t * Mathf.Exp(-t * 4f));
                float tail = Mathf.Exp(-t * (decay * 0.42f)) * lp * 0.28f;

                float sample = (crack * 0.85f + body * 0.7f + punch * 0.65f + tail) * gain;
                data[i] = Mathf.Clamp((float)Math.Tanh(sample * 1.6f), -1f, 1f);
            }

            return MakeClip(name, data);
        }

        private static AudioClip BuildRpgLaunch(string name)
        {
            const float duration = 0.85f;
            int count = (int)(SampleRate * duration);
            var data = new float[count];
            uint rng = 707;
            float lp = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                rng = rng * 1664525u + 1013904223u;
                float noise = ((rng >> 9) / 4194304f) - 1f;
                lp = lp * 0.72f + noise * 0.28f;

                float pop = Mathf.Exp(-t * 14f) * Mathf.Sin(6.283185f * 85f * t) * 0.9f;
                float whooshEnv = Mathf.Clamp01(t / 0.04f) * Mathf.Exp(-t * 3.2f);
                float whoosh = (noise * 0.45f + lp * 0.75f) * whooshEnv;
                data[i] = Mathf.Clamp((float)Math.Tanh((pop + whoosh) * 1.5f), -1f, 1f);
            }

            return MakeClip(name, data);
        }

        private static AudioClip BuildExplosion(string name)
        {
            const float duration = 1.65f;
            int count = (int)(SampleRate * duration);
            var data = new float[count];
            uint rng = 808;
            float lp1 = 0f;
            float lp2 = 0f;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                rng = rng * 1664525u + 1013904223u;
                float noise = ((rng >> 9) / 4194304f) - 1f;
                lp1 = lp1 * 0.82f + noise * 0.18f;
                lp2 = lp2 * 0.93f + lp1 * 0.07f;

                float shock = Mathf.Exp(-t * 18f) * noise * 0.9f;
                float boom = Mathf.Exp(-t * 3.2f) * Mathf.Sin(6.283185f * (52f * Mathf.Exp(-t * 1.2f)) * t) * 1.1f;
                float rumble = Mathf.Exp(-t * 1.8f) * (lp1 * 0.5f + lp2 * 1.4f);
                data[i] = Mathf.Clamp((float)Math.Tanh((shock + boom + rumble) * 1.45f), -1f, 1f);
            }

            return MakeClip(name, data);
        }

        private static AudioClip BuildClick(string name, float duration, float freq, uint seed)
        {
            int count = (int)(SampleRate * duration);
            var data = new float[count];
            uint rng = seed;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                rng = rng * 1664525u + 1013904223u;
                float noise = ((rng >> 9) / 4194304f) - 1f;
                float env = Mathf.Exp(-t * 58f);
                float tone = Mathf.Sin(6.283185f * freq * t) * 0.55f + noise * 0.45f;
                data[i] = Mathf.Clamp(tone * env * 0.85f, -1f, 1f);
            }

            return MakeClip(name, data);
        }

        private static AudioClip BuildRack(string name)
        {
            const float duration = 0.28f;
            int count = (int)(SampleRate * duration);
            var data = new float[count];
            uint rng = 909;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)SampleRate;
                rng = rng * 1664525u + 1013904223u;
                float noise = ((rng >> 9) / 4194304f) - 1f;
                float a = Mathf.Exp(-Mathf.Abs(t - 0.05f) * 65f);
                float b = Mathf.Exp(-Mathf.Abs(t - 0.17f) * 65f);
                float clack = (Mathf.Sin(6.283185f * 820f * t) * 0.5f + noise * 0.5f) * (a + b * 1.15f);
                data[i] = Mathf.Clamp(clack * 0.8f, -1f, 1f);
            }

            return MakeClip(name, data);
        }

        private static AudioClip MakeClip(string name, float[] data)
        {
            AudioClip clip = AudioClip.Create(name, data.Length, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
