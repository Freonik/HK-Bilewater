// Runtime-created scenes that the vanilla SceneLoad / GameManager transition pipeline can load.
// Pattern from Architect-HK (Utils/SceneUtils.cs), checked against the IL of SceneLoad.<BeginRoutine>d__35.MoveNext
// in Assembly-CSharp 1.5.78.11833 (see research/hk_modding.md §4; the IL patch was run offline in /home/claude/hello/iltest).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Bilewater.Core;
using GlobalEnums;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;
using UnityEngine;
using UnityEngine.SceneManagement;
using USceneManager = UnityEngine.SceneManagement.SceneManager;
using UObject = UnityEngine.Object;
using ReflectionHelper = Modding.ReflectionHelper;

namespace Bilewater.World
{
    public static class CustomSceneLoader
    {
        public class Info
        {
            public string Name;
            public int Width, Height;
            public ScenePlan Plan;
        }

        public static readonly Dictionary<string, Info> Scenes = new Dictionary<string, Info>();

        /// <summary>True when the IL patch is installed and the donors exist. Nothing may route the player into a
        /// custom scene unless this is true (an unknown scene name freezes the vanilla loader).</summary>
        public static bool Ready { get; private set; }

        // Donors (preloaded, inactive, DontDestroyOnLoad copies).
        public static GameObject SceneManagerDonor;   // Waterways_01/_SceneManager (fallback Tutorial_01/_SceneManager)
        public static GameObject ManagersDonor;       // Tutorial_01/_Managers
        public static GameObject TileMapDonor;        // Tutorial_01/TileMap

        private static bool loadingCustom;
        private static bool installed;
        // Keep every hook object in a static field so that it is never collected.
#pragma warning disable 414 // only referenced to keep the hook alive
        private static ILHook beginRoutineILHook;
#pragma warning restore 414
        private static On.SceneLoad.hook_BeginRoutine beginRoutineHook;
        private static On.GameManager.hook_RefreshTilemapInfo refreshTilemapHook;
        private static On.GameManager.hook_LoadScene loadSceneHook;
        private static On.GameManager.hook_LoadSceneAdditive loadSceneAdditiveHook;

        public static bool IsCustom(string name) { return name != null && Scenes.ContainsKey(name); }

        /// <summary>Called by the IL patch inside SceneLoad.BeginRoutine.</summary>
        public static bool IsLoadingCustom() { return loadingCustom; }

        public static void Register(ScenePlan plan)
        {
            Info info = new Info
            {
                Name = plan.HkScene,
                Width = Mathf.Max(30, Mathf.CeilToInt(plan.Level.Width)),
                Height = Mathf.Max(17, Mathf.CeilToInt(plan.Level.Height)),
                Plan = plan
            };
            Scenes[plan.HkScene] = info;
        }

        public static void Install()
        {
            if (installed) return;
            installed = true;
            Ready = false;
            if (SceneManagerDonor == null || ManagersDonor == null || TileMapDonor == null)
            {
                Log.Error("Preloaded donor objects are missing (_SceneManager/_Managers/TileMap); Bilewater rooms are disabled.");
                return;
            }
            try
            {
                MethodInfo mi = typeof(SceneLoad).GetMethod("BeginRoutine", BindingFlags.NonPublic | BindingFlags.Instance);
                if (mi == null) { Log.Error("SceneLoad.BeginRoutine not found; Bilewater rooms are disabled."); return; }
                beginRoutineILHook = new ILHook(mi.GetStateMachineTarget(), PatchBeginRoutine);
            }
            catch (Exception e)
            {
                Log.Error("Could not patch SceneLoad.BeginRoutine; Bilewater rooms are disabled", e);
                return;
            }
            beginRoutineHook = OnBeginRoutine;
            On.SceneLoad.BeginRoutine += beginRoutineHook;
            refreshTilemapHook = OnRefreshTilemapInfo;
            On.GameManager.RefreshTilemapInfo += refreshTilemapHook;
            loadSceneHook = OnLoadScene;
            On.GameManager.LoadScene += loadSceneHook;
            loadSceneAdditiveHook = OnLoadSceneAdditive;
            On.GameManager.LoadSceneAdditive += loadSceneAdditiveHook;
            Ready = true;
            Log.Info("Custom scene loader installed (" + Scenes.Count + " rooms).");
        }

