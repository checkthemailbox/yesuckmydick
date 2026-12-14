using System;
using System.Globalization;
using System.IO;
using HutongGames.PlayMaker;
using SummerSync.Core.Logging;
using SummerSync.Core.Net;
using SummerSync.Core.World;
using SummerSync.Unity.Vehicles;
using UnityEngine;

namespace SummerSync.Unity.World
{
    internal sealed partial class RadioSync
    {
        private const string ChannelsName = "RadioChannels";
        private const string ChannelMachine = "Update";
        private const string SongListPath = "Radio/Folk";
        private const double FirstSearchDelay = 2.0;
        private const double SearchInterval = 3.0;
        private const float DefaultMuffle = 800f;
        private const float LowestMuffle = 100f;
        private const float OpenPitch = 22000f;
        private const float MuffleSeconds = 0.3f;
        private const string SpeakerMachine = "Settings";
        private const string SpeakerLowPass = "LowPass";

        private readonly Logger log;
        private readonly NetworkManager manager;
        private readonly Station[] stations;
        private readonly RadioLibrary library;
        private TallyReplication tallies;
        private RadioDial dial;
        private ushort car;
        private const string CustomKey = "LakeSync.CustomRadio";
        private bool customEnabled;
        private bool forced;
        private int track = -1;
        private float position;
        private AudioClip playingClip;
        private WWW loading;
        private double retryLoad;
        private readonly VehiclePresenter vehicles;
        private readonly DoorSync doors;
        private float mufflePitch = DefaultMuffle;
        private bool muffles = true;
        private float muffled;
        private bool muffledSaid;
        private Transform speaker;
        private Transform speakerVehicle;
        private FsmBool speakerLowPass;
        private bool found;
        private bool searchReported;
        private double nextSearch;
        public RadioSync(Logger log, NetworkManager manager, string settingsFolder, VehiclePresenter vehicles, DoorSync doors)
        {
            this.log = log;
            this.manager = manager;
            this.vehicles = vehicles;
            this.doors = doors;
            customEnabled = PlayerPrefs.GetInt(CustomKey, 1) != 0;
            library = new RadioLibrary(Path.GetDirectoryName(Application.dataPath) ?? ".", settingsFolder ?? ".", log);
            stations = new[]
            {
                new Station { Label = "radio station", SourceName = "Channel1", PickerPath = "RADIO/Paikallisradio", PickerMachine = "Play" },
                new Station { Label = "second radio channel", SourceName = "Folk", PickerPath = SongListPath, PickerMachine = "Kansanradio" },
            };
        }

        /// <summary>Once per frame. <paramref name="localPlayer"/> is the player's root object, or null while there is no game world.</summary>
        public void LateUpdate(double now, Transform localPlayer)
        {
            if (localPlayer == null)
            {
                if (dial != null) Release();
                return;
            }

            if (dial == null || manager.Tallies != tallies)
            {
                Release();
                tallies = manager.Tallies;
                dial = new RadioDial(library.Lengths, tallies);
                nextSearch = now + FirstSearchDelay;
            }

            if (manager.Session != null && !manager.Session.IsClockSynced) return;
            if (!found)
            {
                if (now < nextSearch) return;
                nextSearch = now + SearchInterval;
                if (!Search()) return;
            }

            Muffle(localPlayer);
            car = manager.Players == null ? (ushort)0 : manager.Players.LocalPose.Parent;
            if (car == 0) vehicles.IdOf(speakerVehicle, out car);
            int next = dial.Playing(car, BroadcastTime, customEnabled, out position, out forced);
            if (track != next)
            {
                StopTrack();
                track = next;
                if (track < 0)
                {
                    library.Dispose();
                    foreach (Station station in stations) station.SwitchOn();
                }
            }

            if (track < 0) return;
            string path = library.Get(track, now);
            if (path == null || now < retryLoad) return;
            if (playingClip == null)
            {
                if (loading == null)
                {
                    loading = new WWW("file:///" + path.Replace('\\', '/'));
                    return;
                }
                if (!loading.isDone) return;
                string error = loading.error;
                if (string.IsNullOrEmpty(error))
                {
                    playingClip = loading.GetAudioClipCompressed(false) ?? loading.GetAudioClip(false, true, AudioType.OGGVORBIS);
                }
                loading.Dispose();
                loading = null;
                if (playingClip == null)
                {
                    log.Warning(LogCategory.Fsm, "Radio cannot open " + path + ": " + error);
                    retryLoad = now + 30;
                    return;
                }
                log.Info(LogCategory.Fsm, "Radio: " + library.Title(track) + " at " + Clock(position));
            }

            if (playingClip.loadState == AudioDataLoadState.Failed)
            {
                StopTrack();
                retryLoad = now + 30;
                return;
            }
            if (playingClip.loadState == AudioDataLoadState.Loading || AudioListener.pause) return;
            foreach (Station station in stations)
            {
                AudioSource source = station.Source;
                if (source == null) continue;
                station.SwitchOff();
                if (!source.enabled || !source.gameObject.activeInHierarchy || position >= playingClip.length) continue;
                if (source.clip != playingClip || !source.isPlaying)
                {
                    station.DisableLoop();
                    source.clip = playingClip;
                    source.Play();
                    source.time = position;
                }
                else if (now >= station.NextSeek && Mathf.Abs(source.time - position) > 0.6f)
                {
                    source.time = position;
                    station.NextSeek = now + 2;
                }
            }
        }

