// Host of the debug tools: a DontDestroyOnLoad object with
// - DiagWatcher: always enabled, Update reads GlobalSettings.DebugTools and enables/disables DiagHost;
// - DiagHost: disabled while DebugTools is off, so neither its Update nor its OnGUI runs (Unity skips disabled
//   behaviours). Turning DebugTools off also hides the overlay, closes the warp menu and ends invincibility.
// Every frame body is wrapped in try/catch with rate-limited logging (DiagLog).
using System;
using System.Collections.Generic;
using Bilewater.Core;
using UnityEngine;

namespace Bilewater.World.Diag
{
    internal class DiagWatcher : MonoBehaviour
    {
        public DiagHost Host;

        private void Update()
        {
            try
            {
                bool on = DebugTools.Active;
                if (Host != null && Host.enabled != on) Host.enabled = on;
            }
            catch (Exception e) { DiagLog.Error("watcher", e); }
        }
    }

    internal class DiagHost : MonoBehaviour
    {
        private static DiagHost instance;

        private string toast;
        private float toastUntil;
        private string status = "";
        private float nextStatus;
        private bool announced;
        private GUIStyle label, panel, button, buttonSel;
        private int styleHeight;
        private readonly GUIContent tmp = new GUIContent();

        private Vector2 Measure(GUIStyle st, string text)
        {
            tmp.text = text;
            return st.CalcSize(tmp);
        }

        public static void Install()
        {
            if (instance != null) return;
            GameObject go = new GameObject("Bilewater Debug Tools");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<DiagHost>();
            instance.enabled = DebugTools.Active;
            DiagWatcher w = go.AddComponent<DiagWatcher>();
            w.Host = instance;
            Log.Info("Debug tools registered (active: " + DebugTools.Active + "; set DebugTools in Bilewater.GlobalSettings.json).");
        }

        private void OnEnable()
        {
            announced = false;
        }

        private void OnDisable()
        {
            try
            {
                DiagOverlay.SetVisible(false);
                DiagWarp.SetOpen(false);
                DiagInvincible.Off("debug tools disabled");
            }
            catch (Exception e) { DiagLog.Error("disable", e); }
        }

        private void Toast(string msg)
        {
            toast = msg;
            toastUntil = Time.unscaledTime + 4f;
        }

        private void Update()
        {
            try
            {
                if (!announced)
                {
                    announced = true;
                    Toast("Bilewater debug tools: F6 overlay, F7 warp, F8 report, F9 invincible");
                }
                if (DiagInvincible.Upkeep()) Toast("Invincibility OFF (left Bilewater)");

                if (Input.GetKeyDown(DebugTools.OverlayKey))
                {
                    if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                    {
                        DiagOverlay.CycleMode();
                        if (!DiagOverlay.Visible) DiagOverlay.SetVisible(true);
                        Toast("Overlay drawing mode: " + DiagOverlay.ModeNames[DiagOverlay.Mode]);
                    }
                    else
                    {
                        DiagOverlay.SetVisible(!DiagOverlay.Visible);
                        Toast("Overlay " + (DiagOverlay.Visible ? "ON" : "OFF"));
                    }
                }
                if (Input.GetKeyDown(DebugTools.WarpKey)) DiagWarp.SetOpen(!DiagWarp.Open);
                if (Input.GetKeyDown(DebugTools.ReportKey)) WriteReport();
                if (Input.GetKeyDown(DebugTools.InvincibleKey)) Toast(DiagInvincible.Toggle());

                if (DiagWarp.Open)
                {
                    if (Input.GetKeyDown(DebugTools.WarpPrevKey)) Select(-1);
                    if (Input.GetKeyDown(DebugTools.WarpNextKey)) Select(1);
                    if (Input.GetKeyDown(DebugTools.WarpGoKey) || Input.GetKeyDown(DebugTools.WarpGoKey2)) DoWarp(DiagWarp.Selected);
                }

                if (DiagOverlay.Visible)
                {
                    DiagOverlay.Upkeep();
                    if (Time.unscaledTime >= nextStatus)
                    {
                        nextStatus = Time.unscaledTime + 0.2f;
                        status = BuildStatus();
                    }
                }
            }
            catch (Exception e) { DiagLog.Error("update", e); }
        }

