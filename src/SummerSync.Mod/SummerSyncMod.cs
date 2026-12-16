using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using MSCLoader;
using SummerSync.Core;
using SummerSync.Core.Diagnostics;
using SummerSync.Core.Logging;
using SummerSync.Core.Players;
using SummerSync.Core.Vehicles;
using SummerSync.Core.World;
using SummerSync.Unity.Net;
using SummerSync.Unity.World;
using UnityEngine;

namespace SummerSync.Unity
{
    /// <summary>
    /// MSCLoader entry point: settings, key bindings and the debug overlay.
    ///
    /// MSCLoader creates a new instance of this class whenever the main menu loads again, so instance fields
    /// only hold what is cheap to rebuild. Process-wide state lives in <see cref="ModRuntime"/>.
    /// </summary>
    public sealed class SummerSyncMod : Mod
    {
        // The 0.2-0.5 default was Y. A saved keybind does not follow a new default by itself, so the first run of
        // this build moves exactly that unmodified binding to T; a player who later chooses Y deliberately keeps it.
        private static readonly Regex ChatKeybindObject = new Regex("\\{[^{}]*\"ID\"\\s*:\\s*\"chat\"[^{}]*\\}", RegexOptions.Singleline);
        private static readonly Regex ChatKeybindKey = new Regex("(\"Key\"\\s*:\\s*)" + (int)KeyCode.Y + "\\b", RegexOptions.Singleline);
        private static readonly Regex ChatKeybindModifier = new Regex("\"Modifier\"\\s*:\\s*0\\b", RegexOptions.Singleline);
        private static string chatKeyMigrationNote;
        private static LogLevel chatKeyMigrationNoteLevel;

        private readonly LogSettings logSettings = new LogSettings();
        private readonly NetworkSettings networkSettings = new NetworkSettings();
        private readonly StringBuilder overlayText = new StringBuilder();
        private readonly FrameRateCounter frameRate = new FrameRateCounter();
        private readonly DebugOverlay overlay = new DebugOverlay();
        private SettingsDropDownList language;
        private SettingsCheckBox showOverlay;
        private SettingsCheckBox importMusic;
        private SettingsCheckBox customRadio;
        private SettingsCheckBox openConsole;
        private SettingsSlider peeLength;
        private SettingsSlider peeThickness;
        private SettingsColorPicker peeColor;
        private SettingsCheckBox peeRgb;
        private SettingsDropDownList peeShape;
        private SettingsTextBox peeCustomImage;
        private SettingsText peeStatus;
        private SettingsCheckBox gunsEnabled;
        private SettingsCheckBox roamingNpcsEnabled;
        private SettingsSliderInt roamingNpcCount;
        private SettingsDropDownList maybachPaint;
        private SettingsText maybachStatus;
        private SettingsKeybind toggleOverlay;
        private bool started;

        public override string ID => "SummerSync";

        public override string Name => BuildInfo.ProductName;

        public override string Author => "Julian";

        public override string Version => BuildInfo.Version;

        public override string Description => "Multiplayer for My Summer Car (beta).";

        public override Game SupportedGames => Game.MySummerCar;

        private static Logger Log => ModRuntime.Log;

        public override void ModSetup()
        {
            // MSCLoader only allows SetupFunction calls here; real initialisation happens in EnsureStarted.
            SetupFunction(Setup.ModSettings, CreateSettings);
            SetupFunction(Setup.ModSettingsLoaded, ApplySettings);

            // Registering OnMenuLoad is also what makes MSCLoader run Update and OnGUI in the main menu,
            // which the lobby screens of later phases depend on.
            SetupFunction(Setup.OnMenuLoad, OnMenuLoad);
            SetupFunction(Setup.OnLoad, OnGameLoaded);
            SetupFunction(Setup.Update, OnUpdate);
            SetupFunction(Setup.OnGUI, OnGui);
        }