        // The patch throws (GotoNext) if the IL does not match; Install() catches that and leaves Ready = false.
        private static void PatchBeginRoutine(ILContext il)
        {
            ILCursor c = new ILCursor(il);
            // 1) Skip `loadOperation = SceneManager.LoadSceneAsync(targetSceneName, Additive); allowSceneActivation = false;
            //    while (progress < 0.9) yield;`  (IL_00a3 .. IL_00ea in 1.5.78)
            c.GotoNext(MoveType.Before, i => i.MatchCall(typeof(USceneManager), "LoadSceneAsync"));
            c.Index -= 4; // ldarg.0 ; ldloc.1 ; ldfld targetSceneName ; ldc.i4.1 ; call
            if (!c.Next.MatchLdarg(0)) throw new InvalidOperationException("SceneLoad.BeginRoutine IL differs from 1.5.78 (LoadSceneAsync args).");
            int loadStart = c.Index;
            Instruction loadFirst = c.Next;
            c.GotoNext(MoveType.After,
                i => i.MatchCallvirt<AsyncOperation>("get_progress"),
                i => i.MatchLdcR4(0.9f),
                i => i.OpCode == OpCodes.Blt_S || i.OpCode == OpCodes.Blt);
            ILLabel afterLoad = c.MarkLabel();
            c.Index = loadStart;
            c.MoveAfterLabels();
            c.Emit(OpCodes.Call, typeof(CustomSceneLoader).GetMethod("IsLoadingCustom"));
            FixHandlerBounds(il, loadFirst, c.Prev); // no handler ends here in 1.5.78; kept for safety
            c.Emit(OpCodes.Brtrue, afterLoad);

            // 2) Skip `loadOperation.allowSceneActivation = true; yield return loadOperation;` (IL_0175 .. IL_0188)
            c.GotoNext(MoveType.Before,
                i => i.MatchLdarg(0), i => i.OpCode == OpCodes.Ldfld, i => i.MatchLdcI4(1),
                i => i.MatchCallvirt<AsyncOperation>("set_allowSceneActivation"));
            int actStart = c.Index;
            c.GotoNext(MoveType.After,
                i => i.MatchLdarg(0), i => i.MatchLdarg(0), i => i.OpCode == OpCodes.Ldfld, i => i.OpCode == OpCodes.Stfld);
            ILLabel afterActivate = c.MarkLabel();
            c.Index = actStart;
            Instruction oldFirst = c.Next; // IL_0175: HandlerEnd of the WillActivate try/catch
            c.MoveAfterLabels(); // IL_0175 is the target of two `leave.s`: they must reach our check
            c.Emit(OpCodes.Call, typeof(CustomSceneLoader).GetMethod("IsLoadingCustom"));
            Instruction check = c.Prev; // the emitted `call`
            c.Emit(OpCodes.Brtrue, afterActivate);
            // MoveAfterLabels retargets branches but NOT exception-handler bounds: HandlerEnd still points at IL_0175, so
            // the check would sit inside the catch block (a `leave` into a handler, a `br` out of it: invalid IL).
            // End the handler (and any try) at our check instead, as the original IL ended it at IL_0175.
            FixHandlerBounds(il, oldFirst, check);
        }

        private static void FixHandlerBounds(ILContext il, Instruction oldFirst, Instruction newFirst)
        {
            foreach (ExceptionHandler eh in il.Body.ExceptionHandlers)
            {
                if (eh.HandlerEnd == oldFirst) eh.HandlerEnd = newFirst;
                if (eh.TryEnd == oldFirst) eh.TryEnd = newFirst;
            }
        }

