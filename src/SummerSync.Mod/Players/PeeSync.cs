using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SummerSync.Core.Hashing;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.Outfits;
using SummerSync.Core.Players;
using SummerSync.Core.World;
using UnityEngine;

namespace SummerSync.Unity.Players
{
    /// <summary>
    /// Applies local pee customization settings and synchronizes every player's <see cref="PeeStyle"/> and custom pee
    /// images across the session using <see cref="TallyReplication"/> and <see cref="ShirtShare"/>.
    /// </summary>
    internal sealed class PeeSync
    {
        public const string ImportFolderName = "PeeImages";
        private const string CacheFolderName = "PeeImageCache";
        private const int ShapeTexSize = 64;

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly string folder;
        private readonly string importFolder;
        private readonly Dictionary<byte, PeeStyle> styles = new Dictionary<byte, PeeStyle>();
        private readonly Dictionary<ulong, Texture2D> remoteTextures = new Dictionary<ulong, Texture2D>();

        private TallyReplication current;
        private ShirtShare share;
        private PeeStyle myStyle = PeeStyle.DefaultStyle;
        private ulong myImageId;
        private byte[] myImageBytes;
        private Texture2D myImageTexture;
        private Texture2D circleTexture;
        private Texture2D squareTexture;
        private string lastImagePath;
        private bool triedDefaultImage;
        private bool reloadRequested;
        private bool told;

        private ParticleEmitter lastAppliedStream;
        private PeeStyle lastAppliedStyle;
        private Texture2D lastAppliedTexture;

        public PeeSync(Logger log, NetworkManager manager, string settingsFolder)
        {
            this.log = log;
            this.manager = manager;
            folder = settingsFolder;
            importFolder = string.IsNullOrEmpty(folder) ? null : Path.Combine(folder, ImportFolderName);
            if (!string.IsNullOrEmpty(importFolder))
            {
                try
                {
                    Directory.CreateDirectory(importFolder);
                }
                catch (Exception exception)
                {
                    log.Warning(LogCategory.Player, "Could not create custom pee images folder: " + exception.Message);
                }
            }

            ModRuntime.PeeImageReloadRequested += OnReloadRequested;
        }

        public float RainbowHue { get; private set; }

        public PeeStyle StyleOf(byte player)
        {
            NetSession session = manager.Session;
            if (session == null || player == session.LocalPlayerId)
            {
                return myStyle;
            }

            PeeStyle style;
            return styles.TryGetValue(player, out style) ? style : PeeStyle.DefaultStyle;
        }

        public Texture2D TextureFor(PeeStyle style)
        {
            switch (style.Shape)
            {
                case PeeShape.Circle:
                    return GetCircleTexture();
                case PeeShape.Square:
                    return GetSquareTexture();
                case PeeShape.CustomImage:
                    if (style.ImageId == 0)
                    {
                        return null;
                    }

                    if (style.ImageId == myImageId && myImageTexture != null)
                    {
                        return myImageTexture;
                    }

                    Texture2D cached;
                    if (remoteTextures.TryGetValue(style.ImageId, out cached))
                    {
                        return cached;
                    }

                    byte[] bytes = share == null ? null : share.Get(style.ImageId);
                    ShirtCanvas canvas;
                    string problem;
                    if (bytes == null || !ShirtCodec.TryDecode(bytes, out canvas, out problem))
                    {
                        return null;
                    }

                    Texture2D made = CanvasToTexture(canvas);
                    remoteTextures[style.ImageId] = made;
                    return made;
                default:
                    return null;
            }
        }

        public void LateUpdate(bool inWorld)
        {
            RainbowHue = Mathf.Repeat(Time.realtimeSinceStartup * 0.45f, 1f);

            string imagePath;
            PeeStyle local = ModRuntime.ReadLocalPeeSettings(out imagePath);
            bool pathChanged = !string.Equals(imagePath, lastImagePath, StringComparison.Ordinal);
            if (reloadRequested || pathChanged || (local.Shape == PeeShape.CustomImage && !triedDefaultImage))
            {
                reloadRequested = false;
                lastImagePath = imagePath;
                if (local.Shape == PeeShape.CustomImage || !string.IsNullOrEmpty(imagePath))
                {
                    triedDefaultImage = true;
                    LoadMyImage(ResolveImagePath(imagePath));
                }
            }

            if (local.Shape == PeeShape.CustomImage && myImageId != 0 && myImageBytes != null)
            {
                local.ImageId = myImageId;
                local.ImageSize = myImageBytes.Length;
            }
            else
            {
                local.ImageId = 0;
                local.ImageSize = 0;
            }

            if (local != myStyle)
            {
                myStyle = local;
                told = false;
            }

            SyncNetwork();

            if (!inWorld)
            {
                lastAppliedStream = null;
                return;
            }

            PlayerActions actions = PlayerActions.Current;
            ParticleEmitter stream = actions == null ? null : actions.Stream;
            if (stream != null)
            {
                Texture2D tex = TextureFor(myStyle);
                if (stream != lastAppliedStream || myStyle != lastAppliedStyle || tex != lastAppliedTexture || myStyle.Rainbow || stream.gameObject.activeInHierarchy)
                {
                    PlayerActions.ApplyPeeStyle(stream, actions, myStyle, tex, RainbowHue);
                    lastAppliedStream = stream;
                    lastAppliedStyle = myStyle;
                    lastAppliedTexture = tex;
                }
            }
        }

