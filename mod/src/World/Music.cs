// Music from the pack's PCM16 WAVs, played through HK's own AudioManager with runtime MusicCues
// (MusicCue.channelInfos / MusicChannelInfo.clip are private: set with ReflectionHelper, like Satchel).
// AudioManager.ApplyMusicCue returns early when the cue is already the current one (IL), so cues are cached per file
// and walking between Bilewater rooms does not restart the track.
using System;
using System.Collections.Generic;
using System.IO;
using Bilewater.Core;
using Bilewater.Pack;
using UnityEngine;
using ReflectionHelper = Modding.ReflectionHelper;

namespace Bilewater.World
{
    public static class WavLoader
    {
        private static readonly Dictionary<string, AudioClip> cache = new Dictionary<string, AudioClip>();
        private static readonly HashSet<string> failed = new HashSet<string>();

        /// <summary>Loads a PCM16 WAV into an AudioClip (cached). Null and a logged error on failure.</summary>
        public static AudioClip Load(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            AudioClip clip;
            if (cache.TryGetValue(path, out clip) && clip != null) return clip;
            if (failed.Contains(path)) return null;
            try
            {
                string err;
                WavData w = WavParser.Parse(File.ReadAllBytes(path), out err);
                if (w == null) { Log.Error("WAV " + path + ": " + err); failed.Add(path); return null; }
                clip = AudioClip.Create(Path.GetFileNameWithoutExtension(path), w.Frames, w.Channels, w.SampleRate, false);
                clip.SetData(w.Samples, 0);
                clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                cache[path] = clip;
                Log.Info("Loaded music " + Path.GetFileName(path) + " (" + w.Channels + " ch, " + w.SampleRate + " Hz, "
                         + (w.Frames / (float)w.SampleRate).ToString("0.0") + " s)");
                return clip;
            }
            catch (Exception e)
            {
                Log.Error("Loading WAV " + path, e);
                failed.Add(path);
                return null;
            }
        }
    }

    public static class Music
    {
        private static readonly Dictionary<string, MusicCue> cues = new Dictionary<string, MusicCue>();

        private static MusicCue CueForFile(string path)
        {
            if (path == null) return null;
            MusicCue cue;
            if (cues.TryGetValue(path, out cue) && cue != null) return cue;
            AudioClip clip = WavLoader.Load(path);
            if (clip == null) return null;
            cue = ScriptableObject.CreateInstance<MusicCue>();
            cue.name = "Bilewater " + Path.GetFileNameWithoutExtension(path);
            cue.hideFlags = HideFlags.DontUnloadUnusedAsset;
            MusicCue.MusicChannelInfo main = new MusicCue.MusicChannelInfo();
            ReflectionHelper.SetField<MusicCue.MusicChannelInfo, AudioClip>(main, "clip", clip);
            MusicCue.MusicChannelInfo[] infos = new MusicCue.MusicChannelInfo[6]; // null entries are skipped (IL null-checks)
            infos[0] = main;
            ReflectionHelper.SetField<MusicCue, MusicCue.MusicChannelInfo[]>(cue, "channelInfos", infos);
            cues[path] = cue;
            return cue;
        }

        /// <summary>Cue for a room: its own "music" entry, else the pack's "area" track. Null if none.</summary>
        public static MusicCue AreaCueFor(LevelData lvl)
        {
            LoadedPack p = BilewaterMod.Pack;
            if (p == null) return null;
            string path = null;
            if (lvl != null && !string.IsNullOrEmpty(lvl.Music)) path = p.ResolveMusic(lvl.Music, lvl.Name);
            if (path == null) path = p.ResolveMusic("area", null);
            return CueForFile(path);
        }

        private static void Apply(MusicCue cue)
        {
            GameManager gm = GameManager.instance;
            if (cue == null || gm == null || gm.AudioManager == null) return;
            gm.AudioManager.ApplyMusicCue(cue, 0f, 0f, false);
        }

        /// <summary>Area music of the current room (or the pack's area track).</summary>
        public static void PlayArea()
        {
            try
            {
                RoomBuilder.Room r = RoomBuilder.Current;
                MusicCue c = AreaCueFor(r != null ? r.Level : null);
                if (c == null) { Log.Debug("No area music in the pack."); return; }
                Apply(c);
            }
            catch (Exception e) { Log.Error("Music.PlayArea", e); }
        }

        /// <summary>Boss music (pack music key "boss"). Keeps the current music if the pack has none.</summary>
        public static void PlayBoss()
        {
            try
            {
                LoadedPack p = BilewaterMod.Pack;
                MusicCue c = p == null ? null : CueForFile(p.ResolveMusic("boss", null));
                if (c == null) { Log.Warn("No boss music in the pack."); return; }
                Apply(c);
            }
            catch (Exception e) { Log.Error("Music.PlayBoss", e); }
        }

        /// <summary>Silence (GameManager.noMusicCue).</summary>
        public static void Stop()
        {
            try
            {
                GameManager gm = GameManager.instance;
                if (gm != null) Apply(gm.noMusicCue);
            }
            catch (Exception e) { Log.Error("Music.Stop", e); }
        }
    }
}
