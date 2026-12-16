// Global settings (IGlobalSettings): <persistentDataPath>/Bilewater.GlobalSettings.json, loaded by the
// Modding API in the Mod base constructor (before Initialize) and saved on quit.
namespace Bilewater.Core
{
    public class GlobalSettings
    {
        /// <summary>Absolute level-pack folder. Empty = "&lt;folder of Bilewater.dll&gt;/pack".</summary>
        public string PackPath = "";
        /// <summary>Silksong scene the Royal Waterways door leads to. Empty = Shadow_01 (or the first scene).</summary>
        public string EntryScene = "";
        /// <summary>Gate in EntryScene that leads back to the Waterways. Empty = first gate whose target is not Shadow_*.</summary>
        public string EntryGate = "";
        /// <summary>Vanilla HK scene that gets the Bilewater door.</summary>
        public string WaterwaysScene = "Waterways_01";
        /// <summary>Door position (floor point) in WaterwaysScene. NaN = find it automatically at runtime.</summary>
        public float WaterwaysDoorX = float.NaN;
        public float WaterwaysDoorY = float.NaN;
        public float EnemyHpScale = 1f;
        public float BossHpScale = 1f;
        /// <summary>Use the Silksong sorting layer of each sprite when HK has a layer of the same name (experimental).</summary>
        public bool UseSortingLayers = false;
        public bool DebugLog = false;
        /// <summary>In-game debug overlay + room warp (see World/DebugTools.cs).</summary>
        public bool DebugTools = false;
    }
}
