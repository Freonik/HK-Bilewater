// Global settings (IGlobalSettings): <persistentDataPath>/BilewaterMod.GlobalSettings.json (file name = mod class name;
// a copy next to Bilewater.dll overrides it), loaded by the Modding API in the Mod base constructor (before Initialize),
// saved by the API on quit and by Core/ModMenu.cs right after a change in the in-game options page.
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
        /// <summary>Open the Bilewater map with the quick map button even when the save has no map item (PlayerData.hasMap
        /// false). Read by World/MapView.cs (see docs/CONTRACT_REQUESTS.md). Missing in old JSON files -> stays true.</summary>
        public bool MapWithoutMapItem = true;
    }
}
