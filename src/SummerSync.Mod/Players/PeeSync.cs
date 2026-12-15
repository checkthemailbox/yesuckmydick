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
        private const string SavedImageFile = "pee-image.ssshirt";
        private const int ShapeTexSize = 64;
        private const long MaxUploadBytes = 24L * 1024 * 1024;
        private const int MaxUploadSide = 8192;

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly string folder;
        private readonly string importFolder;
        private readonly Dictionary<byte, PeeStyle> styles = new Dictionary<byte, PeeStyle>();
        private readonly Dictionary<ulong, Texture2D> remoteTextures = new Dictionary<ulong, Texture2D>();
        private readonly object uploadLock = new object();

        private TallyReplication current;
        private ShirtShare share;
        private PeeStyle myStyle = PeeStyle.DefaultStyle;
        private ulong myImageId;
        private byte[] myImageBytes;
        private Texture2D myImageTexture;
        private Texture2D circleTexture;
        private Texture2D squareTexture;
        private string lastImagePath;
        private string pendingUploadPath;
        private string pendingUploadError;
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

            LoadSavedImage();
            ModRuntime.PeeImageReloadRequested += OnReloadRequested;
            ModRuntime.PeeImageUploadRequested += OnUploadRequested;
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

            string uploadPath = null;
            string uploadError = null;
            lock (uploadLock)
            {
                if (pendingUploadPath != null || pendingUploadError != null)
                {
                    uploadPath = pendingUploadPath;
                    uploadError = pendingUploadError;
                    pendingUploadPath = null;
                    pendingUploadError = null;
                }
            }

            if (!string.IsNullOrEmpty(uploadError))
            {
                ModRuntime.SetPeeStatus("Upload failed: " + uploadError);
            }
            else if (!string.IsNullOrEmpty(uploadPath))
            {
                ApplyUploadedImage(uploadPath);
            }

            string imagePath;
            PeeStyle local = ModRuntime.ReadLocalPeeSettings(out imagePath);
            bool pathChanged = !string.Equals(imagePath, lastImagePath, StringComparison.Ordinal);
            if (reloadRequested || pathChanged || (local.Shape == PeeShape.CustomImage && myImageBytes == null && !triedDefaultImage))
            {
                bool explicitReload = reloadRequested;
                reloadRequested = false;
                lastImagePath = imagePath;
                if (explicitReload || !string.IsNullOrEmpty(imagePath) || (local.Shape == PeeShape.CustomImage && myImageBytes == null))
                {
                    triedDefaultImage = true;
                    string resolved = ResolveImagePath(imagePath);
                    if (!string.IsNullOrEmpty(resolved))
                    {
                        ApplyUploadedImage(resolved);
                        local = ModRuntime.ReadLocalPeeSettings(out imagePath);
                    }
                    else if (explicitReload)
                    {
                        ModRuntime.SetPeeStatus(string.IsNullOrEmpty(imagePath)
                            ? "No image found in PeeImages. Use Upload custom pee image..."
                            : "Image not found: " + imagePath);
                    }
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
            ModRuntime.PeeImageUploadRequested -= OnUploadRequested;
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

        private void OnUploadRequested()
        {
            string initialDir = null;
            if (!string.IsNullOrEmpty(importFolder) && Directory.Exists(importFolder) && HasAnyImage(importFolder))
            {
                initialDir = importFolder;
            }
            else
            {
                try
                {
                    initialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                }
                catch (Exception)
                {
                }

                if (string.IsNullOrEmpty(initialDir) || !Directory.Exists(initialDir))
                {
                    initialDir = importFolder;
                }
            }

            bool opened = FilePicker.OpenImage(
                initialDir,
                path =>
                {
                    lock (uploadLock)
                    {
                        pendingUploadPath = path;
                        pendingUploadError = null;
                    }
                },
                err =>
                {
                    lock (uploadLock)
                    {
                        pendingUploadError = err;
                    }
                });

            if (opened)
            {
                ModRuntime.SetPeeStatus("Opening image picker...");
            }
        }

        private void SyncNetwork()
        {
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
                    var known = new List<KeyValuePair<string, int[]>>();
                    current.ReadKnown(known);
                    for (int i = 0; i < known.Count; i++)
                    {
                        OnStateWanted(known[i].Key, known[i].Value);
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

        private static bool HasAnyImage(string directory)
        {
            try
            {
                string[] files = Directory.GetFiles(directory);
                for (int i = 0; i < files.Length; i++)
                {
                    string ext = Path.GetExtension(files[i]);
                    if (string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch (Exception)
            {
            }

            return false;
        }

        private void LoadSavedImage()
        {
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }

            try
            {
                string path = Path.Combine(folder, SavedImageFile);
                if (!File.Exists(path) || new FileInfo(path).Length > ShirtCodec.MaxBytes)
                {
                    return;
                }

                byte[] bytes = File.ReadAllBytes(path);
                ShirtCanvas canvas;
                string problem;
                if (!ShirtCodec.TryDecode(bytes, out canvas, out problem))
                {
                    log.Warning(LogCategory.Player, "Saved custom pee image '" + path + "' could not be read: " + problem + ".");
                    return;
                }

                myImageId = Fnv1a.Hash64(bytes);
                myImageBytes = bytes;
                DestroyTexture(ref myImageTexture);
                myImageTexture = CanvasToTexture(canvas);
                ModRuntime.SetPeeStatus("Custom pee image ready (" + canvas.Size + "x" + canvas.Size + ", synced to everyone).");
            }
            catch (Exception exception)
            {
                log.Warning(LogCategory.Player, "Could not read saved custom pee image: " + exception.Message);
            }
        }

        private void SaveMyImage(byte[] bytes)
        {
            if (string.IsNullOrEmpty(folder) || bytes == null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(Path.Combine(folder, SavedImageFile), bytes);
            }
            catch (Exception exception)
            {
                log.Warning(LogCategory.Player, "Could not save custom pee image: " + exception.Message);
            }
        }

        private void ApplyUploadedImage(string path)
        {
            ShirtCanvas canvas;
            string error;
            int srcWidth;
            int srcHeight;
            if (!ImportAndResizeImage(path, out canvas, out error, out srcWidth, out srcHeight))
            {
                log.Warning(LogCategory.Player, "Custom pee image could not be loaded: " + error);
                ModRuntime.SetPeeStatus("Upload failed: " + error);
                return;
            }

            byte[] bytes = ShirtCodec.Encode(canvas);
            ulong id = Fnv1a.Hash64(bytes);
            myImageId = id;
            myImageBytes = bytes;
            DestroyTexture(ref myImageTexture);
            myImageTexture = CanvasToTexture(canvas);
            SaveMyImage(bytes);
            if (share != null)
            {
                share.Keep(myImageBytes);
            }

            string label = Path.GetFileName(path) ?? string.Empty;
            lastImagePath = label;
            triedDefaultImage = true;
            reloadRequested = false;
            ModRuntime.ActivateCustomPeeImage(label);
            ModRuntime.SetPeeStatus("Uploaded '" + label + "' (" + srcWidth + "x" + srcHeight + " -> 64x64) - synced to everyone.");
            told = false;
            log.Info(LogCategory.Player, "Custom pee image '" + label + "' ready (" + srcWidth + "x" + srcHeight + " -> 64x64, " + bytes.Length + " bytes, " + id.ToString("x16", CultureInfo.InvariantCulture) + ").");
        }

        private static bool ImportAndResizeImage(string path, out ShirtCanvas canvas, out string error, out int width, out int height)
        {
            canvas = null;
            width = 0;
            height = 0;
            Texture2D picture = null;
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists)
                {
                    error = "File not found.";
                    return false;
                }

                if (file.Length > MaxUploadBytes)
                {
                    error = "'" + file.Name + "' is larger than 24 MB.";
                    return false;
                }

                picture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!picture.LoadImage(File.ReadAllBytes(path)) || picture.width < 1 || picture.height < 1)
                {
                    error = "'" + file.Name + "' could not be read as PNG/JPG.";
                    return false;
                }

                if (picture.width > MaxUploadSide || picture.height > MaxUploadSide)
                {
                    error = "'" + file.Name + "' is larger than 8192 pixels.";
                    return false;
                }

                width = picture.width;
                height = picture.height;
                Color32[] pixels = picture.GetPixels32();
                var rgba = new byte[width * height * 4];
                for (int row = 0; row < height; row++)
                {
                    int from = (height - 1 - row) * width;
                    int to = row * width * 4;
                    for (int col = 0; col < width; col++, to += 4)
                    {
                        Color32 px = pixels[from + col];
                        rgba[to] = px.r;
                        rgba[to + 1] = px.g;
                        rgba[to + 2] = px.b;
                        rgba[to + 3] = px.a;
                    }
                }

                canvas = new ShirtCanvas(PeeStyle.CustomImageSize);
                canvas.Import(ShirtCanvas.Front, rgba, width, height);
                if (canvas.IsEmpty)
                {
                    error = "'" + file.Name + "' has no visible pixels.";
                    canvas = null;
                    return false;
                }

                error = null;
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                canvas = null;
                return false;
            }
            finally
            {
                if (picture != null)
                {
                    UnityEngine.Object.Destroy(picture);
                }
            }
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