        private void Select(int d)
        {
            DiagWarp.Move(d);
            float row = RowHeight();
            DiagWarp.Scroll.y = Mathf.Max(0f, DiagWarp.Selected * row - row * 6f);
        }

        private void DoWarp(int index)
        {
            List<DiagWarp.Entry> list = DiagWarp.Entries;
            DiagWarp.Entry e = index >= 0 && index < list.Count ? list[index] : null;
            Toast(DiagWarp.Warp(e));
        }

        private void WriteReport()
        {
            try { Toast("Report written: " + DiagReport.Write()); }
            catch (Exception e)
            {
                Log.Error("Debug report could not be written", e);
                Toast("Report FAILED: " + e.Message);
            }
        }

        private static string F(float v) { return v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture); }

        private static string BuildStatus()
        {
            GameManager gm = GameManager.instance;
            HeroController h = HeroController.instance;
            RoomBuilder.Room room = RoomBuilder.Current;
            if (room != null && !room.Alive) room = null;
            System.Text.StringBuilder sb = new System.Text.StringBuilder(256);
            sb.Append("BILEWATER DEBUG   F6 overlay   F7 warp   F8 report   F9 invincible: ").Append(DiagInvincible.On ? "ON" : "off").Append('\n');
            sb.Append("Scene ").Append(gm != null ? gm.sceneName : "-");
            if (gm != null) sb.Append("   arrived at '").Append(gm.entryGateName).Append("'");
            sb.Append('\n');
            if (h != null)
            {
                Vector2 p = h.transform.position;
                sb.Append("Hero world (").Append(F(p.x)).Append(", ").Append(F(p.y)).Append(')');
                if (room != null && room.Root != null)
                {
                    Vector2 q = p - (Vector2)room.Root.position;
                    sb.Append("   pack (").Append(F(q.x)).Append(", ").Append(F(q.y)).Append(')');
                }
                sb.Append(h.cState.onGround ? "   ground" : "   air");
                if (MaggotWater.Maggoted) sb.Append("   MAGGOTED");
                sb.Append('\n');
            }
            if (room != null)
            {
                int alive = 0;
                foreach (DiagOverlay.EnemyInfo ei in DiagOverlay.Enemies) if (ei.E != null && !ei.E.Dead) alive++;
                sb.Append("Room ").Append(room.Level.Name).Append(' ').Append(F(room.Bounds.width)).Append('x').Append(F(room.Bounds.height))
                  .Append("   terrain ").Append(DiagOverlay.NTerrain).Append(" spikes ").Append(DiagOverlay.NSpikes)
                  .Append(" damage ").Append(DiagOverlay.NDamage).Append(" maggot ").Append(DiagOverlay.NMaggot)
                  .Append(" water ").Append(DiagOverlay.NWater).Append(" camera ").Append(DiagOverlay.NCamera)
                  .Append(" other ").Append(DiagOverlay.NOther + DiagOverlay.NTerrainTrigger)
                  .Append("   gates ").Append(room.Gates.Count).Append("   enemies ").Append(alive).Append('/').Append(DiagOverlay.Enemies.Count)
                  .Append("   springs ").Append(room.Springs.Count).Append('\n');
            }
            else if (gm != null && gm.sceneName == BilewaterMod.GS.WaterwaysScene)
            {
                sb.Append("Bilewater door: ");
                if (WaterwaysEntrance.KnownFloorPoint.HasValue)
                {
                    Vector2 f = WaterwaysEntrance.KnownFloorPoint.Value;
                    sb.Append("floor (").Append(F(f.x)).Append(", ").Append(F(f.y)).Append(") -> ").Append(WaterwaysEntrance.TargetScene);
                }
                else sb.Append("not placed (see F8 report)");
                sb.Append('\n');
            }
            return sb.ToString();
        }

        // =====================================================================================
        // IMGUI (debug only). Strings are prebuilt (status every 0.2 s, labels per room / per HP change).
        // =====================================================================================

        private float Scale() { return Mathf.Max(0.75f, Screen.height / 1080f); }
        private float RowHeight() { return 26f * Scale(); }

