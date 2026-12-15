using System;
using System.IO;
using System.Text;
using MSCLoader;
using SummerSync.Core;
using SummerSync.Core.Logging;
using SummerSync.Unity.Net;
using UnityEngine;

namespace SummerSync.Unity
{
    /// <summary>
    /// State that must outlive a single <see cref="Mod"/> instance.
    ///
    /// MSCLoader re-creates every mod each time the main menu loads again after a game session, and destroys
    /// all GameObjects while doing so. The assembly stays loaded, so static state is the only thing that
    /// survives. Whatever has to last for the whole process (the log file handle, the network) belongs here
    /// and not in instance fields of the mod.
    /// </summary>
    internal static class ModRuntime
    {
        private const string LogFileName = "SummerSync.log";

        // Two copies of the game on one machine share this folder; each gets its own log file.
        private const int MaxGameInstances = 4;

        public static readonly Logger Log = new Logger();

        public static readonly NetworkController Network = new NetworkController(Log);

        private static NetworkSettings networkSettings;
        private static FileLogSink logFile;
        private static string logFileProblem = "not opened yet";

        /// <summary>How many mod instances have attached in this process: 1 after a fresh start.</summary>
        public static int Generation { get; private set; }

        /// <summary>The folder MSCLoader gives the mod for its own files: the log is there. Null until the log was opened.</summary>
        public static string SettingsFolder { get; private set; }

        /// <summary>Called once by every new mod instance before it does anything else.</summary>
        public static void Attach(Mod mod)
        {
            Generation++;
            if (Generation == 1)
            {
                OpenLog(mod);
                Log.Info(
                    LogCategory.General,
                    BuildInfo.ProductName + " " + BuildInfo.InformationalVersion + Edition.Mark + " loaded (MSCLoader " + ModLoader.MSCLoader_Ver
                    + ", Unity " + Application.unityVersion + ", process " + ProcessId() + ").");
            }
            else
            {
                Log.Info(LogCategory.General, "MSCLoader reloaded its mods: mod instance #" + Generation + " attached.");
            }

            // Logged on every reload so incompatible mods can be identified by their real IDs from a user's log.
            Log.Info(LogCategory.General, "Loaded mods: " + DescribeLoadedMods());

            Network.OnAttach();
            RuntimeDriver.Ensure();
            RegisterConsoleCommand();
        }

        private static SettingsCheckBox importMusic;

        /// <summary>Whether the songs of the Radio folder are imported without the menu's button (on unless switched off).</summary>
        public static bool ImportMusic
        {
            get { return importMusic == null || importMusic.GetValue(); }
        }

        public static void UseMusicSetting(SettingsCheckBox setting)
        {
            importMusic = setting;
        }

        private static SettingsCheckBox customRadio;

        /// <summary>Whether custom songs play on the radio (on unless switched off in mod settings).</summary>
        public static bool CustomRadioSongs
        {
            get { return customRadio == null || customRadio.GetValue(); }
        }

        public static void UseCustomRadioSetting(SettingsCheckBox setting)
        {
            customRadio = setting;
        }

        private static SettingsCheckBox optimizerSetting;
        private static bool optimizerAsked;
        private static SettingsCheckBox hideShirtsSetting;
        private static bool hideShirtsAsked;

        /// <summary>
        /// Whether the player asked for the mod's optimizer: the mod's setting, off unless switched on, which the console
        /// changes too ("ss optimize on"). In a build without the setting, what the console said, until the game closes.
        /// </summary>
        public static bool OptimizerWanted
        {
            get { return optimizerSetting != null ? optimizerSetting.GetValue() : optimizerAsked; }

            set
            {
                optimizerAsked = value;
                if (optimizerSetting != null && optimizerSetting.GetValue() != value)
                {
                    optimizerSetting.SetValue(value);
                }
            }
        }

        public static void UseOptimizerSetting(SettingsCheckBox setting)
        {
            optimizerSetting = setting;
        }

        /// <summary>The players' drawn shirts are not shown on this machine (the mod's setting): the others wear their person's own.</summary>
        public static bool HideOthersShirts
        {
            get { return hideShirtsSetting != null ? hideShirtsSetting.GetValue() : hideShirtsAsked; }

            set
            {
                hideShirtsAsked = value;
                if (hideShirtsSetting != null && hideShirtsSetting.GetValue() != value)
                {
                    hideShirtsSetting.SetValue(value);
                }
            }
        }

        public static void UseHideShirtsSetting(SettingsCheckBox setting)
        {
            hideShirtsSetting = setting;
        }

        private static SettingsSlider peeLength;
        private static SettingsSlider peeThickness;
        private static SettingsColorPicker peeColor;
        private static SettingsCheckBox peeRgb;
        private static SettingsDropDownList peeShape;
        private static SettingsTextBox peeCustomImage;
        private static SettingsText peeStatus;