        // The settings MSCLoader shows. The public edition shows the players' own; the developers' one also the network
        // test, the simulator and the log (Edition).
        private void CreateSettings()
        {
            language = Settings.AddDropDownList("language", "Language / Idioma", Texts.Languages, 0, ApplySettings, true);
            showOverlay = Settings.AddCheckBox("showOverlay", Edition.Developer ? "Show debug overlay" : "Show connection info (F8)", Edition.Developer, null, true);
            importMusic = Settings.AddCheckBox("importMusic", "Import the songs of the game's Radio folder when the game opens", true, null, true);
            ModRuntime.UseMusicSetting(importMusic);
            customRadio = Settings.AddCheckBox("customRadio", "Play custom songs on the radio", true, null, true);
            ModRuntime.UseCustomRadioSetting(customRadio);
            openConsole = Settings.AddCheckBox("openConsole", "Open MSCLoader's console on the mod's warnings and errors", false, ApplySettings, true);

            // The mod's own optimizer: off unless asked for. The label is made once, so it carries both languages.
            ModRuntime.UseOptimizerSetting(Settings.AddCheckBox(
                "optimizer",
                "Optimizer: what is far from every player sleeps (not with MOP) / Optimizador: lo que está lejos de todos duerme (no con MOP)",
                false,
                null,
                true));
            ModRuntime.UseHideShirtsSetting(Settings.AddCheckBox(
                "hideOthersShirts",
                "Do not show the other players' drawn shirts / No mostrar las remeras dibujadas de los demás",
                false,
                null,
                true));
            Settings.AddHeader("Pee customization", false, true);
            peeLength = Settings.AddSlider("peeLength", "Pee length (x)", PeeStyle.MinScale, PeeStyle.MaxScale, 1f, null, 2, true);
            peeThickness = Settings.AddSlider("peeThickness", "Pee thickness (x)", PeeStyle.MinScale, PeeStyle.MaxScale, 1f, null, 2, true);
            peeColor = Settings.AddColorPickerRGB("peeColor", "Pee color", new Color32(217, 8, 8, 255), null, true);
            peeRgb = Settings.AddCheckBox("peeRgb", "RGB rainbow pee", false, null, true);
            peeShape = Settings.AddDropDownList("peeShape", "Pee shape", PeeStyle.ShapeNames, 0, null, true);
            Settings.AddButton("Upload custom pee image...", ModRuntime.RequestPeeImageUpload, true);
            peeStatus = Settings.AddText("Upload any PNG or JPG (auto-resized to 64x64 and synced to all players).", true);
            peeCustomImage = Settings.AddTextBox("peeCustomImage", "Custom pee image (optional path or PeeImages file)", string.Empty, "Leave blank or use Upload button above", true);
            Settings.AddButton("Apply / reload from path", ModRuntime.RequestPeeImageReload, true);
            ModRuntime.UsePeeSettings(peeLength, peeThickness, peeColor, peeRgb, peeShape, peeCustomImage, peeStatus);

            Settings.AddHeader("Weapons (Guns & RPG Destruction)", false, true);
            gunsEnabled = Settings.AddCheckBox("gunsEnabled", "Enable animated guns & vape (Pistol, SMG, Shotgun, RK-62, RPG-7, Vape)", true, null, true);
            ModRuntime.UseGunsSetting(gunsEnabled);
            Settings.AddButton("Repair / restore RPG destruction & bullet holes", ModRuntime.RequestDestructionRepair, true);
            Settings.AddText("Equip/holster: G | Cycle: Tab/Scroll | Slots: 5-9, 0:Vape | Fire/Hit: LMB | ADS: RMB | Reload/Pod: R.", true);

            Settings.AddHeader("Host settings", false, true);
            SessionEvents.Bind(Settings.AddText("Only the host can change these rules.", true));
            Settings.AddButton("Toggle mafia drive-bys", () => SessionEvents.Toggle(SessionRules.Mafia), true);
            Settings.AddButton("Test mafia drive-by", SessionEvents.TestMafia, true);
            Settings.AddButton("Toggle shop and pub robberies", () => SessionEvents.Toggle(SessionRules.Robberies), true);
            Settings.AddButton("Toggle extra pedestrians", () => SessionEvents.Toggle(SessionRules.Roamers), true);
            Settings.AddButton("Toggle run-over deaths", () => SessionEvents.Toggle(SessionRules.RunOvers), true);

            Settings.AddHeader("Roaming MSC NPCs", false, true);
            roamingNpcsEnabled = Settings.AddCheckBox("roamingNpcsEnabled", "Spawn extra roaming native MSC NPCs across the map (shootable)", true, null, true);
            roamingNpcCount = Settings.AddSlider("roamingNpcCount", "Roaming NPCs spread across map (1 per zone)", 1, 16, 14, null, null, true);
            ModRuntime.UseRoamingNpcSettings(roamingNpcsEnabled, roamingNpcCount);

            Settings.AddHeader("Custom Cars (Maybach S680 V12)", false, true);
            maybachPaint = Settings.AddDropDownList("maybachPaint", "Maybach two-tone finish", MaybachWire.PaintNames, 0, ModRuntime.NotifyMaybachPaintChanged, true);
            Settings.AddButton("Spawn Maybach near player", ModRuntime.RequestMaybachSpawn, true);
            Settings.AddButton("Teleport Maybach to me", ModRuntime.RequestMaybachTeleport, true);
            Settings.AddButton("Despawn Maybach", ModRuntime.RequestMaybachDespawn, true);
            maybachStatus = Settings.AddText("1350 HP AWD twin-turbo V12 luxury sedan. Syncs to all players in multiplayer.", true);
            ModRuntime.UseMaybachSettings(maybachPaint, maybachStatus);

            toggleOverlay = Keybind.Add("toggleOverlay", Edition.Developer ? "Toggle debug overlay" : "Toggle connection info", KeyCode.F8);
            MigrateSavedChatKeybind();
            ModRuntime.ChatKey = Keybind.Add("chat", "Chat: write a line (Enter sends, Esc closes)", Players.ChatBox.DefaultKey);
            ModRuntime.ReportKey = Keybind.Add("report", "Report a bug (also in the Esc menu)", Reports.ReportWindow.DefaultKey);
            ModRuntime.GunToggleKey = Keybind.Add("gunToggle", "Guns: equip / holster weapon", KeyCode.G);
            ModRuntime.GunReloadKey = Keybind.Add("gunReload", "Guns: reload weapon (infinite reserve)", KeyCode.R);
            ModRuntime.GunCycleKey = Keybind.Add("gunCycle", "Guns: cycle next weapon", KeyCode.Tab);
            networkSettings.Create(Edition.Developer);
            if (Edition.Developer)
            {
                logSettings.Create(ApplySettings);
            }

            ModRuntime.UseSettings(networkSettings);
        }

