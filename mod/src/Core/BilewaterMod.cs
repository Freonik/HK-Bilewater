// Bilewater for Hollow Knight 1.5.78.11833 + Modding API v77. See docs/SPEC.md.
using System;
using System.Collections.Generic;
using System.IO;
using Bilewater.Actors;
using Bilewater.Pack;
using Bilewater.World;
using Modding;
using UnityEngine;
using BwLog = Bilewater.Core.Log;

namespace Bilewater.Core
{
    public class BilewaterMod : Mod, ILocalSettings<SaveData>, IGlobalSettings<GlobalSettings>, IMenuMod
    {
        public const string Version = "0.1.0";

        public static BilewaterMod Instance { get; private set; }
        /// <summary>Per-save data. Never null.</summary>
        public static SaveData LS = new SaveData();
        /// <summary>Global settings. Never null (loaded by the API in the base constructor, before Initialize).</summary>
        public static GlobalSettings GS = new GlobalSettings();
        /// <summary>The loaded pack (possibly with errors); null before GetPreloadNames/Initialize.</summary>
        public static LoadedPack Pack { get; private set; }
        public static WorldPlan Plan { get; private set; }
        /// <summary>True when the pack is valid and Bilewater can be entered.</summary>
        public static bool PackOk { get; private set; }

        private const string Tut = "Tutorial_01", Ww = "Waterways_01";
        private static On.GameManager.hook_LoadGame loadGameHook;
        private static bool initialized;

        public BilewaterMod() : base("Bilewater") { Instance = this; }

        public override string GetVersion() { return Version; }

        // ---- settings ----
        public void OnLoadLocal(SaveData s) { LS = s ?? new SaveData(); LS.Repair(); }
        public SaveData OnSaveLocal() { return LS; }
        public void OnLoadGlobal(GlobalSettings s) { GS = s ?? new GlobalSettings(); Sanitize(GS); }
        public GlobalSettings OnSaveGlobal() { return GS; }

        // ---- options page (Options > Mods > Bilewater), see ModMenu.cs ----
        public bool ToggleButtonInsideMenu { get { return false; } }
        public List<IMenuMod.MenuEntry> GetMenuData(IMenuMod.MenuEntry? toggleButtonEntry) { return ModMenu.Build(toggleButtonEntry); }

        private static void Sanitize(GlobalSettings g)
        {
            if (g.PackPath == null) g.PackPath = "";
            if (g.EntryScene == null) g.EntryScene = "";
            if (g.EntryGate == null) g.EntryGate = "";
            if (string.IsNullOrEmpty(g.WaterwaysScene)) g.WaterwaysScene = "Waterways_01";
            if (float.IsInfinity(g.WaterwaysDoorX)) g.WaterwaysDoorX = float.NaN;
            if (float.IsInfinity(g.WaterwaysDoorY)) g.WaterwaysDoorY = float.NaN;
            // CleanScale also rejects +Infinity (a hand-edited 1e39 parses as Infinity): HP would round to int.MinValue.
            g.EnemyHpScale = ModMenuLogic.CleanScale(g.EnemyHpScale);
            g.BossHpScale = ModMenuLogic.CleanScale(g.BossHpScale);
        }

        public static string DefaultPackPath()
        {
            try { return Path.Combine(Path.GetDirectoryName(typeof(BilewaterMod).Assembly.Location), "pack"); }
            catch (Exception) { return "pack"; }
        }

        /// <summary>Loads and validates the pack once. Never throws.</summary>
        private static void EnsurePack()
        {
            if (Pack != null) return;
            try
            {
                Sanitize(GS);
                // The Bilewater exit loads WaterwaysScene with the vanilla loader: an unknown name (typo) or a BW_ name
                // would make SceneManager.LoadSceneAsync return null inside SceneLoad and freeze the transition.
                bool wwOk = !SceneNames.IsBw(GS.WaterwaysScene);
                try { wwOk = wwOk && Application.CanStreamedLevelBeLoaded(GS.WaterwaysScene); }
                catch (Exception e) { BwLog.Warn("Could not check WaterwaysScene: " + e.Message); }
                if (!wwOk)
                {
                    BwLog.Error("WaterwaysScene '" + GS.WaterwaysScene + "' is not a loadable vanilla scene; using Waterways_01.");
                    GS.WaterwaysScene = Ww;
                    GS.WaterwaysDoorX = float.NaN;
                    GS.WaterwaysDoorY = float.NaN;
                }
                string root = string.IsNullOrEmpty(GS.PackPath) ? DefaultPackPath() : GS.PackPath;
                Pack = PackLoader.Load(root);
                foreach (string w in Pack.Warnings) BwLog.Warn("Pack: " + w);
                foreach (string e in Pack.Errors) BwLog.Error("Pack: " + e);
                if (!Pack.Ok)
                {
                    BwLog.Error("The Bilewater level pack is missing or invalid (" + root + "). Bilewater is disabled: no entrance is added.");
                    return;
                }
                Plan = WorldPlan.Build(Pack.Levels, GS.EntryScene, GS.EntryGate, GS.WaterwaysScene, WaterwaysEntrance.DoorName);
                foreach (string p in Plan.Problems) BwLog.Warn("Pack: " + p);
                if (!Plan.Ok) { BwLog.Error("No entry gate in the pack. Bilewater is disabled."); return; }
                PackOk = true;
                BwLog.Info("Pack OK: " + Pack.Levels.Count + " rooms from '" + Pack.Manifest.Source + "', entry " + Plan.EntryHkScene + " / " + Plan.EntryGateObject + ".");
            }
            catch (Exception e)
            {
                PackOk = false;
                BwLog.Error("Loading the pack failed", e);
            }
        }

