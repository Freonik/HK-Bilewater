// Enemy/boss sound effects from the level pack: actors/<Actor>/actor.json "sounds" {key: "sfx/<key>.wav"}.
// Lazy: an actor's sound table is read on its first Play, each WAV on its first use. Pooled AudioSources routed to HK's
// "Actors" mixer group (so HK's Sound volume setting and pause snapshot apply), falling back to
// GameManager.gameSettings master/sound volume when the group cannot be found. Keys and integration: docs/SFX.md.
// Self-contained in Actors/ (no World/ or Core/ dependency) so the enemy/boss folders compile with Pack+Actors only.
// C# 7 only.
using System;
using System.Collections.Generic;
using System.IO;
using Bilewater.Pack;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Audio;

namespace Bilewater.Actors
{
    public static class Sfx
    {
        /// <summary>Global switch (e.g. for a settings toggle).</summary>
        public static bool Enabled = true;
        /// <summary>Global multiplier on top of HK's own volume.</summary>
        public static float Volume = 1f;
        public const int PoolSize = 16;

        private class ActorSounds
        {
            public string Dir;
            public Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private static readonly Dictionary<string, ActorSounds> actors = new Dictionary<string, ActorSounds>();
        private static readonly Dictionary<string, AudioClip> clips = new Dictionary<string, AudioClip>();
        private static readonly HashSet<string> warned = new HashSet<string>();
        private static readonly List<string> scratch = new List<string>();
        private static AudioSource[] pool;
        private static float[] started;
        private static GameObject poolGo;
        private static AudioMixerGroup actorsGroup;
        private static bool groupSearched;
        private static readonly System.Random rng = new System.Random();

        /// <summary>Plays sound <paramref name="key"/> of actor <paramref name="actorName"/> (the Silksong actor name,
        /// e.g. "Swamp Muckman") at a world position. Variants "key", "key_2", "key_3"... are picked at random.
        /// Returns the AudioSource used, or null when the pack has no such sound (silently: sounds are optional).</summary>
        public static AudioSource Play(string actorName, string key, Vector3 pos, float volume = 1f)
        {
            return PlayPitched(actorName, key, pos, volume, 1f, 1f);
        }

        /// <summary>Like Play with a random pitch in [pitchMin, pitchMax] (HK-style variation, e.g. 0.9..1.1).</summary>
        public static AudioSource PlayPitched(string actorName, string key, Vector3 pos, float volume, float pitchMin, float pitchMax)
        {
            if (!Enabled || string.IsNullOrEmpty(actorName) || string.IsNullOrEmpty(key)) return null;
            try
            {
                AudioClip clip = Resolve(actorName, key);
                if (clip == null) return null;
                AudioSource src = Next();
                if (src == null) return null;
                src.transform.position = pos;
                src.clip = clip;
                src.pitch = pitchMax > pitchMin ? pitchMin + (float)rng.NextDouble() * (pitchMax - pitchMin) : Mathf.Max(0.01f, pitchMin);
                src.volume = Mathf.Clamp01(volume * Volume * ExtraVolume());
                src.Play();
                return src;
            }
            catch (Exception e)
            {
                WarnOnce("play:" + actorName, "[Bilewater] Sfx " + actorName + "/" + key + " failed: " + e.Message);
                return null;
            }
        }

        /// <summary>Plays the first of <paramref name="keys"/> the actor has (e.g. "spit", "attack").</summary>
        public static AudioSource PlayAny(string actorName, Vector3 pos, float volume, params string[] keys)
        {
            if (keys == null) return null;
            foreach (string k in keys)
                if (Has(actorName, k)) return Play(actorName, k, pos, volume);
            return null;
        }

        /// <summary>True when the pack has at least one variant of the sound.</summary>
        public static bool Has(string actorName, string key)
        {
            if (string.IsNullOrEmpty(actorName) || string.IsNullOrEmpty(key)) return false;
            ActorSounds a = Table(actorName);
            return a != null && Variants(a, key).Count > 0;
        }

        /// <summary>Stops every pooled sound (e.g. on boss death / scene change).</summary>
        public static void StopAll()
        {
            if (pool == null) return;
            foreach (AudioSource s in pool)
                if (s != null) s.Stop();
        }

        /// <summary>Drops loaded tables and clips (e.g. after the pack path changed).</summary>
        public static void ClearCache()
        {
            StopAll();
            foreach (AudioClip c in clips.Values)
                if (c != null) UnityEngine.Object.Destroy(c);
            clips.Clear();
            actors.Clear();
        }

