// Optional pack fields written by the extractor's visuals/sfx exporters (extractor/bwx/sprites.py enrich_level,
// extractor/bwx/audio.py export_actor_sounds). All are optional: older packs simply leave them null/0.
// Pure data, no UnityEngine dependency (same rules as PackModel.cs). C# 7 only.
using System.Collections.Generic;
using Newtonsoft.Json;

namespace Bilewater.Pack
{
    public static class SpriteDrawModes
    {
        public const string Simple = "simple";
        public const string Sliced = "sliced";
        public const string Tiled = "tiled";
    }

    public partial class SpriteData
    {
        /// <summary>HK-safe draw order (0 = not set, compute at run time). &lt; 0: behind the hero (more negative = further
        /// back), &gt; 0: in front of the hero and the enemies. See docs/SFX.md "Draw order".</summary>
        [JsonProperty("hkOrder")] public int HkOrder;

        /// <summary>null/"simple", "sliced" or "tiled" (Unity SpriteRenderer.drawMode).</summary>
        [JsonProperty("drawMode")] public string DrawMode;

        /// <summary>[w, h] drawn size in local units (SpriteRenderer.size) for sliced/tiled sprites.</summary>
        [JsonProperty("size")] public float[] Size;

        /// <summary>[left, bottom, right, top] 9-slice border in PNG pixels (Sprite.border order x,y,z,w).</summary>
        [JsonProperty("border")] public float[] Border;

        /// <summary>[fx, fy]: fraction of the camera motion the sprite follows (1 = locked to the camera on that axis).
        /// Depth parallax needs no field: HK's perspective camera already gives it from z.</summary>
        [JsonProperty("parallax")] public float[] Parallax;

        /// <summary>[ax, ay]: camera centre (room coordinates) at which the sprite sits at (x, y). null: the camera
        /// position when the room is entered.</summary>
        [JsonProperty("parallaxAnchor")] public float[] ParallaxAnchor;

        /// <summary>[minDx, maxDx, minDy, maxDy]: clamp of the parallax displacement, or null.</summary>
        [JsonProperty("parallaxRange")] public float[] ParallaxRange;
    }

    public partial class ActorData
    {
        /// <summary>Sound effects: key ("death", "hit", "attack", "spit", "roar", "jump", "land", "splash", "step",
        /// "alert", "idle", variants "death_2"... or a key made from the clip name) -> WAV path relative to the actor
        /// folder (e.g. "sfx/death.wav"). PCM16. See docs/SFX.md.</summary>
        [JsonProperty("sounds")] public Dictionary<string, string> Sounds;
    }
}
