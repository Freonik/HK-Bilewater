// CONTRACT FILE - shared by every part of the mod. Matches docs/SPEC.md "Level pack format".
// Pure data, no UnityEngine dependency, so it can be unit-tested under plain mono.
// C# 7 only (compiled with mono mcs): no records, no switch expressions, no target-typed new().
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Bilewater.Pack
{
    /// <summary>pack.json at the root of the level pack folder.</summary>
    public partial class PackManifest
    {
        [JsonProperty("format")] public int Format;                 // must equal PackFormat.Current
        [JsonProperty("source")] public string Source;              // free text, e.g. "Hollow Knight Silksong 6000.0.50f1"
        [JsonProperty("scenes")] public List<string> Scenes = new List<string>();   // Silksong scene names, e.g. "Shadow_01"
        [JsonProperty("music")] public Dictionary<string, string> Music = new Dictionary<string, string>(); // key ("area","boss") -> relative wav path
        [JsonProperty("generator")] public string Generator;        // "bw_extract" or "make_test_pack"
    }

    public static class PackFormat
    {
        public const int Current = 1;
    }

    /// <summary>scenes/&lt;Scene&gt;/level.json. All coordinates are WORLD units with the room normalised so that
    /// the playable bounds are [0,Width] x [0,Height].</summary>
    public partial class LevelData
    {
        [JsonProperty("name")] public string Name;                  // Silksong scene name ("Shadow_01")
        [JsonProperty("width")] public float Width;
        [JsonProperty("height")] public float Height;
        [JsonProperty("music")] public string Music;                // optional relative wav path or a manifest music key
        [JsonProperty("sprites")] public List<SpriteData> Sprites = new List<SpriteData>();
        [JsonProperty("colliders")] public List<ColliderData> Colliders = new List<ColliderData>();
        [JsonProperty("gates")] public List<GateData> Gates = new List<GateData>();
        [JsonProperty("enemies")] public List<EnemySpawn> Enemies = new List<EnemySpawn>();
        [JsonProperty("boss")] public EnemySpawn Boss;              // null when the room has no boss
    }

    public partial class SpriteData
    {
        [JsonProperty("png")] public string Png;                    // path relative to the level.json folder
        [JsonProperty("path")] public string Path;                  // original hierarchy path (debug only)
        [JsonProperty("x")] public float X;
        [JsonProperty("y")] public float Y;
        [JsonProperty("z")] public float Z;
        [JsonProperty("rot")] public float Rot;                     // degrees around Z
        [JsonProperty("sx")] public float Sx = 1f;
        [JsonProperty("sy")] public float Sy = 1f;
        [JsonProperty("ppu")] public float Ppu = 64f;               // pixels per unit of the PNG
        [JsonProperty("pivotX")] public float PivotX = 0.5f;        // 0..1 of the PNG width, 0 = left
        [JsonProperty("pivotY")] public float PivotY = 0.5f;        // 0..1 of the PNG height, 0 = bottom
        [JsonProperty("sortingLayer")] public string SortingLayer;  // informational; mod uses Z + Order
        [JsonProperty("order")] public int Order;
        [JsonProperty("color")] public float[] Color;               // RGBA 0..1, null = white
        [JsonProperty("flipX")] public bool FlipX;
        [JsonProperty("flipY")] public bool FlipY;
    }

    public static class ColliderRole
    {
        public const string Terrain = "terrain";       // solid ground/walls (layer 8)
        public const string Spikes = "spikes";         // DamageHero hazardType 2 (spikes -> hazard respawn)
        public const string MaggotWater = "maggot";    // Bilewater maggot water (custom SOUL drain mechanic)
        public const string Water = "water";           // clean water (cleanses maggots)
        public const string Damage = "damage";         // generic contact damage, hazardType 1
        public const string CameraLock = "camera";     // trigger area -> CameraLockArea using its bounding box
        public const string Other = "other";           // ignored by the mod
    }

    public partial class ColliderData
    {
        [JsonProperty("shape")] public string Shape;                // "poly" (closed) or "edge" (open polyline)
        [JsonProperty("points")] public List<float[]> Points = new List<float[]>(); // world-space [x,y]
        [JsonProperty("trigger")] public bool Trigger;
        [JsonProperty("role")] public string Role = ColliderRole.Terrain;
        [JsonProperty("damage")] public int Damage = 1;
        [JsonProperty("path")] public string Path;                  // original hierarchy path (debug only)
    }

    public partial class GateData
    {
        [JsonProperty("name")] public string Name;                  // "left1", "right2", "top1", "bot1", "door1"...
        [JsonProperty("x")] public float X;                         // centre of the trigger box
        [JsonProperty("y")] public float Y;
        [JsonProperty("w")] public float W = 1f;
        [JsonProperty("h")] public float H = 4f;
        [JsonProperty("targetScene")] public string TargetScene;    // Silksong scene name
        [JsonProperty("entryPoint")] public string EntryPoint;      // gate name in the target scene
        [JsonProperty("respawnX")] public float RespawnX;           // hazard-respawn / arrival point
        [JsonProperty("respawnY")] public float RespawnY;
        [JsonProperty("respawnFacingRight")] public bool RespawnFacingRight = true;
    }

    public partial class EnemySpawn
    {
        [JsonProperty("type")] public string Type;                  // Silksong internal enemy name, e.g. "Swamp Muckman"
        [JsonProperty("path")] public string Path;                  // hierarchy path; used as persistence id
        [JsonProperty("x")] public float X;
        [JsonProperty("y")] public float Y;
        [JsonProperty("facingRight")] public bool FacingRight;
        [JsonProperty("wave")] public int Wave = -1;                // >=0: part of a battle/gauntlet wave, -1: normal enemy
    }

    /// <summary>actors/&lt;Actor&gt;/actor.json: frames of one enemy/boss, from tk2d animations.</summary>
    public partial class ActorData
    {
        [JsonProperty("name")] public string Name;
        [JsonProperty("clips")] public Dictionary<string, ClipData> Clips = new Dictionary<string, ClipData>();
    }

    public partial class ClipData
    {
        [JsonProperty("fps")] public float Fps = 12f;
        [JsonProperty("loop")] public bool Loop = true;
        [JsonProperty("frames")] public List<FrameData> Frames = new List<FrameData>();
    }

    public partial class FrameData
    {
        [JsonProperty("png")] public string Png;                    // relative to the actor folder
        [JsonProperty("ppu")] public float Ppu = 64f;
        [JsonProperty("pivotX")] public float PivotX = 0.5f;
        [JsonProperty("pivotY")] public float PivotY = 0.5f;
    }
}