        /// <summary>Raised when the user presses the custom pee image reload button in mod settings.</summary>
        public static event Action PeeImageReloadRequested;

        /// <summary>Raised when the user presses the upload custom pee image button in mod settings.</summary>
        public static event Action PeeImageUploadRequested;

        public static void RequestPeeImageReload()
        {
            Action handler = PeeImageReloadRequested;
            if (handler != null)
            {
                handler();
            }
        }

        public static void RequestPeeImageUpload()
        {
            Action handler = PeeImageUploadRequested;
            if (handler != null)
            {
                handler();
            }
        }

        public static void UsePeeSettings(
            SettingsSlider length,
            SettingsSlider thickness,
            SettingsColorPicker color,
            SettingsCheckBox rgb,
            SettingsDropDownList shape,
            SettingsTextBox customImage,
            SettingsText status)
        {
            peeLength = length;
            peeThickness = thickness;
            peeColor = color;
            peeRgb = rgb;
            peeShape = shape;
            peeCustomImage = customImage;
            peeStatus = status;
        }

        public static void SetPeeStatus(string message)
        {
            if (peeStatus != null)
            {
                peeStatus.SetValue(message ?? string.Empty);
            }
        }

        public static void ActivateCustomPeeImage(string label)
        {
            if (peeShape != null)
            {
                peeShape.SetSelectedItemIndex((int)Core.Players.PeeShape.CustomImage);
            }

            if (peeCustomImage != null)
            {
                peeCustomImage.SetValue(label ?? string.Empty);
            }
        }

        public static Core.Players.PeeStyle ReadLocalPeeSettings(out string imagePath)
        {
            Core.Players.PeeStyle style = Core.Players.PeeStyle.DefaultStyle;
            if (peeLength != null)
            {
                style.Length = Core.Players.PeeStyle.ClampScale(peeLength.GetValue());
            }

            if (peeThickness != null)
            {
                style.Thickness = Core.Players.PeeStyle.ClampScale(peeThickness.GetValue());
            }

            if (peeColor != null)
            {
                try
                {
                    Color32 color = peeColor.GetValue();
                    style.R = color.r;
                    style.G = color.g;
                    style.B = color.b;
                }
                catch (Exception)
                {
                    style.R = Core.Players.PeeStyle.DefaultStyle.R;
                    style.G = Core.Players.PeeStyle.DefaultStyle.G;
                    style.B = Core.Players.PeeStyle.DefaultStyle.B;
                }
            }

            if (peeRgb != null)
            {
                style.Rainbow = peeRgb.GetValue();
            }

            if (peeShape != null)
            {
                int selected = peeShape.GetSelectedItemIndex();
                if (selected >= 0 && selected <= (int)Core.Players.PeeShape.CustomImage)
                {
                    style.Shape = (Core.Players.PeeShape)selected;
                }
            }

            imagePath = peeCustomImage == null ? string.Empty : (peeCustomImage.GetValue() ?? string.Empty).Trim();
            return style;
        }

        /// <summary>The key that opens the chat, as the player set it in the mod's keys; null before the settings exist.</summary>
        public static SettingsKeybind ChatKey { get; set; }

        /// <summary>The key that opens the bug report's window; null before the settings exist.</summary>
        public static SettingsKeybind ReportKey { get; set; }

        private static SettingsCheckBox gunsEnabled;

        /// <summary>Whether the custom animated weapons system is enabled (on unless switched off in mod settings).</summary>
        public static bool GunsEnabled
        {
            get { return gunsEnabled == null || gunsEnabled.GetValue(); }
        }

        public static void UseGunsSetting(SettingsCheckBox setting)
        {
            gunsEnabled = setting;
        }

        public static SettingsKeybind GunToggleKey { get; set; }
        public static SettingsKeybind GunReloadKey { get; set; }
        public static SettingsKeybind GunCycleKey { get; set; }

        public static event Action DestructionRepairRequested;

        public static void RequestDestructionRepair()
        {
            Action handler = DestructionRepairRequested;
            if (handler != null) handler();
        }

        private static SettingsCheckBox roamingNpcsEnabled;
        private static SettingsSliderInt roamingNpcCount;

        public static bool RoamingNpcsEnabled
        {
            get { return roamingNpcsEnabled == null || roamingNpcsEnabled.GetValue(); }
        }

        public static int RoamingNpcCount
        {
            get { return roamingNpcCount == null ? 14 : roamingNpcCount.GetValue(); }
        }

        public static void UseRoamingNpcSettings(SettingsCheckBox enabled, SettingsSliderInt count)
        {
            roamingNpcsEnabled = enabled;
            roamingNpcCount = count;
        }

        private static SettingsDropDownList maybachPaint;
        private static SettingsText maybachStatus;

        public static event Action MaybachSpawnRequested;
        public static event Action MaybachTeleportRequested;
        public static event Action MaybachDespawnRequested;
        public static event Action MaybachPaintChanged;

