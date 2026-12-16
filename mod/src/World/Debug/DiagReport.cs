// F8: writes <persistentDataPath>/Bilewater_debug.txt (overwritten each time; the previous one is kept as
// Bilewater_debug.prev.txt). Every section is isolated: a failure in one is written into the file and the rest
// continues.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Bilewater.Actors;
using Bilewater.Core;
using Bilewater.Pack;
using Modding;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Bilewater.World.Diag
{
    internal static class DiagReport
    {
        private const int LogTailBytes = 768 * 1024;
        private const int MaxLogLines = 120;

        public static string PathOf() { return Path.Combine(Application.persistentDataPath, DebugTools.ReportFile); }

        /// <summary>Writes the report and returns its path. Throws only if the file cannot be written.</summary>
        public static string Write()
        {
            StringBuilder sb = new StringBuilder(64 * 1024);
            Section(sb, "Versions", Versions);
            Section(sb, "Settings (Bilewater.GlobalSettings.json)", Settings);
            Section(sb, "Pack", PackSummary);
            Section(sb, "Enemy types in the pack", EnemyTypes);
            Section(sb, "World plan (gates of every room)", GatePlanDump);
            Section(sb, "Loader and Waterways door", Door);
            Section(sb, "Hero and game state", HeroState);
            Section(sb, "Current room", CurrentRoom);
            Section(sb, "Save data (this file)", Save);
            Section(sb, "Loaded mods", Mods);
            Section(sb, "Recent Bilewater log lines (ModLog.txt)", RecentLog);
            string path = PathOf();
            try
            {
                if (File.Exists(path))
                {
                    string prev = Path.Combine(Application.persistentDataPath, "Bilewater_debug.prev.txt");
                    if (File.Exists(prev)) File.Delete(prev);
                    File.Move(path, prev);
                }
            }
            catch (Exception) { }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Log.Info("Debug report written to " + path);
            return path;
        }

        private static void Section(StringBuilder sb, string title, Action<StringBuilder> body)
        {
            sb.Append("\n==== ").Append(title).Append(" ====\n");
            try { body(sb); }
            catch (Exception e) { sb.Append("!! section failed: ").Append(e).Append('\n'); }
        }

        private static string F(float v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
        private static string V(Vector2 v) { return "(" + F(v.x) + ", " + F(v.y) + ")"; }

        private static void Versions(StringBuilder sb)
        {
            sb.Append("Report time (UTC): ").Append(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("Bilewater mod: ").Append(BilewaterMod.Version).Append('\n');
            sb.Append("Hollow Knight: ").Append(Constants.GAME_VERSION).Append("   (Application.version ").Append(Application.version).Append(")\n");
            sb.Append("Modding API: ").Append(ModHooks.ModVersion).Append('\n');
            sb.Append("Unity: ").Append(Application.unityVersion).Append("   platform ").Append(Application.platform)
              .Append("   screen ").Append(Screen.width).Append('x').Append(Screen.height).Append('\n');
            sb.Append("persistentDataPath: ").Append(Application.persistentDataPath).Append('\n');
            sb.Append("Realtime since startup: ").Append(F(Time.realtimeSinceStartup)).Append(" s\n");
        }

        private static void Settings(StringBuilder sb)
        {
            sb.Append(JsonConvert.SerializeObject(BilewaterMod.GS, Formatting.Indented)).Append('\n');
            sb.Append("Default pack path: ").Append(BilewaterMod.DefaultPackPath()).Append('\n');
        }

        private static void PackSummary(StringBuilder sb)
        {
            LoadedPack p = BilewaterMod.Pack;
            if (p == null) { sb.Append("No pack loaded.\n"); return; }
            sb.Append("Root: ").Append(p.Root).Append('\n');
            sb.Append("Ok: ").Append(p.Ok).Append("   PackOk: ").Append(BilewaterMod.PackOk).Append("   maggot colliders: ").Append(p.HasMaggots).Append('\n');
            if (p.Manifest != null)
            {
                sb.Append("Format: ").Append(p.Manifest.Format).Append("   source: ").Append(p.Manifest.Source)
                  .Append("   generator: ").Append(p.Manifest.Generator).Append('\n');
                sb.Append("Manifest scenes (").Append(p.Manifest.Scenes != null ? p.Manifest.Scenes.Count : 0).Append("): ");
                if (p.Manifest.Scenes != null) sb.Append(string.Join(", ", p.Manifest.Scenes.ToArray()));
                sb.Append('\n');
                if (p.Manifest.Music != null)
                    foreach (KeyValuePair<string, string> kv in p.Manifest.Music)
                        sb.Append("Music '").Append(kv.Key).Append("' = ").Append(kv.Value)
                          .Append(p.ResolveMusic(kv.Key, null) != null ? "  (found)" : "  (MISSING)").Append('\n');
            }
            sb.Append("Valid levels: ").Append(p.Levels.Count).Append('\n');
            foreach (LevelData l in p.Levels)
            {
                int[] roles = RoleCounts(l);
                int waves = 0;
                foreach (EnemySpawn es in l.Enemies) if (es != null && es.Wave >= 0) waves++;
                sb.Append("  ").Append(l.Name).Append("  ").Append(F(l.Width)).Append('x').Append(F(l.Height))
                  .Append("  sprites ").Append(l.Sprites.Count)
                  .Append("  colliders T").Append(roles[0]).Append(" S").Append(roles[1]).Append(" D").Append(roles[2])
                  .Append(" M").Append(roles[3]).Append(" W").Append(roles[4]).Append(" C").Append(roles[5]).Append(" other").Append(roles[6])
                  .Append(" trigT").Append(roles[7])
                  .Append("  gates ").Append(l.Gates.Count)
                  .Append("  enemies ").Append(l.Enemies.Count).Append(waves > 0 ? " (" + waves + " in waves)" : "")
                  .Append(l.Boss != null ? "  boss " + l.Boss.Type : "")
                  .Append(string.IsNullOrEmpty(l.Music) ? "" : "  music " + l.Music).Append('\n');
            }
            sb.Append("Errors (").Append(p.Errors.Count).Append("):\n");
            foreach (string e in p.Errors) sb.Append("  ").Append(e).Append('\n');
            sb.Append("Warnings (").Append(p.Warnings.Count).Append("):\n");
            foreach (string w in p.Warnings) sb.Append("  ").Append(w).Append('\n');
        }

        /// <summary>terrain, spikes, damage, maggot, water, camera, other, terrain triggers.</summary>
        private static int[] RoleCounts(LevelData l)
        {
            int[] r = new int[8];
            foreach (ColliderData cd in l.Colliders)
            {
                if (cd == null) continue;
                switch (cd.Role)
                {
                    case ColliderRole.Terrain: if (cd.Trigger) r[7]++; else r[0]++; break;
                    case ColliderRole.Spikes: r[1]++; break;
                    case ColliderRole.Damage: r[2]++; break;
                    case ColliderRole.MaggotWater: r[3]++; break;
                    case ColliderRole.Water: r[4]++; break;
                    case ColliderRole.CameraLock: r[5]++; break;
                    default: r[6]++; break;
                }
            }
            return r;
        }

        private static void EnemyTypes(StringBuilder sb)
        {
            LoadedPack p = BilewaterMod.Pack;
            if (p == null) return;
            SortedDictionary<string, int> counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (LevelData l in p.Levels)
            {
                foreach (EnemySpawn es in l.Enemies) Count(counts, es);
                Count(counts, l.Boss);
            }
            foreach (KeyValuePair<string, int> kv in counts)
            {
                bool known = false;
                try { known = EnemyRegistry.Has(kv.Key); } catch (Exception) { }
                bool actor = false;
                try { actor = p.Root != null && Directory.Exists(Path.Combine(Path.Combine(p.Root, "actors"), EnemyRegistry.StripSuffix(kv.Key))); }
                catch (Exception) { }
                sb.Append("  ").Append(kv.Key).Append("  x").Append(kv.Value)
                  .Append(known ? "  registered" : "  NOT REGISTERED (not spawned)")
                  .Append(actor ? "  actor folder found" : "  no actor folder with this name").Append('\n');
            }
        }

        private static void Count(SortedDictionary<string, int> d, EnemySpawn es)
        {
            if (es == null || string.IsNullOrEmpty(es.Type)) return;
            int n;
            d.TryGetValue(es.Type, out n);
            d[es.Type] = n + 1;
        }

        private static void GatePlanDump(StringBuilder sb)
        {
            WorldPlan plan = BilewaterMod.Plan;
            if (plan == null) { sb.Append("No world plan.\n"); return; }
            sb.Append("Entry: ").Append(plan.EntryHkScene).Append(" / ").Append(plan.EntryGateObject).Append("   Ok: ").Append(plan.Ok).Append('\n');
            sb.Append("Problems (").Append(plan.Problems.Count).Append("):\n");
            foreach (string pr in plan.Problems) sb.Append("  ").Append(pr).Append('\n');
            foreach (ScenePlan sp in plan.Scenes)
            {
                sb.Append(sp.HkScene).Append(CustomSceneLoader.IsCustom(sp.HkScene) ? "" : "  (NOT REGISTERED)").Append('\n');
                foreach (GatePlan gp in sp.Gates) AppendGate(sb, "  ", gp);
            }
        }

        private static void AppendGate(StringBuilder sb, string indent, GatePlan gp)
        {
            GateData g = gp.Gate;
            sb.Append(indent).Append(gp.ObjectName).Append("  ").Append(gp.Kind).Append('/').Append(gp.Position);
            if (g != null)
                sb.Append("  pack '").Append(g.Name).Append("' at ").Append(F(g.X)).Append(',').Append(F(g.Y))
                  .Append(" size ").Append(F(g.W)).Append('x').Append(F(g.H))
                  .Append("  pack target ").Append(g.TargetScene ?? "-").Append('/').Append(g.EntryPoint ?? "-");
            sb.Append("  => ").Append(gp.TargetScene ?? "(none)").Append(" / ").Append(gp.TargetEntry ?? "(none)").Append('\n');
        }

        private static void Door(StringBuilder sb)
        {
            GlobalSettings gs = BilewaterMod.GS;
            sb.Append("CustomSceneLoader.Ready: ").Append(CustomSceneLoader.Ready).Append("   rooms registered: ").Append(CustomSceneLoader.Scenes.Count).Append('\n');
            sb.Append("WaterwaysEntrance.Enabled: ").Append(WaterwaysEntrance.Enabled).Append("   target: ")
              .Append(WaterwaysEntrance.TargetScene).Append(" / ").Append(WaterwaysEntrance.TargetEntry).Append('\n');
            sb.Append("Waterways scene: ").Append(gs.WaterwaysScene).Append("   settings door X/Y: ").Append(F(gs.WaterwaysDoorX)).Append(", ").Append(F(gs.WaterwaysDoorY))
              .Append(float.IsNaN(gs.WaterwaysDoorX) || float.IsNaN(gs.WaterwaysDoorY) ? "  (auto)" : "  (from settings)").Append('\n');
            sb.Append("Door floor point this session: ").Append(WaterwaysEntrance.KnownFloorPoint.HasValue ? V(WaterwaysEntrance.KnownFloorPoint.Value) : "not placed yet (visit " + gs.WaterwaysScene + ")").Append('\n');
            if (WaterwaysEntrance.KnownDoorCentre.HasValue) sb.Append("Door centre: ").Append(V(WaterwaysEntrance.KnownDoorCentre.Value)).Append('\n');
            sb.Append("How it was found: see the \"Bilewater door in\" log lines below (the [method] in brackets).\n");
            Scene ww = UnityEngine.SceneManagement.SceneManager.GetSceneByName(gs.WaterwaysScene);
            if (ww.IsValid() && ww.isLoaded)
            {
                bool present = false;
                foreach (GameObject r in ww.GetRootGameObjects()) if (r != null && r.name == WaterwaysEntrance.DoorName) { present = true; sb.Append("Door object present at ").Append(V(r.transform.position)).Append('\n'); }
                if (!present) sb.Append("Waterways scene loaded but no door object!\n");
                foreach (TransitionPoint tp in UnityEngine.Object.FindObjectsOfType<TransitionPoint>())
                    if (tp != null && tp.gameObject.scene == ww)
                        sb.Append("  vanilla gate ").Append(tp.gameObject.name).Append(" at ").Append(V(tp.transform.position)).Append(tp.isADoor ? " (door)" : "").Append('\n');
            }
        }

        private static void HeroState(StringBuilder sb)
        {
            GameManager gm = GameManager.instance;
            HeroController h = HeroController.instance;
            if (gm != null)
                sb.Append("Scene: ").Append(gm.sceneName).Append("   entry gate: ").Append(gm.entryGateName)
                  .Append("   state: ").Append(gm.gameState).Append("   in transition: ").Append(gm.IsInSceneTransition).Append('\n');
            sb.Append("Active Unity scene: ").Append(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name)
              .Append("   loaded scenes: ").Append(UnityEngine.SceneManagement.SceneManager.sceneCount).Append('\n');
            if (h == null) { sb.Append("No hero.\n"); return; }
            Vector2 p = h.transform.position;
            sb.Append("Hero world: ").Append(V(p));
            RoomBuilder.Room room = RoomBuilder.Current;
            if (room != null && room.Root != null) sb.Append("   pack: ").Append(V(p - (Vector2)room.Root.position));
            sb.Append('\n');
            HeroControllerStates st = h.cState;
            sb.Append("onGround ").Append(st.onGround).Append("  dead ").Append(st.dead).Append("  hazardDeath ").Append(st.hazardDeath)
              .Append("  transitioning ").Append(st.transitioning).Append("  controlRelinquished ").Append(h.controlReqlinquished)
              .Append("  acceptingInput ").Append(h.acceptingInput).Append("  facingRight ").Append(st.facingRight).Append('\n');
            PlayerData pd = PlayerData.instance;
            if (pd != null)
                sb.Append("health ").Append(pd.health).Append('/').Append(pd.maxHealth).Append("  MP ").Append(pd.MPCharge)
                  .Append("  hazard respawn ").Append(V(pd.hazardRespawnLocation)).Append("  respawnScene ").Append(pd.respawnScene)
                  .Append("  shadeScene ").Append(pd.shadeScene).Append('\n');
            sb.Append("Maggoted: ").Append(MaggotWater.Maggoted).Append("   debug invincibility: ").Append(DiagInvincible.On).Append('\n');
            Camera cam = DiagOverlay.MainCam != null ? DiagOverlay.MainCam : (GameCameras.instance != null ? GameCameras.instance.mainCamera : null);
            if (cam != null) sb.Append("Camera: ").Append(V(cam.transform.position)).Append(" z ").Append(F(cam.transform.position.z))
                                .Append(cam.orthographic ? " ortho" : " fov " + F(cam.fieldOfView)).Append('\n');
        }

        private static void CurrentRoom(StringBuilder sb)
        {
            RoomBuilder.Room room = RoomBuilder.Current;
            if (room == null || !room.Alive) { sb.Append("Not in a built Bilewater room.\n"); return; }
            LevelData l = room.Level;
            sb.Append(room.HkScene).Append("  (pack ").Append(l.Name).Append(")  bounds ").Append(room.Bounds)
              .Append("  root at ").Append(V(room.Root.position)).Append('\n');
            int[] roles = RoleCounts(l);
            sb.Append("Pack colliders: terrain ").Append(roles[0]).Append(", spikes ").Append(roles[1]).Append(", damage ").Append(roles[2])
              .Append(", maggot ").Append(roles[3]).Append(", water ").Append(roles[4]).Append(", camera ").Append(roles[5])
              .Append(", other ").Append(roles[6]).Append(", terrain triggers (ignored) ").Append(roles[7]).Append('\n');
            int solid = 0, trig = 0, other = 0;
            foreach (Collider2D c in room.Root.GetComponentsInChildren<Collider2D>(true))
            {
                if (c.gameObject.layer == Hazards.TerrainLayer && !c.isTrigger) solid++;
                else if (c.isTrigger) trig++;
                else other++;
            }
            sb.Append("Built colliders under the room root: solid terrain ").Append(solid).Append(", triggers ").Append(trig).Append(", other ").Append(other).Append('\n');
            Transform spr = room.Root.Find("Sprites");
            sb.Append("Sprites: built ").Append(spr != null ? spr.childCount : -1).Append(" of ").Append(l.Sprites.Count).Append('\n');
            sb.Append("Springs: ").Append(room.Springs.Count);
            foreach (Vector2 s in room.Springs) sb.Append(' ').Append(V(s));
            sb.Append("\nMaggot regions: ").Append(room.Maggot.Count).Append("   water regions: ").Append(room.Water.Count)
              .Append("   hazard boxes: ").Append(room.HazardBoxes.Count).Append('\n');
            sb.Append("Gates (").Append(room.Gates.Count).Append("):\n");
            foreach (BuiltGate bg in room.Gates)
            {
                if (bg == null || bg.Plan == null) continue;
                AppendGate(sb, "  ", bg.Plan);
                sb.Append("    object ").Append(bg.Go != null ? V(bg.Go.transform.position) : "MISSING")
                  .Append(bg.Trigger != null ? "  trigger " + (bg.Trigger.enabled ? "on" : "off") + " size " + V(bg.Trigger.size) : "")
                  .Append(bg.Door != null ? "  door (UP) " + (bg.Door.enabled ? "on" : "off") : "")
                  .Append(bg.ArenaSeal != null ? "  ARENA SEALED" : "");
                if (bg.Point != null)
                {
                    sb.Append("  entryOffset ").Append(V(bg.Point.entryOffset));
                    if (bg.Point.respawnMarker != null) sb.Append("  respawn ").Append(V(bg.Point.respawnMarker.transform.position));
                }
                sb.Append('\n');
            }
            sb.Append("Root objects of the scene: ");
            if (room.Scene.IsValid())
            {
                GameObject[] roots = room.Scene.GetRootGameObjects();
                sb.Append(roots.Length).Append('\n');
                foreach (GameObject r in roots) sb.Append("  ").Append(r.name).Append(r.activeSelf ? "" : " (inactive)").Append('\n');
            }
            else sb.Append("scene invalid\n");
            EnemyBase[] all = UnityEngine.Object.FindObjectsOfType<EnemyBase>();
            sb.Append("Enemies alive in the scene (").Append(all.Length).Append("; ").Append(room.Enemies.Count).Append(" spawned at build):\n");
            foreach (EnemyBase e in all)
            {
                if (e == null) continue;
                sb.Append("  ").Append(DiagOverlay.EnemyText(e)).Append("  class ").Append(e.GetType().Name)
                  .Append("  at ").Append(V(e.transform.position));
                if (e.Box != null) sb.Append("  box ").Append(V(e.Box.size));
                if (e.Body != null) sb.Append("  vel ").Append(V(e.Body.velocity));
                sb.Append("  id ").Append(e.PersistId).Append('\n');
            }
            int skipped = 0;
            foreach (EnemySpawn es in l.Enemies)
                if (es != null && es.Wave < 0 && !string.IsNullOrEmpty(es.Type) && !EnemyRegistry.Has(es.Type)) skipped++;
            if (skipped > 0) sb.Append("Pack enemies of this room with an unregistered type (not spawned): ").Append(skipped).Append('\n');
        }

        private static void Save(StringBuilder sb)
        {
            SaveData ls = BilewaterMod.LS;
            if (ls == null) { sb.Append("none\n"); return; }
            sb.Append("visitedTitle ").Append(ls.visitedTitle).Append("  gauntletDone ").Append(ls.gauntletDone)
              .Append("  groalDefeated ").Append(ls.groalDefeated).Append("  rewardTaken ").Append(ls.rewardTaken).Append('\n');
            sb.Append("killedEnemies ").Append(ls.killedEnemies != null ? ls.killedEnemies.Count : 0)
              .Append("  visitedRooms ").Append(ls.visitedRooms != null ? ls.visitedRooms.Count : 0).Append('\n');
        }

        private static void Mods(StringBuilder sb)
        {
            if (ModHooks.LoadedModsWithVersions == null) return;
            foreach (KeyValuePair<string, string> kv in ModHooks.LoadedModsWithVersions)
                sb.Append("  ").Append(kv.Key).Append(' ').Append(kv.Value).Append('\n');
        }

        private static void RecentLog(StringBuilder sb)
        {
            string path = Path.Combine(Application.persistentDataPath, "ModLog.txt");
            if (!File.Exists(path)) { sb.Append("ModLog.txt not found at ").Append(path).Append('\n'); return; }
            string text;
            // The API keeps ModLog.txt open with FileShare.ReadWrite (Logger.InitializeFileStream) and AutoFlush.
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long start = Math.Max(0L, fs.Length - LogTailBytes);
                fs.Seek(start, SeekOrigin.Begin);
                using (StreamReader r = new StreamReader(fs, Encoding.UTF8)) text = r.ReadToEnd();
            }
            string[] lines = text.Split('\n');
            List<string> keep = new List<string>();
            List<string> doorLines = new List<string>();
            foreach (string raw in lines)
            {
                string line = raw.TrimEnd('\r');
                if (line.IndexOf("[Bilewater]", StringComparison.Ordinal) < 0) continue;
                if (line.IndexOf("Bilewater door in", StringComparison.Ordinal) >= 0 || line.IndexOf("place found for the Bilewater door", StringComparison.Ordinal) >= 0)
                    doorLines.Add(line);
                bool important = line.IndexOf("WARN", StringComparison.Ordinal) >= 0 || line.IndexOf("ERROR", StringComparison.Ordinal) >= 0
                                 || line.IndexOf("Exception", StringComparison.Ordinal) >= 0 || line.IndexOf("Built BW_", StringComparison.Ordinal) >= 0
                                 || line.IndexOf("Pack OK", StringComparison.Ordinal) >= 0 || line.IndexOf("Debug warp", StringComparison.Ordinal) >= 0
                                 || line.IndexOf("Door ->", StringComparison.Ordinal) >= 0 || line.IndexOf("ready", StringComparison.Ordinal) >= 0;
                if (important) keep.Add(line);
            }
            sb.Append("Door placement lines:\n");
            foreach (string d in doorLines) sb.Append("  ").Append(d).Append('\n');
            int from = Math.Max(0, keep.Count - MaxLogLines);
            sb.Append("Warnings/errors and key events (last ").Append(keep.Count - from).Append(" of ").Append(keep.Count).Append(" in the last ")
              .Append(LogTailBytes / 1024).Append(" KB):\n");
            for (int i = from; i < keep.Count; i++) sb.Append("  ").Append(keep[i]).Append('\n');
        }
    }
}
