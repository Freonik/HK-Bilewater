// F6: collider / gate / enemy overlay.
//
// Drawing: GL lines from a Camera.onPostRender callback for the main camera (GameCameras.mainCamera), with the
// camera's own projection and view matrices, so the lines sit exactly on the world (the main camera is a
// perspective camera; the z = 0 plane is where the colliders are). Chosen over LineRenderers because:
// - nothing is created in the scene (no GameObjects to clean up on scene changes, no risk of the lines colliding,
//   being found by FindObjectsOfType, unloaded with the scene or saved),
// - per frame it only walks a prebuilt struct array and issues GL calls: no managed allocation,
// - the callback is subscribed only while the overlay is visible and DebugTools is on.
// The static geometry (pack colliders by role, room bounds, springs) is converted once per room into a Seg[];
// gates, seals, respawn points, enemies and the hero are read live each frame from the built objects (struct
// bounds, no allocation). The enemy list is refreshed every 0.5 s (FindObjectsOfType allocates, so not per frame)
// to include gauntlet/boss enemies spawned after the room was built.
// The HUD camera renders after the main camera, so the HUD stays on top of the lines.
using System;
using System.Collections.Generic;
using Bilewater.Actors;
using Bilewater.Core;
using Bilewater.Pack;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bilewater.World.Diag
{
    internal static class DiagOverlay
    {
        public struct Seg
        {
            public Vector3 A, B;
            public Color C;
        }

        public class Label
        {
            public Vector3 Pos;
            public string Text;
            public Color Color;
        }

        public class EnemyInfo
        {
            public EnemyBase E;
            public int LastHp = int.MinValue;
            public bool LastDead;
            public string Text;
        }

        // ---- colours (legend in docs/DEBUG.md) ----
        public static readonly Color CTerrain = new Color(1f, 1f, 1f, 0.9f);
        public static readonly Color CTerrainTrigger = new Color(0.5f, 0.5f, 0.5f, 0.6f);
        public static readonly Color CSpikes = new Color(1f, 0.15f, 0.15f, 1f);
        public static readonly Color CDamage = new Color(1f, 0.55f, 0f, 1f);
        public static readonly Color CMaggot = new Color(0.65f, 1f, 0.1f, 1f);
        public static readonly Color CWater = new Color(0.2f, 0.85f, 1f, 1f);
        public static readonly Color CCamera = new Color(1f, 0.3f, 1f, 0.7f);
        public static readonly Color COther = new Color(0.45f, 0.45f, 0.45f, 0.5f);
        public static readonly Color CBounds = new Color(1f, 1f, 0.4f, 0.45f);
        public static readonly Color CSpring = new Color(0.4f, 1f, 0.9f, 1f);
        public static readonly Color CGateInternal = new Color(0.3f, 0.55f, 1f, 1f);
        public static readonly Color CGateEntry = new Color(1f, 0.9f, 0.1f, 1f);
        public static readonly Color CGateSealed = new Color(0.7f, 0.3f, 0.9f, 1f);
        public static readonly Color CGateDisabled = new Color(0.6f, 0.2f, 0.2f, 1f);
        public static readonly Color CSeal = new Color(1f, 0.25f, 0.6f, 1f);
        public static readonly Color CRespawn = new Color(0.2f, 1f, 0.3f, 1f);
        public static readonly Color CHeroRespawn = new Color(0.1f, 1f, 0.1f, 1f);
        public static readonly Color CEnemy = new Color(1f, 0.35f, 0.2f, 1f);
        public static readonly Color CEnemyInvuln = new Color(1f, 1f, 1f, 1f);
        public static readonly Color CEnemyDead = new Color(0.5f, 0.5f, 0.5f, 0.8f);
        public static readonly Color CHero = new Color(0.3f, 1f, 0.5f, 1f);
        public static readonly Color CDoor = new Color(1f, 0.9f, 0.1f, 1f);

        public static bool Visible { get; private set; }

        // ---- per-room cache ----
        private static RoomBuilder.Room cachedRoom;
        private static string cachedScene;
        private static Seg[] segs = new Seg[0];
        public static readonly List<Label> GateLabels = new List<Label>();
        public static readonly List<EnemyInfo> Enemies = new List<EnemyInfo>();
        public static int NTerrain, NSpikes, NDamage, NMaggot, NWater, NCamera, NOther, NTerrainTrigger;
        private static float nextEnemyRefresh;

        // ---- rendering ----
        private static Material mat;
        private static bool matFailed;
        private static Camera.CameraCallback postRender;
        public static Camera MainCam;
        private static Collider2D heroCol;
        private static HeroController heroColOwner;

        /// <summary>0 = world space in the main camera's post-render (default); 1 = screen space from OnGUI;
        /// 2 = screen space with Y flipped. Fallbacks in case a graphics API places the post-render lines wrongly
        /// (cycled with Shift+F6, see docs/DEBUG.md).</summary>
        public static int Mode { get; private set; }
        public static readonly string[] ModeNames = { "camera post-render", "screen space (OnGUI)", "screen space, Y flipped" };

        public static void SetVisible(bool v)
        {
            if (postRender == null) postRender = OnPostRender;
            Camera.onPostRender -= postRender;
            Visible = v;
            if (v && Mode == 0) Camera.onPostRender += postRender;
        }

        public static void CycleMode()
        {
            Mode = (Mode + 1) % 3;
            SetVisible(Visible);
        }

        /// <summary>Per-frame bookkeeping from the host's Update (only while visible).</summary>
        public static void Upkeep()
        {
            if (MainCam == null)
            {
                GameCameras gc = GameCameras.instance;
                if (gc != null) MainCam = gc.mainCamera;
            }
            RoomBuilder.Room room = RoomBuilder.Current;
            if (room != null && !room.Alive) room = null;
            string scene = GameManager.instance != null ? GameManager.instance.sceneName : null;
            if (!ReferenceEquals(room, cachedRoom) || scene != cachedScene)
            {
                cachedRoom = room;
                cachedScene = scene;
                Rebuild(room);
                nextEnemyRefresh = 0f;
            }
            if (Time.unscaledTime >= nextEnemyRefresh)
            {
                nextEnemyRefresh = Time.unscaledTime + 0.5f;
                RefreshEnemies(room);
            }
            for (int i = 0; i < Enemies.Count; i++)
            {
                EnemyInfo ei = Enemies[i];
                if (ei.E == null) continue;
                if (ei.E.Hp != ei.LastHp || ei.E.Dead != ei.LastDead || ei.Text == null)
                {
                    ei.LastHp = ei.E.Hp;
                    ei.LastDead = ei.E.Dead;
                    ei.Text = EnemyText(ei.E);
                }
            }
            HeroController hero = HeroController.instance;
            if (hero != heroColOwner)
            {
                heroColOwner = hero;
                heroCol = hero != null ? hero.GetComponent<Collider2D>() : null;
            }
        }

        public static string EnemyText(EnemyBase e)
        {
            string type = e.Spawn != null && !string.IsNullOrEmpty(e.Spawn.Type) ? e.Spawn.Type : e.gameObject.name;
            string s = type + "  " + (e.Dead ? "DEAD" : "HP " + e.Hp + "/" + e.MaxHp);
            if (e.Invulnerable) s += " inv";
            if (e.Spawn != null && e.Spawn.Wave >= 0) s += " w" + e.Spawn.Wave;
            if (e.Anim != null && e.Anim.Actor != null && e.Anim.Actor.IsPlaceholder) s += " [placeholder art]";
            return s;
        }

        private static void RefreshEnemies(RoomBuilder.Room room)
        {
            Enemies.Clear();
            if (room == null) return;
            EnemyBase[] all = UnityEngine.Object.FindObjectsOfType<EnemyBase>();
            for (int i = 0; i < all.Length; i++)
            {
                EnemyBase e = all[i];
                if (e == null || e.gameObject.scene != room.Scene && e.gameObject.scene.name != "DontDestroyOnLoad") continue;
                Enemies.Add(new EnemyInfo { E = e });
            }
        }

        private static void Rebuild(RoomBuilder.Room room)
        {
            List<Seg> list = new List<Seg>();
            GateLabels.Clear();
            NTerrain = NSpikes = NDamage = NMaggot = NWater = NCamera = NOther = NTerrainTrigger = 0;
            if (room != null && room.Level != null)
            {
                Vector3 o = room.Root != null ? room.Root.position : Vector3.zero;
                Rect b = room.Bounds;
                AddBox(list, new Vector2(b.xMin, b.yMin) + (Vector2)o, new Vector2(b.xMax, b.yMax) + (Vector2)o, CBounds);
                foreach (ColliderData cd in room.Level.Colliders)
                {
                    if (cd == null || cd.Points == null || cd.Points.Count < 2) continue;
                    Color c;
                    switch (cd.Role)
                    {
                        case ColliderRole.Terrain:
                            if (cd.Trigger) { c = CTerrainTrigger; NTerrainTrigger++; } else { c = CTerrain; NTerrain++; }
                            break;
                        case ColliderRole.Spikes: c = CSpikes; NSpikes++; break;
                        case ColliderRole.Damage: c = CDamage; NDamage++; break;
                        case ColliderRole.MaggotWater: c = CMaggot; NMaggot++; break;
                        case ColliderRole.Water: c = CWater; NWater++; break;
                        case ColliderRole.CameraLock:
                            {
                                NCamera++;
                                float[] bb = Geometry.Bounds(cd.Points);
                                if (bb != null) AddBox(list, new Vector2(bb[0], bb[1]) + (Vector2)o, new Vector2(bb[2], bb[3]) + (Vector2)o, CCamera);
                                continue;
                            }
                        default: c = COther; NOther++; break;
                    }
                    int n = cd.Points.Count;
                    bool closed = cd.Shape == "poly";
                    for (int i = 0; i < n - 1 || (closed && i < n); i++)
                    {
                        float[] p = cd.Points[i], q = cd.Points[(i + 1) % n];
                        if (p == null || q == null || p.Length < 2 || q.Length < 2) continue;
                        list.Add(new Seg { A = new Vector3(p[0], p[1], 0f) + o, B = new Vector3(q[0], q[1], 0f) + o, C = c });
                    }
                }
                foreach (Vector2 s in room.Springs)
                {
                    AddBox(list, s - new Vector2(2f, 3f), s + new Vector2(2f, 3f), CSpring);
                    AddCross(list, s, 0.5f, CSpring);
                }
                foreach (BuiltGate bg in room.Gates)
                {
                    if (bg == null || bg.Plan == null || bg.Plan.Gate == null) continue;
                    GatePlan gp = bg.Plan;
                    string text = gp.ObjectName + " [" + gp.Kind + "/" + gp.Position + "]\n";
                    if (gp.Kind == GateKind.Sealed)
                        text += "SEALED (pack: " + (gp.Gate.TargetScene ?? "-") + "/" + (gp.Gate.EntryPoint ?? "-") + ")";
                    else
                        text += "-> " + gp.TargetScene + " / " + gp.TargetEntry;
                    GateLabels.Add(new Label
                    {
                        Pos = new Vector3(gp.Gate.X, gp.Gate.Y + Mathf.Max(1f, gp.Gate.H * 0.5f) + 0.3f, 0f),
                        Text = text,
                        Color = gp.Kind == GateKind.Sealed ? CGateSealed : gp.Kind == GateKind.Entry ? CGateEntry : CGateInternal
                    });
                }
            }
            segs = list.ToArray();
        }

        private static void AddBox(List<Seg> list, Vector2 min, Vector2 max, Color c)
        {
            Vector3 a = new Vector3(min.x, min.y), b = new Vector3(max.x, min.y), d = new Vector3(max.x, max.y), e = new Vector3(min.x, max.y);
            list.Add(new Seg { A = a, B = b, C = c });
            list.Add(new Seg { A = b, B = d, C = c });
            list.Add(new Seg { A = d, B = e, C = c });
            list.Add(new Seg { A = e, B = a, C = c });
        }

        private static void AddCross(List<Seg> list, Vector2 p, float r, Color c)
        {
            list.Add(new Seg { A = new Vector3(p.x - r, p.y - r), B = new Vector3(p.x + r, p.y + r), C = c });
            list.Add(new Seg { A = new Vector3(p.x - r, p.y + r), B = new Vector3(p.x + r, p.y - r), C = c });
        }

        // =====================================================================================
        // GL drawing (main camera post-render). No allocation in here.
        // =====================================================================================

        private static bool EnsureMaterial()
        {
            if (mat != null) return true;
            if (matFailed) return false;
            Shader sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            if (sh == null)
            {
                matFailed = true;
                Log.Warn("Debug overlay: no line shader found; only labels are shown.");
                return false;
            }
            mat = new Material(sh);
            mat.hideFlags = HideFlags.HideAndDontSave | HideFlags.DontUnloadUnusedAsset;
            if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty("_Cull")) mat.SetInt("_Cull", (int)CullMode.Off);
            if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 0);
            if (mat.HasProperty("_ZTest")) mat.SetInt("_ZTest", (int)CompareFunction.Always);
            return true;
        }

        private static float px; // world units per screen pixel at z = 0 (second pass for 2 px lines)
        private static bool screenSpace, flipY;
        private static float screenH;
        private static Camera drawCam;

        private static void OnPostRender(Camera cam)
        {
            if (!Visible || cam == null || cam != MainCam) return;
            bool begun = false, pushed = false;
            try
            {
                if (!DebugTools.Active || Mode != 0 || !EnsureMaterial()) return;
                screenSpace = false;
                drawCam = cam;
                if (cam.orthographic) px = 2f * cam.orthographicSize / Mathf.Max(1, Screen.height);
                else px = 2f * Mathf.Abs(cam.transform.position.z) * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height);
                mat.SetPass(0);
                GL.PushMatrix();
                pushed = true;
                GL.LoadProjectionMatrix(cam.projectionMatrix);
                GL.modelview = cam.worldToCameraMatrix;
                GL.Begin(GL.LINES);
                begun = true;
                Seg[] s = segs;
                for (int i = 0; i < s.Length; i++) Line(s[i].A, s[i].B, s[i].C);
                DrawDynamic();
            }
            catch (Exception e) { DiagLog.Error("overlay draw", e); }
            finally
            {
                if (begun) GL.End();
                if (pushed) GL.PopMatrix();
            }
        }

        /// <summary>Screen-space fallback, called from OnGUI on Repaint (Mode 1 or 2).</summary>
        public static void DrawScreen()
        {
            Camera cam = MainCam;
            if (!Visible || Mode == 0 || cam == null || !EnsureMaterial()) return;
            bool begun = false, pushed = false;
            try
            {
                screenSpace = true;
                flipY = Mode == 2;
                screenH = Screen.height;
                drawCam = cam;
                mat.SetPass(0);
                GL.PushMatrix();
                pushed = true;
                GL.LoadPixelMatrix();
                GL.Begin(GL.LINES);
                begun = true;
                Seg[] s = segs;
                for (int i = 0; i < s.Length; i++) Line(s[i].A, s[i].B, s[i].C);
                DrawDynamic();
            }
            catch (Exception e) { DiagLog.Error("overlay draw (screen)", e); }
            finally
            {
                if (begun) GL.End();
                if (pushed) GL.PopMatrix();
            }
        }

        private static Vector3 Project(Vector3 w)
        {
            Vector3 s = drawCam.WorldToScreenPoint(w);
            return new Vector3(s.x, flipY ? screenH - s.y : s.y, 0f);
        }

        private static void Line(Vector3 a, Vector3 b, Color c)
        {
            Vector3 d;
            if (screenSpace)
            {
                a = Project(a);
                b = Project(b);
                d = new Vector3(1f, 1f, 0f);
            }
            else d = new Vector3(px, px, 0f);
            GL.Color(c);
            GL.Vertex(a);
            GL.Vertex(b);
            GL.Vertex(a + d);
            GL.Vertex(b + d);
        }

        private static void Box(Vector2 min, Vector2 max, Color c)
        {
            Vector3 a = new Vector3(min.x, min.y), b = new Vector3(max.x, min.y), d = new Vector3(max.x, max.y), e = new Vector3(min.x, max.y);
            Line(a, b, c); Line(b, d, c); Line(d, e, c); Line(e, a, c);
        }

        private static void Cross(Vector2 p, float r, Color c)
        {
            Line(new Vector3(p.x - r, p.y - r), new Vector3(p.x + r, p.y + r), c);
            Line(new Vector3(p.x - r, p.y + r), new Vector3(p.x + r, p.y - r), c);
        }

        private static void Diamond(Vector2 p, float r, Color c)
        {
            Vector3 t = new Vector3(p.x, p.y + r), rr = new Vector3(p.x + r, p.y), bo = new Vector3(p.x, p.y - r), l = new Vector3(p.x - r, p.y);
            Line(t, rr, c); Line(rr, bo, c); Line(bo, l, c); Line(l, t, c);
        }

        private static void DrawDynamic()
        {
            RoomBuilder.Room room = cachedRoom;
            if (room != null && room.Alive)
            {
                for (int i = 0; i < room.Gates.Count; i++)
                {
                    BuiltGate bg = room.Gates[i];
                    if (bg == null || bg.Plan == null || bg.Plan.Gate == null || bg.Go == null) continue;
                    GateData g = bg.Plan.Gate;
                    Vector2 c = bg.Go.transform.position;
                    Color col = bg.Plan.Kind == GateKind.Sealed ? CGateSealed : bg.Plan.Kind == GateKind.Entry ? CGateEntry : CGateInternal;
                    if (bg.Trigger != null)
                    {
                        Vector2 h = bg.Trigger.size * 0.5f;
                        Box(c - h, c + h, bg.Trigger.enabled ? col : CGateDisabled);
                    }
                    else if (bg.Door != null)
                    {
                        Vector2 h = bg.Door.HalfSize;
                        Box(c - h, c + h, bg.Door.enabled ? col : CGateDisabled);
                        Diamond(c, 0.4f, col);
                    }
                    else
                    {
                        Vector2 h = new Vector2(Mathf.Max(0.2f, g.W), Mathf.Max(0.2f, g.H)) * 0.5f;
                        Box(c - h, c + h, col);
                        Line(c - h, c + h, col);
                        Line(new Vector2(c.x - h.x, c.y + h.y), new Vector2(c.x + h.x, c.y - h.y), col);
                    }
                    if (bg.ArenaSeal != null)
                    {
                        Vector2 sc = bg.ArenaSeal.transform.position;
                        Vector2 sh = new Vector2(Mathf.Max(1f, g.W) + 1f, Mathf.Max(1f, g.H) + 1f) * 0.5f;
                        Box(sc - sh, sc + sh, CSeal);
                    }
                    if (bg.Point != null && bg.Point.respawnMarker != null)
                    {
                        Vector2 rp = bg.Point.respawnMarker.transform.position;
                        Cross(rp, 0.35f, CRespawn);
                        Line(c, rp, new Color(CRespawn.r, CRespawn.g, CRespawn.b, 0.35f));
                    }
                }
                for (int i = 0; i < Enemies.Count; i++)
                {
                    EnemyBase e = Enemies[i].E;
                    if (e == null || e.Box == null) continue;
                    Bounds bb = e.Box.bounds;
                    Box(bb.min, bb.max, e.Dead ? CEnemyDead : e.Invulnerable ? CEnemyInvuln : CEnemy);
                }
            }
            else if (WaterwaysEntrance.KnownDoorCentre.HasValue && GameManager.instance != null
                     && GameManager.instance.sceneName == BilewaterMod.GS.WaterwaysScene)
            {
                Vector2 d = WaterwaysEntrance.KnownDoorCentre.Value;
                Box(d - new Vector2(1.2f, 2.2f), d + new Vector2(1.2f, 2.2f), CDoor);
                Cross(WaterwaysEntrance.KnownFloorPoint.Value, 0.4f, CDoor);
            }

            HeroController hero = HeroController.instance;
            if (hero != null)
            {
                if (heroCol != null && heroColOwner == hero)
                {
                    Bounds hb = heroCol.bounds;
                    Box(hb.min, hb.max, CHero);
                }
                PlayerData pd = PlayerData.instance;
                if (pd != null && room != null) Diamond(pd.hazardRespawnLocation, 0.5f, CHeroRespawn);
            }
        }
    }
}
