using System;
using System.Collections.Generic;
using System.Reflection;
using MSCLoader;
using UnityEngine;

namespace SummerSync.Unity.World
{
    /// <summary>
    /// Reflection bridge to BetterCheatBox.dll: finds the loaded mod, its noclip flag and the SpawnAtPlayer method.
    /// Nothing here depends on a compile-time reference to the mod.
    /// </summary>
    internal static class CheatBoxCompat
    {
        private static bool searched;
        private static Mod mod;
        private static Type modType;
        private static FieldInfo flyModeField;
        private static FieldInfo spawnAmountField;
        private static MethodInfo spawnAtPlayer;

        public static Mod Mod
        {
            get
            {
                Find();
                return mod;
            }
        }

        public static MethodInfo SpawnAtPlayer
        {
            get
            {
                Find();
                return spawnAtPlayer;
            }
        }

        public static bool NoclipActive()
        {
            Find();
            if (mod == null || flyModeField == null)
            {
                return false;
            }

            try
            {
                object value = flyModeField.GetValue(mod);
                return value is bool && (bool)value;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static int SpawnAmount(object instance)
        {
            Find();
            if (instance == null || spawnAmountField == null)
            {
                return 1;
            }

            try
            {
                object value = spawnAmountField.GetValue(instance);
                return value is int && (int)value > 0 ? (int)value : 1;
            }
            catch (Exception)
            {
                return 1;
            }
        }

        private static void Find()
        {
            if (searched)
            {
                return;
            }

            searched = true;
            try
            {
                List<Mod> loaded = ModLoader.LoadedMods;
                if (loaded == null)
                {
                    return;
                }

                for (int i = 0; i < loaded.Count; i++)
                {
                    Mod candidate = loaded[i];
                    if (candidate == null)
                    {
                        continue;
                    }

                    Type type = candidate.GetType();
                    if (type.Name != "BetterCheatBox" && !string.Equals(candidate.ID, "BetterCheatBox", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    mod = candidate;
                    modType = type;
                    flyModeField = type.GetField("flyMode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    spawnAmountField = type.GetField("spawnAmmount", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    spawnAtPlayer = type.GetMethod("SpawnAtPlayer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    return;
                }
            }
            catch (Exception)
            {
                // BetterCheatBox is optional; without it this bridge simply does nothing.
            }
        }
    }
}