        // ------------------------------------------------------------------------------------------ loading
        private static ActorSounds Table(string actorName)
        {
            ActorSounds a;
            if (actors.TryGetValue(actorName, out a)) return a;
            a = null;
            try
            {
                string root = ActorLibrary.PackRoot;
                // actor folder: pack-relative, never outside the pack (PackPaths, same rule as the validator)
                string dir = string.IsNullOrEmpty(root) ? null : PackPaths.Resolve(root, Path.Combine(root, "actors"), actorName);
                if (dir != null)
                {
                    string json = Path.Combine(dir, "actor.json");
                    if (File.Exists(json))
                    {
                        ActorData d = JsonConvert.DeserializeObject<ActorData>(File.ReadAllText(json));
                        if (d != null && d.Sounds != null && d.Sounds.Count > 0)
                        {
                            a = new ActorSounds { Dir = dir };
                            foreach (KeyValuePair<string, string> kv in d.Sounds)
                            {
                                if (string.IsNullOrEmpty(kv.Key) || string.IsNullOrEmpty(kv.Value)) continue;
                                // per-entry path check: an unsafe sound path drops that sound only
                                string f = PackPaths.Resolve(root, dir, kv.Value);
                                if (f == null) { WarnOnce("path:" + actorName + "/" + kv.Key, "[Bilewater] Sound " + actorName + "/" + kv.Key + ": unsafe path '" + kv.Value + "' skipped."); continue; }
                                a.Files[kv.Key] = f;
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                WarnOnce("table:" + actorName, "[Bilewater] Sound table of " + actorName + " unreadable: " + e.Message);
                a = null;
            }
            actors[actorName] = a; // null cached too: no retry per call
            return a;
        }

        /// <summary>Keys of the variants of <paramref name="key"/>: the key itself and key_N (N = digits).</summary>
        private static List<string> Variants(ActorSounds a, string key)
        {
            scratch.Clear();
            foreach (string k in a.Files.Keys)
            {
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) { scratch.Add(k); continue; }
                if (k.Length > key.Length + 1 && k[key.Length] == '_'
                    && string.Compare(k, 0, key, 0, key.Length, StringComparison.OrdinalIgnoreCase) == 0) // no per-call concat
                {
                    bool digits = true;
                    for (int i = key.Length + 1; i < k.Length; i++) if (!char.IsDigit(k[i])) { digits = false; break; }
                    if (digits) scratch.Add(k);
                }
            }
            return scratch;
        }

        private static AudioClip Resolve(string actorName, string key)
        {
            ActorSounds a = Table(actorName);
            if (a == null) return null;
            List<string> v = Variants(a, key);
            if (v.Count == 0) return null;
            string pick = v[v.Count == 1 ? 0 : rng.Next(v.Count)];
            return Load(a.Files[pick]);   // already resolved (and checked) by Table()
        }

        private static AudioClip Load(string file)
        {
            AudioClip c;
            if (clips.TryGetValue(file, out c)) return c;
            c = null;
            if (File.Exists(file))
            {
                string err;
                float[] samples;
                int channels, rate;
                if (ParsePcm16(File.ReadAllBytes(file), out samples, out channels, out rate, out err))
                {
                    c = AudioClip.Create(Path.GetFileNameWithoutExtension(file), samples.Length / channels, channels, rate, false);
                    c.SetData(samples, 0);
                }
                else WarnOnce("wav:" + file, "[Bilewater] Sound " + file + ": " + err);
            }
            else WarnOnce("wav:" + file, "[Bilewater] Missing sound " + file);
            clips[file] = c;
            return c;
        }

        /// <summary>RIFF/WAVE PCM16 (also WAVE_FORMAT_EXTENSIBLE with PCM) -> interleaved floats. Same rules as
        /// World/WavParser.cs (kept separate so Actors/ does not depend on World/). Never throws.</summary>
        public static bool ParsePcm16(byte[] b, out float[] samples, out int channels, out int rate, out string error)
        {
            samples = null; channels = 0; rate = 0; error = null;
            try
            {
                if (b == null || b.Length < 12 || !Tag(b, 0, "RIFF") || !Tag(b, 8, "WAVE")) { error = "not a RIFF/WAVE file"; return false; }
                int pos = 12, bits = 0, format = 0, dataOff = -1, dataLen = 0;
                bool haveFmt = false;
                while (pos + 8 <= b.Length)
                {
                    long size = (uint)I32(b, pos + 4);   // unsigned: sizes >= 2^31 are legal (streamed WAVs)
                    int body = pos + 8;
                    if (Tag(b, pos, "fmt "))
                    {
                        if (size < 16 || body + 16 > b.Length) { error = "fmt chunk too short"; return false; }
                        format = U16(b, body);
                        channels = U16(b, body + 2);
                        rate = I32(b, body + 4);
                        bits = U16(b, body + 14);
                        if (format == 0xFFFE)
                        {
                            if (size < 40 || body + 26 > b.Length) { error = "extensible fmt chunk too short"; return false; }
                            format = U16(b, body + 24);
                        }
                        haveFmt = true;
                    }
                    else if (Tag(b, pos, "data"))
                    {
                        dataOff = body;
                        dataLen = (int)Math.Min(size, (long)b.Length - body);
                        break;
                    }
                    long next = body + size + (size & 1);
                    if (next > b.Length) break;
                    pos = (int)next;
                }
                if (!haveFmt) { error = "no fmt chunk"; return false; }
                if (dataOff < 0) { error = "no data chunk"; return false; }
                if (format != 1) { error = "not PCM (format " + format + ")"; return false; }
                if (bits != 16) { error = "only 16-bit PCM is supported (got " + bits + " bit)"; return false; }
                if (channels < 1 || channels > 8) { error = "bad channel count " + channels; return false; }
                if (rate < 1000 || rate > 384000) { error = "bad sample rate " + rate; return false; }
                int frames = dataLen / (2 * channels);
                if (frames <= 0) { error = "no samples"; return false; }
                float[] s = new float[frames * channels];
                int p = dataOff;
                for (int i = 0; i < s.Length; i++, p += 2)
                    s[i] = (short)(b[p] | (b[p + 1] << 8)) / 32768f;
                samples = s;
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }

        private static int U16(byte[] b, int o) { return b[o] | (b[o + 1] << 8); }
        private static int I32(byte[] b, int o) { return b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24); }
        private static bool Tag(byte[] b, int o, string t)
        {
            return o + 4 <= b.Length && b[o] == t[0] && b[o + 1] == t[1] && b[o + 2] == t[2] && b[o + 3] == t[3];
        }

        // ------------------------------------------------------------------------------------------ playback
        private static AudioSource Next()
        {
            EnsurePool();
            if (pool == null) return null;
            int best = -1;
            float oldest = float.MaxValue;
            for (int i = 0; i < pool.Length; i++)
            {
                AudioSource s = pool[i];
                if (s == null) { s = pool[i] = MakeSource(i); started[i] = 0f; }
                if (!s.isPlaying) { best = i; break; }
                if (started[i] < oldest) { oldest = started[i]; best = i; }
            }
            if (best < 0) return null;
            pool[best].Stop();
            started[best] = Time.unscaledTime;
            return pool[best];
        }

        private static void EnsurePool()
        {
            if (pool != null && poolGo != null) return;
            poolGo = new GameObject("Bilewater Sfx");
            UnityEngine.Object.DontDestroyOnLoad(poolGo);
            pool = new AudioSource[PoolSize];
            started = new float[PoolSize];
            for (int i = 0; i < PoolSize; i++) pool[i] = MakeSource(i);
        }

        private static AudioSource MakeSource(int i)
        {
            GameObject go = new GameObject("Sfx " + i);
            go.transform.SetParent(poolGo.transform, false);
            AudioSource s = go.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.loop = false;
            // same 3D setup as ItemChanger's SoundManager: full volume on screen (camera ~38 units away),
            // fading out for sources far off screen
            s.spatialBlend = 1f;
            s.rolloffMode = AudioRolloffMode.Linear;
            s.minDistance = 39f;
            s.maxDistance = 50f;
            s.dopplerLevel = 0f;
            AudioMixerGroup group = ActorsGroup();
            if (group != null) s.outputAudioMixerGroup = group;
            return s;
        }

        /// <summary>HK's "Actors" mixer group (enemy sounds): HK's Sound volume and the pause snapshot apply to it.</summary>
        private static AudioMixerGroup ActorsGroup()
        {
            if (actorsGroup != null || groupSearched) return actorsGroup;
            groupSearched = true;
            try
            {
                // Exact name first (ItemChanger's lookup); a group that only starts with "Actors" is a fallback, so the
                // result does not depend on the (unspecified) order FindObjectsOfTypeAll returns the groups in.
                AudioMixerGroup prefix = null;
                foreach (AudioMixerGroup g in Resources.FindObjectsOfTypeAll<AudioMixerGroup>())
                {
                    if (g == null) continue;
                    if (g.name == "Actors") { actorsGroup = g; break; }
                    if (prefix == null && g.name.StartsWith("Actors", StringComparison.Ordinal)) prefix = g;
                }
                if (actorsGroup == null) actorsGroup = prefix;
            }
            catch (Exception) { }
            if (actorsGroup == null)
                Modding.Logger.LogWarn("[Bilewater] Sfx: HK 'Actors' mixer group not found, using the game settings volume.");
            return actorsGroup;
        }

        /// <summary>1 when routed through HK's mixer (it applies the volume settings itself), else master*sound/100.</summary>
        private static float ExtraVolume()
        {
            if (ActorsGroup() != null) return 1f;
            try
            {
                GameManager gm = GameManager.instance;
                if (gm != null && gm.gameSettings != null)
                    return Mathf.Clamp01(gm.gameSettings.masterVolume / 10f) * Mathf.Clamp01(gm.gameSettings.soundVolume / 10f);
            }
            catch (Exception) { }
            return 1f;
        }

        private static void WarnOnce(string key, string msg)
        {
            if (warned.Add(key)) Modding.Logger.LogWarn(msg);
        }
    }
}
