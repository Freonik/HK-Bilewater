// In-game debug tools for testing a real pack: collider/gate/enemy overlay (F6), room warp menu (F7), diagnostics
// report (F8) and hero invincibility inside Bilewater rooms (F9). Documented in docs/DEBUG.md.
//
// Everything is gated by GlobalSettings.DebugTools (Bilewater.GlobalSettings.json), read every frame so it can be
// switched live. While it is false only DiagWatcher.Update runs (one bool read per frame): the host behaviour with the
// key handling and OnGUI is disabled, no camera callback and no ModHooks handler is subscribed.
//
// Keys: HK's default keyboard bindings (InputHandler.MapDefaultKeyboardLayout, IL) are Z X C A S D F I Tab and the
// arrow keys; the non-mappable UI bindings are Return (menuSubmit) and Escape (menuCancel/pause). No F key is used by
// HK; the Modding API console uses F10 (InGameConsoleSettings.ToggleHotkey). So F6-F9 are free.
// The warp menu also uses PageUp/PageDown/Return while it is open (Return is only a menu key in HK).
using Bilewater.Core;
using Bilewater.World.Diag;
using UnityEngine;

namespace Bilewater.World
{
    public static class DebugTools
    {
        public const KeyCode OverlayKey = KeyCode.F6;
        public const KeyCode WarpKey = KeyCode.F7;
        public const KeyCode ReportKey = KeyCode.F8;
        public const KeyCode InvincibleKey = KeyCode.F9;
        // Only while the warp menu is open.
        public const KeyCode WarpPrevKey = KeyCode.PageUp;
        public const KeyCode WarpNextKey = KeyCode.PageDown;
        public const KeyCode WarpGoKey = KeyCode.Return;
        public const KeyCode WarpGoKey2 = KeyCode.KeypadEnter;

        public const string ReportFile = "Bilewater_debug.txt";

        /// <summary>True when GlobalSettings.DebugTools is on (read live).</summary>
        public static bool Active
        {
            get
            {
                GlobalSettings gs = BilewaterMod.GS;
                return gs != null && gs.DebugTools;
            }
        }

        /// <summary>Called from BilewaterMod.Initialize (also when the pack is invalid: F8 reports why). Creates the host object; nothing
        /// else runs until GlobalSettings.DebugTools is true.</summary>
        public static void Register()
        {
            DiagHost.Install();
        }
    }
}