        private double BroadcastTime
        {
            get { return manager.Session == null ? Time.realtimeSinceStartup : manager.Session.SessionTime; }
        }

        private void StopTrack()
        {
            if (loading != null) loading.Dispose();
            loading = null;
            retryLoad = 0;
            foreach (Station station in stations)
            {
                if (playingClip != null && station.Source != null && station.Source.clip == playingClip)
                {
                    station.Source.Stop();
                    station.Source.clip = null;
                }
            }
            if (playingClip != null) UnityEngine.Object.Destroy(playingClip);
            playingClip = null;
        }

        /// <summary>
        /// The "ss muffle" console command: how muffled a vehicle's radio sounds from outside with its doors shut.
        /// A number is the highest pitch that gets through, in hertz; "off" is no muffling at all; nothing says what
        /// it is set to. Returns what it did, for the console.
        /// </summary>
        public string SetMuffle(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return muffles
                    ? "Through shut doors, a vehicle's radio gets through up to " + mufflePitch.ToString("0", CultureInfo.InvariantCulture) + " Hz. Right now it is "
                      + (muffled > 0.5f ? "muffled" : "clear") + " for you."
                    : "A vehicle's radio is not muffled by its doors.";
            }

            if (string.Equals(value, "off", StringComparison.OrdinalIgnoreCase))
            {
                muffles = false;
                return "A vehicle's radio is not muffled by its doors any more. This is for this game only, until it is closed.";
            }