        private static IEnumerator OnBeginRoutine(On.SceneLoad.orig_BeginRoutine orig, SceneLoad self)
        {
            IEnumerator inner = orig(self);
            Info info = null;
            bool custom = false;
            try { custom = self != null && Scenes.TryGetValue(self.TargetSceneName ?? "", out info); }
            catch (Exception e) { Log.Error("BeginRoutine hook", e); }
            SceneLoad.ActivationCompleteDelegate onActivated = null;
            // Set for EVERY load: Unity never runs the finally below when a coroutine is stopped (StopAllCoroutines,
            // runner destroyed), and a stale `true` would make the next vanilla load skip LoadSceneAsync and freeze.
            loadingCustom = custom;
            if (custom)
            {
                // Runs after GameManager's own ActivationComplete handler, which has already done
                // SceneManager.UnloadScene(lastSceneName) and RefreshTilemapInfo(SceneName).
                onActivated = () =>
                {
                    loadingCustom = false;
                    try { Build(info); }
                    catch (Exception e) { Log.Error("Building " + info.Name + " failed", e); }
                };
                self.ActivationComplete += onActivated;
            }
            try
            {
                while (true)
                {
                    bool more;
                    try { more = inner.MoveNext(); }
                    catch (Exception e) { Log.Error("SceneLoad routine error", e); more = false; }
                    if (!more) break;
                    yield return inner.Current;
                }
            }
            finally
            {
                if (custom)
                {
                    loadingCustom = false;
                    self.ActivationComplete -= onActivated;
                }
            }
        }

        private static void OnRefreshTilemapInfo(On.GameManager.orig_RefreshTilemapInfo orig, GameManager self, string target)
        {
            bool skip = false;
            try
            {
                // The early call made by GameManager's ActivationComplete handler comes before our scene exists.
                skip = target != null && Scenes.ContainsKey(target) && !USceneManager.GetSceneByName(target).IsValid();
            }
            catch (Exception e) { Log.Error("RefreshTilemapInfo hook", e); }
            if (!skip) orig(self, target);
        }

        // LoadScene / LoadSceneAdditive call SceneManager.LoadSceneAsync directly and would freeze on a custom name.
        // Nothing in Bilewater uses them; if anything else does, go to the Waterways scene instead.
        private static string Guard(string dest, string api)
        {
            try
            {
                if (dest != null && (Scenes.ContainsKey(dest) || SceneNames.IsBw(dest)))
                {
                    string w = BilewaterMod.GS.WaterwaysScene;
                    Log.Error(api + "(\"" + dest + "\") cannot load a Bilewater room; loading " + w + " instead.");
                    return w;
                }
            }
            catch (Exception e) { Log.Error(api + " guard", e); }
            return dest;
        }

        private static void OnLoadScene(On.GameManager.orig_LoadScene orig, GameManager self, string dest)
        {
            orig(self, Guard(dest, "GameManager.LoadScene"));
        }

        private static IEnumerator OnLoadSceneAdditive(On.GameManager.orig_LoadSceneAdditive orig, GameManager self, string dest)
        {
            return orig(self, Guard(dest, "GameManager.LoadSceneAdditive"));
        }

        private static void Build(Info info)
        {
            // GameManager's handler tried SceneManager.UnloadScene(lastSceneName) a moment ago. With a vanilla load the
            // new scene is already loaded at that point; here it is not, so the old scene was the last loaded scene and
            // Unity refuses to unload it. Like Architect-HK, unload it ourselves once our scene exists.
            string previous = GameManager.instance != null ? GameManager.instance.sceneName : null;
            string tempName = null;
            Scene stale = USceneManager.GetSceneByName(info.Name);
            if (stale.IsValid())
            {
                // Two scenes cannot share a name: move the old instance into a temporary scene first (Architect-HK).
                Log.Warn(info.Name + " is still loaded; replacing it.");
                Scene temp = USceneManager.CreateScene("BW_Temp_" + Time.frameCount);
                USceneManager.MergeScenes(stale, temp);
                tempName = temp.name;
                if (previous == info.Name) previous = null;
            }

            Scene scene = USceneManager.CreateScene(info.Name);
            USceneManager.SetActiveScene(scene);
            // Now that another scene exists the old one can go. Do it before building, so that its colliders and
            // enemies do not interact with the new room during the asynchronous unload.
            UnloadPrevious(previous, scene);
            if (previous != null) UnloadPrevious(previous + "_boss", scene);
            UnloadPrevious(tempName, scene);

            try { CreateSceneManager(scene, info); } catch (Exception e) { Log.Error("Creating _SceneManager", e); }

            try
            {
                GameObject mgr = UObject.Instantiate(ManagersDonor);
                mgr.name = "_Managers";
                USceneManager.MoveGameObjectToScene(mgr, scene);
                mgr.SetActive(true);
            }
            catch (Exception e) { Log.Error("Creating _Managers", e); }

            try
            {
                // Empty tk2d tilemap that only reports the scene size to GameManager and the camera.
                GameObject tmGo = UObject.Instantiate(TileMapDonor);
                tmGo.name = "TileMap";
                tk2dTileMap tm = tmGo.GetComponent<tk2dTileMap>();
                // tk2dTileMap.Awake calls Build() when renderData == null, which would rebuild Tutorial_01's tiles and
                // colliders inside our room. A dummy renderData object prevents that (Satchel FakeTileMapFromPrefab).
                GameObject dummy = new GameObject("TileMap Render Data (dummy)");
                USceneManager.MoveGameObjectToScene(dummy, scene);
                tm.renderData = dummy;
                // On a player build Awake ALSO calls Build() (whatever renderData is) when the sprite collection's
                // buildKey differs from spriteCollectionKey (IL_00ba..00c4). With spriteCollection null,
                // get_SpriteCollectionInst returns null and Awake returns at IL_00d1 without building anything.
                ReflectionHelper.SetField<tk2dTileMap, tk2dSpriteCollectionData>(tm, "spriteCollection", null);
                tm.width = info.Width;
                tm.height = info.Height;
                USceneManager.MoveGameObjectToScene(tmGo, scene);
                tmGo.SetActive(true);
                // gm.tilemap has a private setter; RefreshTilemapInfo finds the root tagged "TileMap" in the named scene.
                GameManager.instance.RefreshTilemapInfo(info.Name);
            }
            catch (Exception e) { Log.Error("Creating TileMap", e); }

            try { RoomBuilder.Build(info, scene); }
            catch (Exception e) { Log.Error("RoomBuilder failed for " + info.Name, e); }

            PlayMakerFSM.BroadcastEvent("LEVEL LOADED");
        }