        public static int MaybachPaintIndex
        {
            get { return maybachPaint == null ? 0 : maybachPaint.GetSelectedItemIndex(); }
        }

        public static void UseMaybachSettings(SettingsDropDownList paint, SettingsText status)
        {
            maybachPaint = paint;
            maybachStatus = status;
        }

        public static void SetMaybachStatus(string message)
        {
            if (maybachStatus != null)
            {
                maybachStatus.SetValue(message ?? string.Empty);
            }
        }

        public static void RequestMaybachSpawn()
        {
            Action handler = MaybachSpawnRequested;
            if (handler != null) handler();
        }

        public static void RequestMaybachTeleport()
        {
            Action handler = MaybachTeleportRequested;
            if (handler != null) handler();
        }

        public static void RequestMaybachDespawn()
        {
            Action handler = MaybachDespawnRequested;
            if (handler != null) handler();
        }

        public static void NotifyMaybachPaintChanged()
        {
            Action handler = MaybachPaintChanged;
            if (handler != null) handler();
        }

        /// <summary>The log file this copy of the game writes ("SummerSync.log", or "SummerSync.2.log" for a second copy); null without one.</summary>
        public static string LogPath
        {
            get { return logFile == null ? null : logFile.Path; }
        }

        /// <summary>Whether the player asked for the owner labels over nearby objects.</summary>
        public static bool ShowObjectOwners
        {
            get { return networkSettings != null && networkSettings.ShowObjectOwners; }
        }

        /// <summary>The settings of the current mod instance, so the console can keep its sliders in step.</summary>
        public static void UseSettings(NetworkSettings settings)
        {
            networkSettings = settings;
        }

        /// <summary>
        /// One line on the state of the log file, for the overlay. The log is the only thing that travels from
        /// another player's machine, so whether it is being written has to be visible on their screen.
        /// </summary>
        public static void AppendLogStatus(StringBuilder text)
        {
            text.Append("Log: ");
            if (logFile == null)
            {
                text.Append("NO FILE (").Append(logFileProblem).Append(')');
            }
            else
            {
                text.Append(Path.GetFileName(logFile.Path)).Append(", ").Append(logFile.LinesWritten).Append(" lines");
            }

            if (Log.MinimumLevel != LogLevel.Info)
            {
                text.Append(", level ").Append(Log.MinimumLevel);
            }

            if ((Log.EnabledCategories & LogCategory.All) != LogCategory.All)
            {
                text.Append(", some categories off");
            }

            if (Log.SinkFailures > 0)
            {
                text.Append(", ").Append(Log.SinkFailures).Append(" entries NOT written (").Append(Log.LastSinkError).Append(')');
            }
        }

        public static void SetSimulator(float latencyMs, float jitterMs, float lossPercent)
        {
            if (networkSettings != null)
            {
                networkSettings.SetSimulator(latencyMs, jitterMs, lossPercent);
            }
            else
            {
                Network.SetConditions(latencyMs, jitterMs, lossPercent);
            }
        }

        private static void OpenLog(Mod mod)
        {
            Log.AddSink(new ModConsoleLogSink());

            try
            {
                SettingsFolder = ModLoader.GetModSettingsFolder(mod);
                string path = Path.Combine(SettingsFolder, LogFileName);
                FileLogSink sink = FileLogSink.OpenFirstFree(path, MaxGameInstances);
                logFile = sink;
                Log.AddSink(sink);
                Log.Info(LogCategory.General, "Log file: " + sink.Path);
                if (sink.Path != path)
                {
                    Log.Info(LogCategory.General, "Another copy of the game is already running and owns " + LogFileName + ".");
                }
            }
            catch (Exception exception)
            {
                // Whatever the cause (read-only folder, locked file, odd path), the mod must still load.
                logFileProblem = exception.Message;
                Log.Warning(LogCategory.General, "File logging is disabled: " + exception.Message);
            }
        }

        // Tells two runs of the game apart in a log, and a log apart from that of a second copy of the game.
        private static string ProcessId()
        {
            try
            {
                return System.Diagnostics.Process.GetCurrentProcess().Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return "unknown";
            }
        }

        private static void RegisterConsoleCommand()
        {
            try
            {
                ConsoleCommand.Add(new NetworkCommand());
            }
            catch (ArgumentException)
            {
                // Already registered by an earlier mod instance, and the console survived the reload.
            }
            catch (Exception exception)
            {
                Log.Warning(LogCategory.General, "Could not register the 'ss' console command: " + exception.Message);
            }
        }

        private static string DescribeLoadedMods()
        {
            var text = new StringBuilder();
            foreach (Mod mod in ModLoader.LoadedMods)
            {
                if (text.Length > 0)
                {
                    text.Append(", ");
                }

                text.Append(mod.ID).Append(' ').Append(mod.Version);
            }

            return text.ToString();
        }
    }
}
