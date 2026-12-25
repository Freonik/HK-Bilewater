// Optional pack field "traps" written by extractor/bwx/traps.py (and make_test_pack.py). Owned by the traps agent.
// Pure data, no UnityEngine dependency (same rules as PackModel.cs). C# 7 only. See docs/TRAPS.md.
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Bilewater.Pack
{
    /// <summary>Trap type names used in level.json ("type"). Unknown types are logged and skipped by the mod.</summary>
    public static class TrapTypes
    {
        public const string Tripwire = "tripwire";          // Swamp Trap Wire
        public const string StakeShooter = "stake_shooter"; // Swamp Stake Shooter (3 stakes)
        public const string SpikeBall = "spike_ball";       // stake_trap_swing(_repeater)
        public const string CrumblePlat = "crumble_plat";   // moss_crumble_plat
        public const string FakeBench = "fake_bench";       // Fake Bench Collapser (Shadow_15)
        public const string BreakableWall = "breakable_wall"; // Breakable* / "Breakable Wall" with solid colliders
    }

    public partial class LevelData
    {
        /// <summary>Scripted traps of the room (empty for packs without traps).</summary>
        [JsonProperty("traps")] public List<TrapData> Traps = new List<TrapData>();
    }

    public partial class TrapData
    {
        [JsonProperty("type")] public string Type;                  // TrapTypes.*
        [JsonProperty("path")] public string Path;                  // hierarchy path of the trap root (id, link target)
        [JsonProperty("x")] public float X;                         // room coordinates of the trap root
        [JsonProperty("y")] public float Y;
        [JsonProperty("rot")] public float Rot;                     // degrees around Z of the trap root
        /// <summary>Numeric parameters, all optional (see docs/TRAPS.md). Positions are room coordinates.</summary>
        [JsonProperty("params")] public Dictionary<string, float> Params = new Dictionary<string, float>();
        /// <summary>Tripwires: paths of the traps they fire. A link matches a trap whose path equals it or starts
        /// with it + "/" (a "Swamp Stake Shooter Folder" fires every shooter inside it).</summary>
        [JsonProperty("links")] public List<string> Links = new List<string>();
        /// <summary>breakable_wall: its blocking colliders (room coordinates, same format as level colliders). The
        /// level's own copies of them have role "other", so only the trap builds them.</summary>
        [JsonProperty("solid")] public List<ColliderData> Solid = new List<ColliderData>();
        /// <summary>breakable_wall: hierarchy paths whose sprites are the wall's art (its own path first).</summary>
        [JsonProperty("sprite_paths")] public List<string> SpritePaths = new List<string>();
        /// <summary>breakable_wall: paths of Remasker/"Masks" objects inside the wall (informational, best effort).</summary>
        [JsonProperty("mask_paths")] public List<string> MaskPaths = new List<string>();

        public float P(string key, float fallback)
        {
            float v;
            if (Params != null && key != null && Params.TryGetValue(key, out v) && !float.IsNaN(v) && !float.IsInfinity(v)) return v;
            return fallback;
        }

        public bool Has(string key)
        {
            float v;
            return Params != null && key != null && Params.TryGetValue(key, out v) && !float.IsNaN(v) && !float.IsInfinity(v);
        }
    }
}
