// Global hooks of the world part: room enter/leave, Waterways door creation, titles, maggot clean-up,
// and PlayerData guards that keep Bilewater scene names out of the save file.
//
// Why the guards (verified in IL / API source):
// - Death: GameManager.PlayerDead saves the game and then ReadyForRespawn -> BeginSceneTransition(respawnScene).
//   respawnScene is only set by benches, and Bilewater has none, so the respawn always goes to a vanilla scene.
//   As a safety net, PlayerData.SetString("respawnScene", "BW_...") is refused.
// - Continue from the menu: RunContinueGame -> ReadyForRespawn -> respawnScene (never a BW scene).
// - Shade: SceneManager.Start spawns hollowShadeObject when pd.shadeScene == scene name. If the hero dies in
//   Bilewater, the shade is moved next to the Waterways door (shadeScene/shadePositionX/Y), so it is always
//   reachable, even if the pack is removed later.
// - Dream gate: SceneManager.Start places it in pd.dreamGateScene; a dream-gate warp into a removed pack would load
//   an unknown scene. Setting the dream gate inside Bilewater is refused (the previous gate stays).
// PlayerData.SetString/SetFloat call ModHooks.SetPlayerString/FloatHook (API Patches/PlayerData.cs), and the FSM
// actions SetPlayerDataString/Float go through GameManager.SetPlayerData* -> PlayerData.Set* (IL).
using System;
using Bilewater.Core;
using Modding;
using UnityEngine;
using UnityEngine.SceneManagement;
using USceneManager = UnityEngine.SceneManagement.SceneManager;

namespace Bilewater.World
{
    public static class WorldEvents
    {
        private static bool installed;
        private static On.GameManager.hook_EnterHero enterHeroHook;
        private static string lastEnteredScene;
        private static bool shadeRedirected;

        public static void Install()
        {
            if (installed) return;
            installed = true;
            enterHeroHook = OnEnterHero;
            On.GameManager.EnterHero += enterHeroHook;
            USceneManager.activeSceneChanged += OnActiveSceneChanged;
            ModHooks.SoulGainHook += OnSoulGain;
            ModHooks.LanguageGetHook += OnLanguageGet;
            ModHooks.BeforePlayerDeadHook += OnBeforePlayerDead;
            ModHooks.SetPlayerStringHook += OnSetPlayerString;
            ModHooks.SetPlayerFloatHook += OnSetPlayerFloat;
            ModHooks.SetPlayerIntHook += OnSetPlayerInt;
            ModHooks.BeforeSavegameSaveHook += OnBeforeSave;
            Runner.Ensure();
        }

        private static bool InBilewater()
        {
            GameManager gm = GameManager.instance;
            return gm != null && SceneNames.IsBw(gm.sceneName);
        }

        private static void OnEnterHero(On.GameManager.orig_EnterHero orig, GameManager self, bool additiveGateSearch)
        {
            string scene = null;
            try
            {
                scene = self.sceneName;
                WaterwaysEntrance.TryCreate(self);
            }
            catch (Exception e) { Log.Error("EnterHero (door)", e); }
            orig(self, additiveGateSearch);
            try
            {
                bool fromOutside = !SceneNames.IsBw(lastEnteredScene);
                lastEnteredScene = scene;
                if (SceneNames.IsBw(scene) && RoomBuilder.Current != null && RoomBuilder.Current.HkScene == scene)
                {
                    Log.Debug("Hero entered " + scene + " at gate '" + self.entryGateName + "'");
                    if (fromOutside) Runner.Run(Ui.AreaTitleDelayed(1.5f));
                }
            }
            catch (Exception e) { Log.Error("EnterHero (after)", e); }
        }

        private static void OnActiveSceneChanged(Scene from, Scene to)
        {
            try { MapView.HideNow(); }
            catch (Exception e) { Log.Error("activeSceneChanged (map)", e); }
            try
            {
                RoomBuilder.Room r = RoomBuilder.Current;
                if (r != null && to.name != r.HkScene)
                {
                    RoomBuilder.ClearCurrent();
                    CameraLocks.Unlock();
                }
                if (!SceneNames.IsBw(to.name))
                {
                    MaggotWater.Clear("left Bilewater");
                    // Room textures are only referenced by this cache once the room is gone: let the unload free them.
                    if (r != null) Bilewater.Actors.SpriteLoader.ClearCache();
                    // lastEnteredScene is updated by EnterHero; menus/cutscenes have no hero entry.
                    if (to.name == "Menu_Title" || to.name == "Quit_To_Menu")
                    {
                        lastEnteredScene = null;
                        shadeRedirected = false; // per save, never carried into the next file
                    }
                }
            }
            catch (Exception e) { Log.Error("activeSceneChanged", e); }
        }

        private static int OnSoulGain(int amount)
        {
            try { return MaggotWater.OnSoulGain(amount); }
            catch (Exception e) { Log.Error("SoulGainHook", e); return amount; }
        }