            float pitch;
            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out pitch) || pitch < LowestMuffle || pitch > OpenPitch)
            {
                return "A pitch in hertz from " + LowestMuffle.ToString("0", CultureInfo.InvariantCulture) + " to " + OpenPitch.ToString("0", CultureInfo.InvariantCulture)
                    + ", or off, please. Lower is more muffled: 400 is a thick wall, 800 a shut car, 2000 a thin door.";
            }

            muffles = true;
            mufflePitch = pitch;
            log.Info(LogCategory.Fsm, "Test aid: through shut doors a vehicle's radio gets through up to " + pitch.ToString("0", CultureInfo.InvariantCulture) + " Hz now.");
            return "Through shut doors, a vehicle's radio gets through up to " + pitch.ToString("0", CultureInfo.InvariantCulture) + " Hz now. This is for this game only, until it is closed.";
        }

        // Whether the radio is in a vehicle with every door shut and the local player outside it, and the filter
        // of both channels a little further towards what that sounds like.
        private void Muffle(Transform localPlayer)
        {
            Transform channels = null;
            for (int i = 0; i < stations.Length && channels == null; i++)
            {
                // Unity's null check is also true for a destroyed object.
                channels = stations[i].Source == null ? null : stations[i].Source.transform.parent;
            }

            if (channels == null)
            {
                return;
            }

            // The game hangs the radio from the speaker of whichever vehicle had its volume touched last.
            Transform hangsFrom = channels.parent;
            if (hangsFrom != speaker)
            {
                speaker = hangsFrom;
                speakerVehicle = vehicles.RootOf(hangsFrom);
                PlayMakerFSM settings = hangsFrom == null ? null : Machine(hangsFrom.gameObject, SpeakerMachine);
                speakerLowPass = settings == null ? null : settings.FsmVariables.FindFsmBool(SpeakerLowPass);
            }

            bool shut = false;
            if (muffles && speakerVehicle != null)
            {
                bool anyOpen;
                shut = doors.CountDoors(speakerVehicle, out anyOpen) > 0 && !anyOpen && !vehicles.IsInside(speakerVehicle, localPlayer.position);
            }

            float before = muffled;
            muffled = Mathf.MoveTowards(muffled, shut ? 1f : 0f, Time.deltaTime / MuffleSeconds);
            if (shut != muffledSaid && (muffled == 0f || muffled == 1f))
            {
                muffledSaid = shut;
                log.Info(
                    LogCategory.Fsm,
                    shut
                        ? "The radio is in '" + speakerVehicle.name + "', its doors are shut and the local player is outside: it sounds muffled here."
                        : "The radio sounds clear here again: a door is open, the local player is inside, or it is not in a vehicle.");
            }

            // The speaker's own setting stands when nothing is muffled: some of the game's speakers are dull as they are.
            bool dull = speakerLowPass != null && speakerLowPass.Value;
            for (int i = 0; i < stations.Length; i++)
            {
                Station station = stations[i];
                if (station.Source == null || station.Filter == null)
                {
                    continue;
                }

                float open = dull ? station.FilterPitch : OpenPitch;
                if (muffled <= 0f)
                {
                    if (before > 0f)
                    {
                        station.Filter.cutoffFrequency = station.FilterPitch;
                        station.Filter.enabled = dull;
                    }

                    continue;
                }

                // Pitch is heard in ratios: halfway is the pitch in the middle of the two by ear, not by number.
                float closed = Mathf.Min(mufflePitch, open);
                station.Filter.cutoffFrequency = open * Mathf.Pow(closed / open, muffled);
                if (!station.Filter.enabled)
                {
                    station.Filter.enabled = true;
                }
            }
        }

        /// <summary>Gives the radio back to the game: its own state machines decide what plays again.</summary>
        public void Release()
        {
            IsOpen = false;
            StopTrack();
            library.Dispose();
            if (dial != null) dial.Dispose();
            dial = null;
            tallies = null;
            track = -1;
            found = false;
            searchReported = false;
            bool any = false;
            foreach (Station station in stations) any |= station.SwitchOn();

            if (any)
            {
                log.Info(LogCategory.Fsm, "The radio is this game's own again.");
            }

            // The filters go back to what the speaker the radio hangs from is like.
            for (int i = 0; i < stations.Length; i++)
            {
                // Unity's null check is also true for a destroyed object.
                if (muffled > 0f && stations[i].Filter != null)
                {
                    stations[i].Filter.cutoffFrequency = stations[i].FilterPitch;
                    stations[i].Filter.enabled = speakerLowPass != null && speakerLowPass.Value;
                }
            }

            muffled = 0f;
            muffledSaid = false;
            speaker = null;
            speakerVehicle = null;
            speakerLowPass = null;
            foreach (Station station in stations) station.Forget();
        }

        private bool Search()
        {
            int sources = 0;
            UnityEngine.Object[] all = Resources.FindObjectsOfTypeAll(typeof(AudioSource));
            for (int i = 0; i < all.Length; i++)
            {
                var candidate = all[i] as AudioSource;
                if (candidate == null || candidate.transform.parent == null || candidate.transform.parent.name != ChannelsName)
                {
                    continue;
                }

                string name = candidate.name;
                for (int s = 0; s < stations.Length; s++)
                {
                    if (stations[s].Source == null && name == stations[s].SourceName)
                    {
                        stations[s].Source = candidate;
                        sources++;
                    }
                }
            }

            if (sources == 0)
            {
                if (!searchReported)
                {
                    searchReported = true;
                    log.Info(LogCategory.Fsm, "No '" + ChannelsName + "' with its sound sources yet: the radio is shared once it is there.");
                }

                return false;
            }

            found = true;
            for (int s = 0; s < stations.Length; s++)
            {
                Station station = stations[s];
                if (station.Source == null)
                {
                    log.Warning(LogCategory.Fsm, "The " + station.Label + " has no sound source '" + ChannelsName + "/" + station.SourceName + "' as this build expects: it is not shared.");
                    continue;
                }

                station.Filter = station.Source.GetComponent<AudioLowPassFilter>();
                station.FilterPitch = station.Filter == null ? OpenPitch : station.Filter.cutoffFrequency;
                if (station.Filter == null)
                {
                    log.Warning(LogCategory.Fsm, "The " + station.Label + " has no low-pass filter on its sound source as this build expects: it does not sound muffled through shut doors.");
                }

                station.Channel1 = Machine(station.Source.gameObject, ChannelMachine);
                GameObject picker = GameObject.Find(station.PickerPath);
                station.Picker = picker == null ? null : Machine(picker, station.PickerMachine);
                if (station.Channel1 == null || station.Picker == null)
                {
                    log.Warning(
                        LogCategory.Fsm,
                        "The " + station.Label + " was found, but not " + (station.Channel1 == null ? "its state machine '" + ChannelMachine + "'" : string.Empty)
                        + (station.Channel1 == null && station.Picker == null ? " nor " : string.Empty)
                        + (station.Picker == null ? "'" + station.PickerPath + "' :: '" + station.PickerMachine + "'" : string.Empty)
                        + " as this build expects: on a client the game may put on something of its own now and then.");
                }

                log.Info(
                    LogCategory.Fsm,
                    "The " + station.Label + ": sound source on '" + ChannelsName + "/" + station.SourceName + "', "
                    + (station.Source.clip == null ? "nothing on" : "'" + station.Source.clip.name + "' on") + (station.Source.isPlaying ? ", playing" : ", not playing") + ". "
                    + "LakeSync uses the shared station clock.");
            }
            return true;
        }

        private static PlayMakerFSM Machine(GameObject on, string name)
        {
            PlayMakerFSM[] machines = on.GetComponents<PlayMakerFSM>();
            for (int i = 0; i < machines.Length; i++)
            {
                if (machines[i].FsmName == name)
                {
                    return machines[i];
                }
            }

            return null;
        }

        // "3:05" for 185 seconds.
        private static string Clock(float seconds)
        {
            int whole = seconds < 0f ? 0 : (int)seconds;
            return (whole / 60).ToString(CultureInfo.InvariantCulture) + ":" + (whole % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        /// <summary>One channel of the radio: its sound source, and the two state machines that decide what it plays.</summary>
        private sealed class Station
        {
            // Paused, not switched off: on again with "RestartOnEnable" the folk channel's picker starts from "Check", finds
            // its song database already there and destroys its own object (2026-10-18: a guest that left a session in the
            // world lost its second channel).
            private PausedMachine channelOff;
            private PausedMachine pickerOff;
            private bool restoreLoop;
            private bool captured;
            private AudioClip original;
            private bool wasPlaying;
            private float originalTime;

            public void DisableLoop()
            {
                if (Source.loop)
                {
                    restoreLoop = true;
                    Source.loop = false;
                }
            }

            public double NextSeek { get; set; }

            public string Label { get; set; }

            public string SourceName { get; set; }

            public string PickerPath { get; set; }

            public string PickerMachine { get; set; }

            public AudioSource Source { get; set; }

            /// <summary>The low-pass filter the game has on the source, and the pitch the game had it at.</summary>
            public AudioLowPassFilter Filter { get; set; }

            public float FilterPitch { get; set; }

            /// <summary>The state machine on the source that plays one recording after another.</summary>
            public PlayMakerFSM Channel1 { get; set; }

            /// <summary>The state machine elsewhere that chooses programmes or songs.</summary>
            public PlayMakerFSM Picker { get; set; }

            /// <summary>Stops this game deciding what the channel plays. True if that changed something.</summary>
            public bool SwitchOff()
            {
                if (!captured)
                {
                    original = Source.clip;
                    wasPlaying = Source.isPlaying;
                    originalTime = wasPlaying ? Source.time : 0f;
                    captured = true;
                }

                bool changed = false;

                // Unity's null check is also true for a destroyed object.
                if (Channel1 != null && Channel1.enabled)
                {
                    channelOff = new PausedMachine(Channel1);
                    changed = true;
                }

                if (Picker != null && Picker.enabled)
                {
                    pickerOff = new PausedMachine(Picker);
                    changed = true;
                }

                return changed;
            }

            /// <summary>Gives the channel back to the game. True if that changed something.</summary>
            public bool SwitchOn()
            {
                if (restoreLoop && Source != null)
                {
                    Source.loop = true;
                }

                restoreLoop = false;
                if (captured && Source != null)
                {
                    Source.clip = original;
                    if (wasPlaying && original != null && Source.enabled && Source.gameObject.activeInHierarchy)
                    {
                        Source.Play();
                        if (originalTime < original.length) Source.time = originalTime;
                    }
                }
                original = null;
                captured = false;
                bool changed = channelOff != null || pickerOff != null;
                if (channelOff != null)
                {
                    channelOff.Resume();
                }

                if (pickerOff != null)
                {
                    pickerOff.Resume();
                }

                channelOff = null;
                pickerOff = null;
                return changed;
            }

            /// <summary>A new session, or a new game world: nothing found before counts.</summary>
            public void Forget()
            {
                Source = null;
                Filter = null;
                Channel1 = null;
                Picker = null;
                NextSeek = 0;
            }
        }
    }
}
