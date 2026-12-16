// In-game options page (Options > Mods > Bilewater) through the API's IMenuMod (BilewaterMod implements it and
// delegates here). API v77 facts (hkapi-v77 source, checked against refs/Assembly-CSharp.dll):
// - ModListMenu.InitMenuCreation runs once after every mod has been initialised (ModLoader, after
//   OnFinishedLoadingMods) and calls GetMenuData once; MenuUtils.AddModMenuContent turns each MenuEntry into a
//   horizontal option: Loader() sets the shown index (RefreshSetting), Saver(i) runs on every left/right change
//   (UpdateSetting -> customApplySetting). Values arrays are fixed when the menu is built.
// - Global settings are written only by Mod.SaveGlobalSettings, hooked to ModHooks.ApplicationQuitHook (game quit).
//   That method is private in the shipped DLL, so SaveNow() calls it by reflection after a change (crash-safe); if
//   that fails the quit save still persists the values.
// Every callback is wrapped: a menu callback never throws (an exception there breaks HK's menu navigation).
using System;
using System.Collections.Generic;
using System.Reflection;
using Bilewater.Actors;
using Bilewater.World;
using Modding;

namespace Bilewater.Core
{
    public static class ModMenu
    {
        private static MethodInfo saveMethod;
        private static bool saveLookedUp;

        public static List<IMenuMod.MenuEntry> Build(IMenuMod.MenuEntry? toggle)
        {
            List<IMenuMod.MenuEntry> l = new List<IMenuMod.MenuEntry>();
            try
            {
                if (toggle.HasValue) l.Add(toggle.Value); // null: Bilewater is not an ITogglableMod
                GlobalSettings gs = BilewaterMod.GS ?? new GlobalSettings();

                float[] enemy = ModMenuLogic.ScaleOptions(gs.EnemyHpScale);
                l.Add(Entry("Enemy HP", ModMenuLogic.ScaleLabels(enemy),
                    "Bilewater enemy health. Applies to enemies spawned from now on (next room).",
                    i => SetEnemyScale(ModMenuLogic.ScaleAt(enemy, i)),
                    () => ModMenuLogic.ScaleIndex(enemy, G().EnemyHpScale)));

                float[] boss = ModMenuLogic.ScaleOptions(gs.BossHpScale);
                l.Add(Entry("Boss HP", ModMenuLogic.ScaleLabels(boss),
                    "Groal's health. Applies the next time the boss spawns.",
                    i => { G().BossHpScale = ModMenuLogic.ScaleAt(boss, i); },
                    () => ModMenuLogic.ScaleIndex(boss, G().BossHpScale)));

                l.Add(Entry("Map without map item", ModMenuLogic.OffOn,
                    "Show the Bilewater map on the quick map button even if the save has no map yet.",
                    i => { G().MapWithoutMapItem = ModMenuLogic.BoolAt(i); },
                    () => ModMenuLogic.BoolIndex(G().MapWithoutMapItem)));

                l.Add(Entry("Debug log", ModMenuLogic.OffOn,
                    "Detailed messages in ModLog.txt.",
                    i => { G().DebugLog = ModMenuLogic.BoolAt(i); },
                    () => ModMenuLogic.BoolIndex(G().DebugLog)));

                l.Add(Entry("Debug tools", ModMenuLogic.OffOn,
                    "In-game debug overlay and room warp (for testing).",
                    i => { G().DebugTools = ModMenuLogic.BoolAt(i); },
                    () => ModMenuLogic.BoolIndex(G().DebugTools)));

                float doorX = gs.WaterwaysDoorX, doorY = gs.WaterwaysDoorY;
                l.Add(Entry("Waterways door", ModMenuLogic.DoorValues(doorX, doorY),
                    "Auto = find the door position automatically (resets WaterwaysDoorX/Y). Applies when "
                    + gs.WaterwaysScene + " is loaded next.",
                    i => ModMenuLogic.ApplyDoor(G(), i, doorX, doorY),
                    () => ModMenuLogic.DoorIndex(G().WaterwaysDoorX, G().WaterwaysDoorY)));

                l.Add(StatusEntry());
            }
            catch (Exception e)
            {
                Log.Error("Building the options menu", e);
            }
            return l;
        }

        private static GlobalSettings G()
        {
            if (BilewaterMod.GS == null) BilewaterMod.GS = new GlobalSettings();
            return BilewaterMod.GS;
        }

        private static void SetEnemyScale(float v)
        {
            G().EnemyHpScale = v;
            EnemyBase.HpScale = v; // RoomBuilder also copies GS.EnemyHpScale here for every built room
        }

        /// <summary>Entry whose Saver applies the change, then saves the global settings; neither callback throws.</summary>
        private static IMenuMod.MenuEntry Entry(string name, string[] values, string desc, Action<int> apply, Func<int> load)
        {
            int count = values == null ? 0 : values.Length;
            return new IMenuMod.MenuEntry(name, values ?? new string[0], desc,
                i =>
                {
                    try
                    {
                        apply(i);
                        Log.Debug("Option '" + name + "' = " + (i >= 0 && i < count ? values[i] : i.ToString()));
                        SaveNow();
                    }
                    catch (Exception e) { Log.Error("Option '" + name + "'", e); }
                },
                () =>
                {
                    try
                    {
                        int r = load();
                        return r < 0 || r >= count ? 0 : r;
                    }
                    catch (Exception e) { Log.Error("Option '" + name + "'", e); return 0; }
                });
        }

        /// <summary>Read-only line: a single value, Saver and Loader do nothing.</summary>
        private static IMenuMod.MenuEntry StatusEntry()
        {
            string value, desc;
            try
            {
                LoadedPack p = BilewaterMod.Pack;
                int warnings = 0;
                if (p != null) warnings += p.Warnings.Count;
                if (BilewaterMod.Plan != null) warnings += BilewaterMod.Plan.Problems.Count;
                value = ModMenuLogic.PackStatus(p != null, p == null ? null : p.Errors, warnings,
                    BilewaterMod.PackOk, WaterwaysEntrance.Enabled, p == null ? 0 : p.Levels.Count);
                desc = ModMenuLogic.PackDescription(p == null ? null : p.Root, p == null ? null : p.Errors, BilewaterMod.PackOk);
            }
            catch (Exception e)
            {
                Log.Error("Pack status for the menu", e);
                value = "Unknown";
                desc = "See ModLog.txt.";
            }
            return new IMenuMod.MenuEntry("Pack", new[] { value }, desc, i => { }, () => 0);
        }

        /// <summary>Writes BilewaterMod.GlobalSettings.json now through the API's own (private) Mod.SaveGlobalSettings, so the
        /// path, backup file and JSON settings are exactly the API's. Never throws.</summary>
        public static void SaveNow()
        {
            try
            {
                Mod mod = BilewaterMod.Instance;
                if (mod == null) return;
                if (!saveLookedUp)
                {
                    saveLookedUp = true;
                    saveMethod = typeof(Mod).GetMethod("SaveGlobalSettings", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                        null, Type.EmptyTypes, null);
                    if (saveMethod == null) Log.Warn("Mod.SaveGlobalSettings not found; options are saved when the game quits.");
                }
                if (saveMethod != null) saveMethod.Invoke(mod, null);
            }
            catch (Exception e)
            {
                Log.Warn("Saving the options failed (they are saved again when the game quits): " + e.Message);
            }
        }
    }
}