        private static string OnLanguageGet(string key, string sheet, string orig)
        {
            try { return Ui.OnLanguageGet(key, sheet, orig); }
            catch (Exception e) { Log.Error("LanguageGetHook", e); return orig; }
        }

        private static void OnBeforePlayerDead()
        {
            try { MapView.HideNow(); }
            catch (Exception e) { Log.Error("BeforePlayerDeadHook (map)", e); }
            try
            {
                MaggotWater.Clear("death");
                FixShade(PlayerData.instance);
            }
            catch (Exception e) { Log.Error("BeforePlayerDeadHook", e); }
        }

        private static void OnBeforeSave(SaveGameData data)
        {
            try
            {
                if (data == null || data.playerData == null) return;
                PlayerData pd = data.playerData;
                FixShade(pd);
                if (SceneNames.IsBw(pd.respawnScene)) Log.Error("Save has a Bilewater respawn scene (" + pd.respawnScene + "); this should never happen.");
                if (SceneNames.IsBw(pd.dreamGateScene)) Log.Warn("Save has a Bilewater dream gate (" + pd.dreamGateScene + ").");
            }
            catch (Exception e) { Log.Error("BeforeSavegameSaveHook", e); }
        }

        /// <summary>Moves a shade that is (or is being) placed in Bilewater next to the Waterways door.</summary>
        private static void FixShade(PlayerData pd)
        {
            if (pd == null) return;
            Vector2? door = WaterwaysEntrance.KnownDoorCentre;
            if (!door.HasValue) return;
            if (SceneNames.IsBw(pd.shadeScene) || (shadeRedirected && pd.shadeScene == BilewaterMod.GS.WaterwaysScene && InBilewater()))
            {
                pd.shadeScene = BilewaterMod.GS.WaterwaysScene;
                pd.shadePositionX = door.Value.x;
                pd.shadePositionY = door.Value.y;
                shadeRedirected = true;
                Log.Info("Shade moved to " + pd.shadeScene + " (" + door.Value.x.ToString("0.0") + ", " + door.Value.y.ToString("0.0") + ").");
            }
        }

        private static string OnSetPlayerString(string name, string value)
        {
            try
            {
                switch (name)
                {
                    case "respawnScene":
                        if (SceneNames.IsBw(value))
                        {
                            Log.Warn("Refused respawnScene = " + value + " (respawning into a Bilewater room is not supported).");
                            return PlayerData.instance != null ? PlayerData.instance.respawnScene : value;
                        }
                        break;
                    case "respawnMarkerName":
                        // PlayerData.SetBenchRespawn sets the marker before the scene: if respawnScene is refused, a
                        // Bilewater marker name would pair with the old vanilla scene and the respawn would not find it.
                        if (InBilewater() && PlayerData.instance != null) return PlayerData.instance.respawnMarkerName;
                        break;
                    case "dreamGateScene":
                        if (SceneNames.IsBw(value) || InBilewater())
                        {
                            Log.Info("Dream gate cannot be set inside Bilewater; the previous one is kept.");
                            return PlayerData.instance != null ? PlayerData.instance.dreamGateScene : value;
                        }
                        break;
                    case "shadeScene":
                        if (SceneNames.IsBw(value) && WaterwaysEntrance.KnownDoorCentre.HasValue)
                        {
                            shadeRedirected = true;
                            return BilewaterMod.GS.WaterwaysScene;
                        }
                        if (!SceneNames.IsBw(value) && !InBilewater()) shadeRedirected = false;
                        break;
                }
            }
            catch (Exception e) { Log.Error("SetPlayerStringHook", e); }
            return value;
        }

        private static int OnSetPlayerInt(string name, int value)
        {
            try
            {
                // Same reason as respawnMarkerName: a bench respawn set inside Bilewater must not half-apply.
                if (name == "respawnType" && InBilewater() && PlayerData.instance != null) return PlayerData.instance.respawnType;
            }
            catch (Exception e) { Log.Error("SetPlayerIntHook", e); }
            return value;
        }

        private static float OnSetPlayerFloat(string name, float value)
        {
            try
            {
                switch (name)
                {
                    case "dreamGateX":
                        if (InBilewater() && PlayerData.instance != null) return PlayerData.instance.dreamGateX;
                        break;
                    case "dreamGateY":
                        if (InBilewater() && PlayerData.instance != null) return PlayerData.instance.dreamGateY;
                        break;
                    case "shadePositionX":
                        if (InBilewater() && WaterwaysEntrance.KnownDoorCentre.HasValue) { shadeRedirected = true; return WaterwaysEntrance.KnownDoorCentre.Value.x; }
                        break;
                    case "shadePositionY":
                        if (InBilewater() && WaterwaysEntrance.KnownDoorCentre.HasValue) { shadeRedirected = true; return WaterwaysEntrance.KnownDoorCentre.Value.y; }
                        break;
                }
            }
            catch (Exception e) { Log.Error("SetPlayerFloatHook", e); }
            return value;
        }
    }
}