        public void Dispose()
        {
            ModRuntime.PeeImageReloadRequested -= OnReloadRequested;
            if (current != null)
            {
                current.StateWanted -= OnStateWanted;
                current = null;
            }

            if (share != null)
            {
                share.Arrived -= OnArrived;
                share = null;
            }

            DestroyTexture(ref myImageTexture);
            DestroyTexture(ref circleTexture);
            DestroyTexture(ref squareTexture);
            foreach (KeyValuePair<ulong, Texture2D> pair in remoteTextures)
            {
                if (pair.Value != null)
                {
                    UnityEngine.Object.Destroy(pair.Value);
                }
            }

            remoteTextures.Clear();
        }

        private void OnReloadRequested()
        {
            reloadRequested = true;
        }

        private void SyncNetwork()
        {
            TallyReplication tallies = manager.Tallies;
            if (tallies != current)
            {
                if (current != null)
                {
                    current.StateWanted -= OnStateWanted;
                }

                current = tallies;
                styles.Clear();
                told = false;
                if (current != null)
                {
                    current.StateWanted += OnStateWanted;
                }
            }

            ShirtShare shirts = manager.Shirts;
            if (shirts != share)
            {
                if (share != null)
                {
                    share.Arrived -= OnArrived;
                }

                share = shirts;
                if (share != null)
                {
                    share.Arrived += OnArrived;
                    if (myImageBytes != null)
                    {
                        share.Keep(myImageBytes);
                    }
                }
            }

            NetSession session = manager.Session;
            if (current == null || session == null || session.State != SessionState.Connected || told)
            {
                return;
            }

            told = true;
            string me = session.LocalPlayerId.ToString(CultureInfo.InvariantCulture);
            current.Set(PeeStyle.TallyPrefix + me, myStyle.ToValues());
        }

        private void OnStateWanted(string key, int[] values)
        {
            if (!key.StartsWith(PeeStyle.TallyPrefix, StringComparison.Ordinal))
            {
                return;
            }

            byte player;
            if (!byte.TryParse(key.Substring(PeeStyle.TallyPrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out player))
            {
                return;
            }

            PeeStyle style = PeeStyle.FromValues(values);
            styles[player] = style;

            NetSession session = manager.Session;
            if (style.ImageId == 0 || style.ImageSize <= 0 || share == null || session == null || player == session.LocalPlayerId)
            {
                return;
            }

            if (!share.Has(style.ImageId))
            {
                byte[] kept = ReadCached(style.ImageId, style.ImageSize);
                if (kept != null)
                {
                    share.Keep(kept);
                }
            }

            if (!share.Has(style.ImageId))
            {
                share.Need(player, style.ImageId, style.ImageSize);
            }
        }

        private void OnArrived(ulong id)
        {
            if (!IsImageReferenced(id))
            {
                return;
            }

            byte[] bytes = share == null ? null : share.Get(id);
            if (bytes == null || string.IsNullOrEmpty(folder))
            {
                return;
            }

            try
            {
                string cache = Path.Combine(folder, CacheFolderName);
                Directory.CreateDirectory(cache);
                File.WriteAllBytes(Path.Combine(cache, id.ToString("x16", CultureInfo.InvariantCulture) + ".ssshirt"), bytes);
            }
            catch (Exception exception)
            {
                log.Warning(LogCategory.Player, "A custom pee image could not be cached: " + exception.Message);
            }
        }

        private bool IsImageReferenced(ulong id)
        {
            foreach (KeyValuePair<byte, PeeStyle> pair in styles)
            {
                if (pair.Value.ImageId == id)
                {
                    return true;
                }
            }

            return false;
        }

        private byte[] ReadCached(ulong id, int size)
        {
            if (string.IsNullOrEmpty(folder))
            {
                return null;
            }

            try
            {
                string path = Path.Combine(Path.Combine(folder, CacheFolderName), id.ToString("x16", CultureInfo.InvariantCulture) + ".ssshirt");
                if (!File.Exists(path) || new FileInfo(path).Length != size)
                {
                    return null;
                }

                byte[] bytes = File.ReadAllBytes(path);
                return Fnv1a.Hash64(bytes) == id ? bytes : null;
            }
            catch (Exception exception)
            {
                log.Warning(LogCategory.Player, "A cached pee image could not be read: " + exception.Message);
                return null;
            }
        }

        private string ResolveImagePath(string settingValue)
        {
            if (!string.IsNullOrEmpty(settingValue))
            {
                if (Path.IsPathRooted(settingValue))
                {
                    return File.Exists(settingValue) ? settingValue : null;
                }

                if (!string.IsNullOrEmpty(importFolder))
                {
                    string candidate = Path.Combine(importFolder, settingValue);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }

                    string[] extensions = { ".png", ".jpg", ".jpeg" };
                    for (int i = 0; i < extensions.Length; i++)
                    {
                        string withExt = candidate + extensions[i];
                        if (File.Exists(withExt))
                        {
                            return withExt;
                        }
                    }
                }

                return File.Exists(settingValue) ? settingValue : null;
            }

            if (string.IsNullOrEmpty(importFolder) || !Directory.Exists(importFolder))
            {
                return null;
            }

            string[] files = Directory.GetFiles(importFolder);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Length; i++)
            {
                string ext = Path.GetExtension(files[i]);
                if (string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase))
                {
                    return files[i];
                }
            }

