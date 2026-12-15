using System;
using System.IO;
using System.Reflection;
using SummerSync.Core.Logging;
using UnityEngine;

namespace SummerSync.Unity.World
{
    /// <summary>
    /// Applies the embedded custom garage wall flag texture (<c>SummerSync.textures.flag_garage.png</c>)
    /// directly onto MSC's <c>YARD/Building/LOD/flag</c> renderer so every player sees it automatically
    /// even after MSC's async <c>Images/flag_garage.png</c> loader completes.
    /// </summary>
    internal static class GarageFlagOverride
    {
        private const string ResourceName = "SummerSync.textures.flag_garage.png";
        private const string FlagPath = "/YARD/Building/LOD/flag";
        private const double CheckInterval = 0.5;

        private static Texture2D flagTexture;
        private static bool loadAttempted;
        private static Renderer cachedRenderer;
        private static double nextCheck;
        private static bool loggedApplied;

        public static void Update(bool inMenu, double now, Logger log)
        {
            if (inMenu)
            {
                cachedRenderer = null;
                loggedApplied = false;
                return;
            }

            if (now < nextCheck)
            {
                return;
            }

            nextCheck = now + CheckInterval;

            Texture2D tex = EnsureTexture(log);
            if (tex == null)
            {
                return;
            }

            if (cachedRenderer == null)
            {
                GameObject flagGo = GameObject.Find(FlagPath);
                if (flagGo == null)
                {
                    return;
                }

                cachedRenderer = flagGo.GetComponent<Renderer>();
                if (cachedRenderer == null)
                {
                    return;
                }
            }

            Material mat = cachedRenderer.material;
            if (mat == null)
            {
                return;
            }

            if (mat.mainTexture != tex)
            {
                mat.mainTexture = tex;
                if (mat.HasProperty("_MainTex"))
                {
                    mat.SetTexture("_MainTex", tex);
                }

                if (!loggedApplied && log != null)
                {
                    loggedApplied = true;
                    log.Info(LogCategory.General, "Garage flag texture applied from embedded resource.");
                }
            }
        }

        private static Texture2D EnsureTexture(Logger log)
        {
            if (flagTexture != null)
            {
                return flagTexture;
            }

            if (loadAttempted)
            {
                return null;
            }

            loadAttempted = true;
            try
            {
                Assembly asm = typeof(GarageFlagOverride).Assembly;
                using (Stream stream = asm.GetManifestResourceStream(ResourceName))
                {
                    if (stream == null)
                    {
                        return null;
                    }

                    var bytes = new byte[stream.Length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = stream.Read(bytes, offset, bytes.Length - offset);
                        if (read <= 0) break;
                        offset += read;
                    }

                    var tex = new Texture2D(2, 2, TextureFormat.RGB24, true);
                    if (!tex.LoadImage(bytes) || tex.width < 2 || tex.height < 2)
                    {
                        UnityEngine.Object.Destroy(tex);
                        return null;
                    }

                    tex.wrapMode = TextureWrapMode.Clamp;
                    tex.filterMode = FilterMode.Bilinear;
                    UnityEngine.Object.DontDestroyOnLoad(tex);
                    flagTexture = tex;
                    return flagTexture;
                }
            }
            catch (Exception ex)
            {
                if (log != null)
                {
                    log.Warning(LogCategory.General, "Failed to load embedded garage flag texture: " + ex.Message);
                }

                return null;
            }
        }
    }
}