        private void EnsureStyles()
        {
            if (label != null && styleHeight == Screen.height) return;
            styleHeight = Screen.height;
            int fs = Mathf.RoundToInt(14f * Scale());
            label = new GUIStyle(GUI.skin.label) { fontSize = fs, richText = false, wordWrap = false };
            panel = new GUIStyle(GUI.skin.box) { fontSize = fs, alignment = TextAnchor.UpperLeft, wordWrap = false, richText = false };
            button = new GUIStyle(GUI.skin.button) { fontSize = fs, alignment = TextAnchor.MiddleLeft };
            buttonSel = new GUIStyle(button);
            buttonSel.normal.textColor = Color.yellow;
            buttonSel.hover.textColor = Color.yellow;
        }

        private void OnGUI()
        {
            try
            {
                EnsureStyles();
                bool repaint = Event.current.type == EventType.Repaint;
                if (DiagOverlay.Visible && repaint)
                {
                    if (DiagOverlay.Mode != 0) DiagOverlay.DrawScreen();
                    DrawWorldLabels();
                    Vector2 sz = Measure(panel, status);
                    GUI.Box(new Rect(8f, 8f, sz.x + 8f, sz.y + 4f), status, panel);
                }
                if (DiagWarp.Open) DrawWarpMenu();
                if (toast != null && Time.unscaledTime < toastUntil && repaint)
                {
                    float w = Mathf.Min(Screen.width - 40f, 900f * Scale());
                    Rect r = new Rect((Screen.width - w) * 0.5f, Screen.height - 90f * Scale(), w, 40f * Scale());
                    GUI.Box(r, toast, panel);
                }
            }
            catch (Exception e) { DiagLog.Error("ongui", e); }
        }

        private void Text(Vector2 at, string s, Color c)
        {
            Vector2 size = Measure(label, s);
            Rect r = new Rect(at.x - size.x * 0.5f, at.y - size.y, size.x, size.y);
            label.normal.textColor = Color.black;
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), s, label);
            label.normal.textColor = c;
            GUI.Label(r, s, label);
        }

        private bool ToGui(Camera cam, Vector3 world, out Vector2 gui)
        {
            Vector3 sp = cam.WorldToScreenPoint(world);
            gui = new Vector2(sp.x, Screen.height - sp.y);
            return sp.z > 0f && sp.x > -200f && sp.x < Screen.width + 200f && sp.y > -50f && sp.y < Screen.height + 50f;
        }

        private void DrawWorldLabels()
        {
            Camera cam = DiagOverlay.MainCam;
            if (cam == null) return;
            Vector2 g;
            for (int i = 0; i < DiagOverlay.GateLabels.Count; i++)
            {
                DiagOverlay.Label l = DiagOverlay.GateLabels[i];
                if (ToGui(cam, l.Pos, out g)) Text(g, l.Text, l.Color);
            }
            for (int i = 0; i < DiagOverlay.Enemies.Count; i++)
            {
                DiagOverlay.EnemyInfo ei = DiagOverlay.Enemies[i];
                if (ei.E == null || ei.Text == null) continue;
                Vector3 top = ei.E.Box != null ? new Vector3(ei.E.Box.bounds.center.x, ei.E.Box.bounds.max.y + 0.2f, 0f) : ei.E.transform.position;
                if (ToGui(cam, top, out g)) Text(g, ei.Text, ei.E.Dead ? DiagOverlay.CEnemyDead : DiagOverlay.CEnemy);
            }
        }

        private void DrawWarpMenu()
        {
            List<DiagWarp.Entry> list = DiagWarp.Entries;
            float s = Scale(), row = RowHeight();
            float w = Mathf.Min(Screen.width - 40f, 760f * s);
            float h = Mathf.Min(Screen.height - 80f, row * (list.Count + 3) + 20f);
            Rect box = new Rect(Screen.width - w - 20f, 40f, w, h);
            GUI.Box(box, "Bilewater warp  (click, or PageUp/PageDown + Enter; F7 closes)", panel);
            Rect view = new Rect(box.x + 6f, box.y + row * 1.4f, box.width - 12f, box.height - row * 1.4f - 6f);
            Rect content = new Rect(0f, 0f, view.width - 20f, row * list.Count);
            DiagWarp.Scroll = GUI.BeginScrollView(view, DiagWarp.Scroll, content);
            for (int i = 0; i < list.Count; i++)
            {
                if (GUI.Button(new Rect(0f, i * row, content.width, row - 2f), list[i].Label, i == DiagWarp.Selected ? buttonSel : button))
                {
                    DiagWarp.Selected = i;
                    DoWarp(i);
                }
            }
            GUI.EndScrollView();
        }
    }
}