        // MSCLoader loads saved keybinds after this callback, so the file is the one place where the old default can
        // still be told apart from the new one. The marker keeps a later, deliberate choice of Y from being moved again.
        private void MigrateSavedChatKeybind()
        {
            const string MarkerName = "chat-key-t-migrated.txt";
            try
            {
                string folder = ModLoader.GetModSettingsFolder(this);
                Directory.CreateDirectory(folder);
                string marker = Path.Combine(folder, MarkerName);
                if (File.Exists(marker))
                {
                    return;
                }

                bool migrated = false;
                string path = Path.Combine(folder, "keybinds.json");
                if (File.Exists(path))
                {
                    string text = File.ReadAllText(path);
                    string updated = ChatKeybindObject.Replace(text, match =>
                    {
                        string value = match.Value;
                        return ChatKeybindModifier.IsMatch(value)
                            ? ChatKeybindKey.Replace(value, "${1}" + (int)Players.ChatBox.DefaultKey, 1)
                            : value;
                    });
                    if (updated != text)
                    {
                        File.WriteAllText(path, updated);
                        migrated = true;
                    }
                }

                File.WriteAllText(marker, "LakeSync 0.6 moved the original chat keybind default from Y to T.\n");
                if (migrated)
                {
                    chatKeyMigrationNoteLevel = LogLevel.Info;
                    chatKeyMigrationNote = "Chat: the saved default keybind was moved from Y to T. It can still be changed in the mod's keys.";
                }
            }
            catch (Exception exception)
            {
                chatKeyMigrationNoteLevel = LogLevel.Warning;
                chatKeyMigrationNote = "Chat: the saved keybind could not be moved from Y to T (" + exception.Message + "). Change it once in the mod's keys.";
            }
        }