            return null;
        }

        private void LoadMyImage(string resolvedPath)
        {
            if (string.IsNullOrEmpty(resolvedPath))
            {
                myImageId = 0;
                myImageBytes = null;
                DestroyTexture(ref myImageTexture);
                return;
            }

            var canvas = new ShirtCanvas(PeeStyle.CustomImageSize);
            string result = ShirtPainter.ImportInto(canvas, resolvedPath, ShirtCanvas.Front, log);
            if (canvas.IsEmpty)
            {
                log.Warning(LogCategory.Player, "Custom pee image could not be loaded: " + result);
                myImageId = 0;
                myImageBytes = null;
                DestroyTexture(ref myImageTexture);
                return;
            }

            byte[] bytes = ShirtCodec.Encode(canvas);
            ulong id = Fnv1a.Hash64(bytes);
            myImageId = id;
            myImageBytes = bytes;
            DestroyTexture(ref myImageTexture);
            myImageTexture = CanvasToTexture(canvas);
            if (share != null)
            {
                share.Keep(myImageBytes);
            }

            log.Info(LogCategory.Player, "Custom pee image ready (" + bytes.Length + " bytes, " + id.ToString("x16", CultureInfo.InvariantCulture) + ").");
        }

        private static Texture2D CanvasToTexture(ShirtCanvas canvas)
        {
            int size = canvas.Size;
            byte[] px = canvas.Pixels(ShirtCanvas.Front);
            var colors = new Color32[size * size];
            for (int row = 0; row < size; row++)
            {
                int src = (size - 1 - row) * size * 4;
                int dst = row * size;
                for (int col = 0; col < size; col++, src += 4)
                {
                    colors[dst + col] = new Color32(px[src], px[src + 1], px[src + 2], px[src + 3]);
                }
            }

            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            texture.SetPixels32(colors);
            texture.Apply(false, true);
            return texture;
        }

        private Texture2D GetCircleTexture()
        {
            if (circleTexture != null)
            {
                return circleTexture;
            }

            var colors = new Color32[ShapeTexSize * ShapeTexSize];
            const float center = (ShapeTexSize - 1) * 0.5f;
            const float radius = 27.5f;
            const float feather = 1.5f;
            for (int y = 0; y < ShapeTexSize; y++)
            {
                int row = y * ShapeTexSize;
                float dy = y - center;
                for (int x = 0; x < ShapeTexSize; x++)
                {
                    float dx = x - center;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01((radius - dist) / feather);
                    colors[row + x] = new Color32(255, 255, 255, (byte)(alpha * 255f + 0.5f));
                }
            }

            circleTexture = new Texture2D(ShapeTexSize, ShapeTexSize, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            circleTexture.SetPixels32(colors);
            circleTexture.Apply(false, true);
            return circleTexture;
        }

        private Texture2D GetSquareTexture()
        {
            if (squareTexture != null)
            {
                return squareTexture;
            }

            var colors = new Color32[ShapeTexSize * ShapeTexSize];
            for (int y = 0; y < ShapeTexSize; y++)
            {
                int row = y * ShapeTexSize;
                bool inY = y >= 4 && y <= ShapeTexSize - 5;
                for (int x = 0; x < ShapeTexSize; x++)
                {
                    bool inside = inY && x >= 4 && x <= ShapeTexSize - 5;
                    colors[row + x] = inside ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
                }
            }

            squareTexture = new Texture2D(ShapeTexSize, ShapeTexSize, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            squareTexture.SetPixels32(colors);
            squareTexture.Apply(false, true);
            return squareTexture;
        }

        private static void DestroyTexture(ref Texture2D texture)
        {
            if (texture != null)
            {
                UnityEngine.Object.Destroy(texture);
                texture = null;
            }
        }
    }
}