        private static void UnloadPrevious(string name, Scene keep)
        {
            try
            {
                if (string.IsNullOrEmpty(name)) return;
                Scene old = USceneManager.GetSceneByName(name);
                if (!old.IsValid() || !old.isLoaded || old == keep) return;
                // GameManager.SetupSceneRefs uses FindGameObjectWithTag("SceneManager"): the old one must not be found
                // while the asynchronous unload is still running. Deactivating removes its colliders at once
                // (Unity would disable everything during the unload anyway).
                foreach (GameObject go in old.GetRootGameObjects())
                {
                    if (go == null) continue;
                    if (go.CompareTag("SceneManager")) go.tag = "Untagged";
                    go.SetActive(false);
                }
                USceneManager.UnloadSceneAsync(old);
                Log.Debug("Unloading previous scene " + name);
            }
            catch (Exception e) { Log.Error("Unloading " + name, e); }
        }

        private static void CreateSceneManager(Scene scene, Info info)
        {
            GameObject smGo = UObject.Instantiate(SceneManagerDonor); // inactive copy: nothing has run yet
            smGo.name = "_SceneManager";
            // The Waterways donor's "Music Control" FSM sends the legacy WATERWAYS music event; remove it.
            foreach (PlayMakerFSM fsm in smGo.GetComponents<PlayMakerFSM>())
                if (fsm != null && fsm.FsmName == "Music Control") UObject.DestroyImmediate(fsm);
            SceneManager sm = smGo.GetComponent<SceneManager>();
            if (sm != null)
            {
                sm.sceneType = SceneType.GAMEPLAY;
                sm.mapZone = MapZone.WATERWAYS;
                sm.isWindy = false;
                sm.isTremorZone = false;
                sm.darknessLevel = 0;
                // AddSceneMapped would put "BW_..." into pd.scenesVisited (saved) on every room: keep the save clean.
                sm.manualMapTrigger = true;
                // SceneManager.Start applies musicCue (ApplyMusicCue skips it when it is already playing).
                MusicCue cue = Music.AreaCueFor(info.Plan.Level);
                ReflectionHelper.SetField<SceneManager, MusicCue>(sm, "musicCue", cue != null ? cue : GameManager.instance.noMusicCue);
                ReflectionHelper.SetField<SceneManager, MusicCue>(sm, "infectedMusicCue", null);
            }
            else Log.Warn("Donor _SceneManager has no SceneManager component.");
            USceneManager.MoveGameObjectToScene(smGo, scene);
            smGo.SetActive(true);
        }
    }
}