        private void ApplySettings()
        {
            if (language != null)
            {
                Texts.Spanish = language.GetSelectedItemIndex() == 1;
            }

            ModConsoleLogSink.OpensConsole = openConsole != null && openConsole.GetValue();

            logSettings.ApplyTo(Log);
            networkSettings.Apply();
        }

        private void OnMenuLoad()
        {
            EnsureStarted();
            Log.Info(LogCategory.General, "Main menu loaded (Unity level '" + Application.loadedLevelName + "').");
        }

        private void OnGameLoaded()
        {
            EnsureStarted();
            Log.Info(LogCategory.General, "Game scene loaded (Unity level '" + Application.loadedLevelName + "').");
        }

        private void OnUpdate()
        {
            EnsureStarted();

            if (toggleOverlay != null && showOverlay != null && toggleOverlay.GetKeybindDown())
            {
                showOverlay.SetValue(!showOverlay.GetValue());
            }

            FrameProbe.Enter();
            if (frameRate.Tick(Time.unscaledDeltaTime))
            {
                overlay.SetText(BuildOverlayText());
            }

            FrameProbe.Leave(FrameProbe.Phase.Overlay);
        }

        private void OnGui()
        {
            EnsureStarted();

            if (showOverlay == null || showOverlay.GetValue())
            {
                FrameProbe.Enter();
                overlay.Draw();
                FrameProbe.Leave(FrameProbe.Phase.Overlay);
            }
        }

        /// <summary>
        /// One-time initialisation of this instance. MSCLoader does not document the order of its callbacks,
        /// so every callback calls this first instead of relying on one of them running before the others.
        /// </summary>
        private void EnsureStarted()
        {
            if (started)
            {
                return;
            }

            started = true;
            ModRuntime.Attach(this);
            ApplySettings();
            if (chatKeyMigrationNote != null)
            {
                Log.Log(chatKeyMigrationNoteLevel, LogCategory.General, chatKeyMigrationNote);
                chatKeyMigrationNote = null;
            }

            Ui.UiFonts.PrepareSystem();
            overlay.SetText(BuildOverlayText());
        }

        private string BuildOverlayText()
        {
            overlayText.Length = 0;
            overlayText.Append(BuildInfo.ProductName).Append(' ').Append(BuildInfo.InformationalVersion).Append(Edition.Mark)
                .Append(" | MSCLoader ").Append(ModLoader.MSCLoader_Ver).Append(" | Unity ").Append(Application.unityVersion).Append('\n')
                .Append("Scene: ").Append(Application.loadedLevelName).Append(" | ").Append(Mathf.RoundToInt(frameRate.FramesPerSecond)).Append(" fps")
                .Append(" | game ").Append(ModRuntime.Network.Manager.GameVersion).Append('\n');
            ModRuntime.Network.AppendStatus(overlayText);
            overlayText.Append('\n');
            World.HostWorld.AppendStatus(overlayText);
            overlayText.Append('\n');
            ModRuntime.AppendLogStatus(overlayText);
            return overlayText.ToString();
        }
    }
}