        public override List<(string, string)> GetPreloadNames()
        {
            EnsurePack();
            if (!PackOk) return new List<(string, string)>();
            // Verified root objects (FSM export / Architect-HK). No enemy donors: enemies use IHitResponder.
            return new List<(string, string)>
            {
                (Tut, "_SceneManager"),
                (Tut, "TileMap"),
                (Tut, "_Managers"),
                (Ww, "_SceneManager"),
            };
        }

        private static GameObject Get(Dictionary<string, Dictionary<string, GameObject>> p, string scene, string path)
        {
            Dictionary<string, GameObject> d;
            GameObject go;
            if (p != null && p.TryGetValue(scene, out d) && d != null && d.TryGetValue(path, out go) && go != null) return go;
            BwLog.Warn("Preload " + scene + "/" + path + " is missing.");
            return null;
        }

        public override void Initialize(Dictionary<string, Dictionary<string, GameObject>> preloads)
        {
            if (initialized) return;
            initialized = true;
            try
            {
                // Save data hooks first: they are needed even without a pack (LS must never leak between saves).
                loadGameHook = OnLoadGame;
                On.GameManager.LoadGame += loadGameHook;
                ModHooks.NewGameHook += OnNewGame;

                EnsurePack();
                // Debug tools first: the F8 report is most useful exactly when the pack is broken. Null-safe for Pack/Plan.
                try { Bilewater.World.DebugTools.Register(); }
                catch (Exception e) { BwLog.Error("DebugTools.Register", e); }
                if (!PackOk) return;

                ActorLibrary.PackRoot = Pack.Root;
                EnemyBase.HpScale = GS.EnemyHpScale;

                // Visuals first among the RoomBuilt subscribers: it maps lvl.Sprites to the children of "Sprites" by
                // position in the list, and the trap handler (TrapSystem) re-parents the sprites it claims out of that
                // folder. Run after the traps, those sprites kept their raw Silksong sortingOrder (drawn in front of
                // or behind the hero at random) and same-named PNGs could be paired with the wrong SpriteData.
                try { Bilewater.World.Visuals.Install(); }
                catch (Exception e) { BwLog.Error("Visuals.Install", e); }
                try { Bilewater.Enemies.EnemyCatalog.RegisterAll(); }
                catch (Exception e) { BwLog.Error("EnemyCatalog.RegisterAll", e); }
                try { Bilewater.Boss.BossCatalog.RegisterAll(); }
                catch (Exception e) { BwLog.Error("BossCatalog.RegisterAll", e); }
                try { Bilewater.Boss.PhantomCatalog.RegisterAll(); }
                catch (Exception e) { BwLog.Error("PhantomCatalog.RegisterAll", e); }
                try { Bilewater.World.TrapSystem.Register(); }
                catch (Exception e) { BwLog.Error("TrapSystem.Register", e); }

                CustomSceneLoader.SceneManagerDonor = Get(preloads, Ww, "_SceneManager") ?? Get(preloads, Tut, "_SceneManager");
                CustomSceneLoader.ManagersDonor = Get(preloads, Tut, "_Managers");
                CustomSceneLoader.TileMapDonor = Get(preloads, Tut, "TileMap");
                foreach (ScenePlan sp in Plan.Scenes) CustomSceneLoader.Register(sp);
                CustomSceneLoader.Install();

                WorldEvents.Install();
                try { MapView.Install(); }
                catch (Exception e) { BwLog.Error("Map could not be installed (the vanilla map is unaffected)", e); }

                WaterwaysEntrance.TargetScene = Plan.EntryHkScene;
                WaterwaysEntrance.TargetEntry = Plan.EntryGateObject;
                WaterwaysEntrance.Enabled = CustomSceneLoader.Ready && CustomSceneLoader.IsCustom(Plan.EntryHkScene);
                if (WaterwaysEntrance.Enabled)
                    BwLog.Info("Bilewater ready: door in " + GS.WaterwaysScene + " -> " + Plan.EntryHkScene + ".");
                else
                    BwLog.Error("Bilewater could not be set up; no entrance is added (see errors above).");
            }
            catch (Exception e)
            {
                WaterwaysEntrance.Enabled = false;
                BwLog.Error("Initialize failed; Bilewater is disabled", e);
            }
        }

        private static void OnLoadGame(On.GameManager.orig_LoadGame orig, GameManager self, int slot, Action<bool> callback)
        {
            // OnLoadLocal is not called for saves without Bilewater data (Mod.cs LoadLocalSettings returns early).
            LS = new SaveData();
            orig(self, slot, callback);
        }

        private static void OnNewGame()
        {
            LS = new SaveData();
        }
    }
}
