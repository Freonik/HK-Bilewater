// The Bilewater map: shown instead of the vanilla quick map while the hero is in a Bilewater room (BW_*).
// See docs/MAP.md for the evidence behind every interception. Summary:
// - Vanilla flow (FSM exports + IL, 1.5.78): Knight FSM "Map Control" polls HeroActions.quickMap through the
//   ListenForQuickMap action; after 0.1 s held + CanQuickMap() + PlayerData.hasMap its state "Open Map" broadcasts
//   "OPEN QUICK MAP" (SendEventByName), relinquishes control and plays "Map Open". The HUD FSM "Quick Map"
//   (_GameCameras/HudCamera/Quick Map) then shows the area map (GameMap.QuickMap<Area> -> PositionCompass).
//   Closing: "CLOSE QUICK MAP" via SendEventToRegister (button up, damage, leaving scene, left ground, inventory).
// - Bilewater (only when GameManager.sceneName is the BW_ room that is built): the "OPEN QUICK MAP" broadcast of
//   "Map Control" is swallowed (the hero still takes out the map, vanilla animation and control handling stay) and
//   our overlay is shown instead; it is hidden on "CLOSE QUICK MAP", button release, damage, death, pause, scene
//   change, transitions. If the save has no map item (hasMap false, vanilla shows nothing at all) the overlay is
//   opened by our own polling of quickMap with the same 0.1 s hold and CanQuickMap() gate.
// - GameMap.PositionCompass is made safe in BW rooms (inventory world map, shade pin): the compass is hidden instead
//   of being drawn at a stale room, and the shade pin goes to the Waterways scene, where the shade really is.
// Rendering: one ScreenSpaceOverlay Canvas (renders after every camera, independent of HK's camera setup) under a
// DontDestroyOnLoad object, RawImages with per-room textures generated once per pack (MapArt), Images/RawImages for
// markers. Nothing is allocated per frame while the map is open (positions and colours of existing objects only).
using System;
using System.Collections.Generic;
using Bilewater.Core;
using GlobalEnums;
using HutongGames.PlayMaker;
using Modding;
using UnityEngine;
using UnityEngine.UI;
using SendEventByName = HutongGames.PlayMaker.Actions.SendEventByName;

namespace Bilewater.World
{
    public class MapView : MonoBehaviour
    {
        private static MapView instance;
        private static bool installed;
        private static On.HutongGames.PlayMaker.Actions.SendEventByName.hook_OnEnter sendEventHook;
        private static On.SendEventToRegister.hook_OnEnter registerHook;
        private static On.GameMap.hook_PositionCompass compassHook;

        private const string OpenEvent = "OPEN QUICK MAP", CloseEvent = "CLOSE QUICK MAP", MapControlFsm = "Map Control";
        /// <summary>Same as the "Button Down Time" variable of Map Control.</summary>
        private const float HoldTime = 0.1f;
        private const int SortingOrder = 30000;

        // ---- pack-dependent data (rebuilt when the pack changes) ----
        private LoadedPack builtFor;
        private MapLayout layout;
        private readonly Dictionary<string, RoomUi> rooms = new Dictionary<string, RoomUi>();
        private readonly List<MarkerUi> markers = new List<MarkerUi>();

        // ---- UI ----
        private GameObject canvasGo;
        private RectTransform content;
        private Image frame;
        private RawImage hero;
        private Text title;
        private Texture2D texDot, texSpring, texExit, texBoss, texBossDead;

        // ---- state ----
        private bool shown;
        private bool openedByFsm;
        private bool fallbackArmed;
        private float fallbackHeld;
        private RoomUi current;
        private float scale = 1f, offX, offY, boundsX, boundsY;
        private float nextErrorLog;
        private readonly HashSet<string> visible = new HashSet<string>();

        private class RoomUi
        {
            public MapRoom Room;
            public string HkScene;
            public RawImage Image;
            public Texture2D Tex;
        }

        private class MarkerUi
        {
            public MapMarker Marker;
            public RawImage Image;
        }

        public static bool Shown { get { return instance != null && instance.shown; } }

        // ================================================================================================
        // Install / hooks
        // ================================================================================================

        public static void Install()
        {
            if (installed) return;
            installed = true;
            GameObject go = new GameObject("Bilewater Map");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<MapView>();

            sendEventHook = OnSendEventByName;
            On.HutongGames.PlayMaker.Actions.SendEventByName.OnEnter += sendEventHook;
            registerHook = OnSendEventToRegister;
            On.SendEventToRegister.OnEnter += registerHook;
            compassHook = OnPositionCompass;
            On.GameMap.PositionCompass += compassHook;
            ModHooks.AfterTakeDamageHook += OnAfterTakeDamage;
            RoomBuilder.RoomBuilt += OnRoomBuilt;
            Log.Info("Bilewater map installed.");
        }

        /// <summary>Called by WorldEvents on every active-scene change.</summary>
        public static void HideNow()
        {
            if (instance != null) instance.Hide();
        }

        /// <summary>True when the hero is in the Bilewater room that is currently built (the only place the map works).</summary>
        private static bool InBilewaterRoom()
        {
            GameManager gm = GameManager.instance;
            if (gm == null || !SceneNames.IsBw(gm.sceneName)) return false;
            RoomBuilder.Room r = RoomBuilder.Current;
            return r != null && r.Alive && r.HkScene == gm.sceneName;
        }

        private static void OnSendEventByName(On.HutongGames.PlayMaker.Actions.SendEventByName.orig_OnEnter orig, SendEventByName self)
        {
            bool handled = false;
            try
            {
                // Cheapest test first: this hook runs for every SendEventByName in the game.
                string ev = self != null && self.sendEvent != null ? self.sendEvent.Value : null;
                if (ev == OpenEvent && !self.everyFrame && (self.delay == null || self.delay.Value < 0.001f))
                {
                    Fsm fsm = self.Fsm;
                    if (fsm != null && fsm.Name == MapControlFsm && instance != null && InBilewaterRoom())
                        handled = instance.TryShow(true);
                }
                else if (ev == CloseEvent && instance != null && instance.shown)
                {
                    // Map Control "Quick Cancel" (left the ground) closes with SendEventByName, not the register.
                    instance.Hide();
                }
            }
            catch (Exception e) { Log.Error("Map: OPEN QUICK MAP hook", e); handled = false; }
            if (!handled) { orig(self); return; }
            // Same ending as SendEventByName.OnEnter (IL): delay < 0.001 and !everyFrame -> Finish().
            try { self.Finish(); } catch (Exception e) { Log.Error("Map: Finish", e); }
        }

        private static void OnSendEventToRegister(On.SendEventToRegister.orig_OnEnter orig, SendEventToRegister self)
        {
            try
            {
                if (instance != null && instance.shown && self != null && self.eventName != null && self.eventName.Value == CloseEvent)
                    instance.Hide();
            }
            catch (Exception e) { Log.Error("Map: CLOSE QUICK MAP hook", e); }
            orig(self);
        }

        private static int OnAfterTakeDamage(int hazardType, int damage)
        {
            try { if (instance != null && instance.shown && damage > 0) instance.Hide(); }
            catch (Exception e) { Log.Error("Map: damage hook", e); }
            return damage;
        }

        private static void OnRoomBuilt(RoomBuilder.Room room)
        {
            // Runs during the black screen of the transition: generate this room's art now so opening the map later
            // does not stall. Rooms visited in earlier sessions are generated on the first opening.
            if (instance == null || room == null) return;
            try
            {
                instance.Hide();
                if (instance.EnsureBuilt())
                {
                    RoomUi ui;
                    if (instance.rooms.TryGetValue(room.Level.Name, out ui)) instance.EnsureTexture(ui);
                }
            }
            catch (Exception e) { Log.Error("Map: preparing room art", e); }
        }

        /// <summary>GameMap.PositionCompass inside a Bilewater room. Vanilla (IL) searches the area of
        /// GetCurrentMapZone() (WATERWAYS for our rooms) for a child named gm.sceneName; it never resets currentScene,
        /// so the compass would be drawn at the last vanilla room (stale) or, with currentScene null, the shade pin
        /// would get (-10000,-10000). Outside Bilewater, or in a vanilla "in room" setup, orig runs unchanged.</summary>
        private static void OnPositionCompass(On.GameMap.orig_PositionCompass orig, GameMap self, bool posShade)
        {
            bool handled = false;
            try
            {
                GameManager gm = GameManager.instance;
                if (self != null && gm != null && !self.inRoom && SceneNames.IsBw(gm.sceneName))
                {
                    handled = true;
                    bool posGate = ReflectionHelper.GetField<GameMap, bool>(self, "posGate");
                    if (posGate)
                    {
                        // PositionDreamGateMarker: the dream gate cannot be set in Bilewater (WorldEvents refuses it),
                        // so the marker stays where the real dream gate is.
                    }
                    else if (!posShade)
                    {
                        if (self.compassIcon != null) self.compassIcon.SetActive(false);
                        ReflectionHelper.SetField<GameMap, bool>(self, "displayingCompass", false);
                    }
                    else
                    {
                        PlaceShadePin(self);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("Map: PositionCompass hook", e);
                handled = false;
            }
            if (!handled) orig(self, posShade);
        }

        /// <summary>The shade of a death in Bilewater is moved to the Waterways scene (WorldEvents.FixShade): put the pin
        /// on that scene's map piece, as vanilla's !inRoom branch does (piece.localPosition + area.localPosition).</summary>
        private static void PlaceShadePin(GameMap self)
        {
            PlayerData pd = PlayerData.instance;
            if (pd == null || self.shadeMarker == null) return;
            Vector3 pos = new Vector3(-10000f, -10000f, 0f); // vanilla value when no piece is found
            GameObject area = self.areaWaterways;
            string target = BilewaterMod.GS.WaterwaysScene;
            if (area != null && !string.IsNullOrEmpty(target))
            {
                Transform t = area.transform;
                for (int i = 0; i < t.childCount; i++)
                {
                    Transform c = t.GetChild(i);
                    if (c.name != target) continue;
                    pos = new Vector3(c.localPosition.x + t.localPosition.x, c.localPosition.y + t.localPosition.y, 0f);
                    break;
                }
            }
            self.shadeMarker.transform.localPosition = pos;
            pd.SetVector3("shadeMapPos", pos);
        }

        // ================================================================================================
        // Per frame
        // ================================================================================================

        private void Update()
        {
            try
            {
                if (shown)
                {
                    if (!KeepOpen()) Hide();
                    else UpdateHero();
                    return;
                }
                PollFallback();
            }
            catch (Exception e)
            {
                fallbackArmed = false;
                try { Hide(); } catch (Exception) { }
                if (Time.realtimeSinceStartup >= nextErrorLog)
                {
                    nextErrorLog = Time.realtimeSinceStartup + 10f;
                    Log.Error("Map update", e);
                }
            }
        }

        /// <summary>Without the map item vanilla's Map Control cancels at "Button Down Check" (hasMap false), so nothing
        /// else reacts to the button: open after the same hold time if CanQuickMap() was true when it was pressed.</summary>
        private void PollFallback()
        {
            InputHandler ih = InputHandler.Instance;
            if (ih == null || ih.inputActions == null) { fallbackArmed = false; return; }
            if (ih.inputActions.quickMap.WasPressed)
            {
                fallbackArmed = false;
                fallbackHeld = 0f;
                if (!InBilewaterRoom()) return;
                PlayerData pd = PlayerData.instance;
                HeroController h = HeroController.instance;
                GameManager gm = GameManager.instance;
                if (pd == null || h == null || gm == null || gm.isPaused) return;
                if (pd.GetBool("hasMap")) return; // vanilla flow (Map Control) handles it
                if (BilewaterMod.GS == null || !BilewaterMod.GS.MapWithoutMapItem) return; // menu: "Map without map item"
                if (pd.GetBool("disablePause")) return; // same test as Map Control "Button Down Check"
                fallbackArmed = h.CanQuickMap();
                return;
            }
            if (!fallbackArmed) return;
            if (!ih.inputActions.quickMap.IsPressed || !InBilewaterRoom()) { fallbackArmed = false; return; }
            fallbackHeld += Time.deltaTime;
            if (fallbackHeld < HoldTime) return;
            fallbackArmed = false;
            TryShow(false);
        }

        private bool KeepOpen()
        {
            if (!InBilewaterRoom()) return false;
            GameManager gm = GameManager.instance;
            if (gm.isPaused || gm.gameState != GameState.PLAYING || gm.IsInSceneTransition) return false;
            HeroController h = HeroController.instance;
            if (h == null) return false;
            HeroControllerStates st = h.cState;
            if (st.dead || st.hazardDeath || st.hazardRespawning || st.transitioning || st.recoiling) return false;
            if (!openedByFsm)
            {
                // The hero keeps control in this mode: put the map away when it leaves the ground or acts, and when
                // something else (inventory, cutscene) takes control. (With the vanilla flow Map Control has taken
                // control itself and closes on LEFT GROUND / INVENTORY OPENED; its close events hide the map.)
                if (!st.onGround || st.attacking || st.dashing || st.backDashing || h.controlReqlinquished) return false;
            }
            InputHandler ih = InputHandler.Instance;
            return ih != null && ih.inputActions != null && ih.inputActions.quickMap.IsPressed;
        }

        // ================================================================================================
        // Show / hide
        // ================================================================================================

        /// <summary>Shows the map. Returns false (nothing shown) if anything is missing, so that the caller can let the
        /// vanilla flow run instead.</summary>
        private bool TryShow(bool byFsm)
        {
            try
            {
                if (!InBilewaterRoom() || !EnsureBuilt()) return false;
                RoomBuilder.Room room = RoomBuilder.Current;
                RoomUi cur;
                if (!rooms.TryGetValue(room.Level.Name, out cur)) return false;
                BilewaterMod.LS.MarkVisited(room.HkScene);
                Layout(cur);
                openedByFsm = byFsm;
                shown = true;
                canvasGo.SetActive(true);
                UpdateHero();
                return true;
            }
            catch (Exception e)
            {
                Log.Error("Map: show", e);
                try { Hide(); } catch (Exception) { }
                return false;
            }
        }

        private void Hide()
        {
            shown = false;
            openedByFsm = false;
            if (canvasGo != null && canvasGo.activeSelf) canvasGo.SetActive(false);
        }

        /// <summary>Places the visited rooms, markers and frame for the current screen size (once per opening).</summary>
        private void Layout(RoomUi cur)
        {
            current = cur;
            visible.Clear();
            foreach (RoomUi r in rooms.Values)
                if (r == cur || BilewaterMod.LS.IsVisited(r.HkScene)) visible.Add(r.Room.Name);
            float[] b = layout.Bounds(visible);
            if (b == null) b = new float[] { cur.Room.X, cur.Room.Y, cur.Room.MaxX, cur.Room.MaxY };

            float sw = Mathf.Max(64f, Screen.width), sh = Mathf.Max(64f, Screen.height);
            float ui = sh / 1080f;
            float margin = 60f * ui, top = 130f * ui;
            float bw = Mathf.Max(1f, b[2] - b[0]), bh = Mathf.Max(1f, b[3] - b[1]);
            float availW = Mathf.Max(16f, sw - 2f * margin), availH = Mathf.Max(16f, sh - top - margin);
            scale = Mathf.Min(availW / bw, availH / bh);
            boundsX = b[0]; boundsY = b[1];
            offX = margin + (availW - bw * scale) * 0.5f;
            offY = margin + (availH - bh * scale) * 0.5f;

            foreach (RoomUi r in rooms.Values)
            {
                bool vis = visible.Contains(r.Room.Name);
                if (vis) EnsureTexture(r);
                if (r.Image == null) continue;
                bool on = vis && r.Tex != null;
                if (r.Image.gameObject.activeSelf != on) r.Image.gameObject.SetActive(on);
                if (!on) continue;
                Place(r.Image.rectTransform, r.Room.X, r.Room.Y, r.Room.W * scale, r.Room.H * scale, 0f);
                r.Image.color = r == cur ? Color.white : new Color(0.62f, 0.62f, 0.62f, 1f);
            }

            float f = Mathf.Max(2f, 3f * ui);
            Place(frame.rectTransform, cur.Room.X, cur.Room.Y, cur.Room.W * scale + 2f * f, cur.Room.H * scale + 2f * f, -f);
            frame.gameObject.SetActive(cur.Tex != null);

            float ms = Mathf.Max(8f, 20f * ui);
            foreach (MarkerUi m in markers)
            {
                MapRoom r = layout.Get(m.Marker.Scene);
                bool on = r != null && visible.Contains(r.Name);
                if (m.Image.gameObject.activeSelf != on) m.Image.gameObject.SetActive(on);
                if (!on) continue;
                if (m.Marker.Kind == MapMarkerKind.Boss)
                    m.Image.texture = BilewaterMod.LS != null && BilewaterMod.LS.groalDefeated ? texBossDead : texBoss;
                PlaceCentred(m.Image.rectTransform, r.X + m.Marker.X, r.Y + m.Marker.Y, ms);
            }
            hero.rectTransform.sizeDelta = new Vector2(ms * 0.8f, ms * 0.8f);
            title.fontSize = Mathf.Max(12, Mathf.RoundToInt(56f * ui));
        }

        private float SX(float x) { return offX + (x - boundsX) * scale; }
        private float SY(float y) { return offY + (y - boundsY) * scale; }

        /// <summary>Bottom-left pivot rect at a layout position (inflated by <paramref name="pad"/> pixels).</summary>
        private void Place(RectTransform rt, float lx, float ly, float w, float h, float pad)
        {
            rt.anchoredPosition = new Vector2(SX(lx) + pad, SY(ly) + pad);
            rt.sizeDelta = new Vector2(Mathf.Max(1f, w), Mathf.Max(1f, h));
        }

        private void PlaceCentred(RectTransform rt, float lx, float ly, float size)
        {
            rt.anchoredPosition = new Vector2(SX(lx) - size * 0.5f, SY(ly) - size * 0.5f);
            rt.sizeDelta = new Vector2(size, size);
        }

        private void UpdateHero()
        {
            HeroController h = HeroController.instance;
            if (current == null || h == null) { if (hero.gameObject.activeSelf) hero.gameObject.SetActive(false); return; }
            if (!hero.gameObject.activeSelf) hero.gameObject.SetActive(true);
            Vector3 p = h.transform.position;
            MapRoom r = current.Room;
            float x = r.X + Mathf.Clamp(p.x, 0f, r.W), y = r.Y + Mathf.Clamp(p.y, 0f, r.H);
            float s = hero.rectTransform.sizeDelta.x;
            hero.rectTransform.anchoredPosition = new Vector2(SX(x) - s * 0.5f, SY(y) - s * 0.5f);
            float a = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 6f);
            hero.color = new Color(1f, 0.95f, 0.7f, a);
        }

        // ================================================================================================
        // Building (once per pack)
        // ================================================================================================

        /// <summary>Builds the layout and the UI for the loaded pack; rebuilds (destroying the old textures) when the
        /// pack object changed. Returns false when there is no usable pack/plan.</summary>
        private bool EnsureBuilt()
        {
            LoadedPack pack = BilewaterMod.Pack;
            WorldPlan plan = BilewaterMod.Plan;
            if (pack == null || !pack.Ok || plan == null) return false;
            if (builtFor == pack && canvasGo != null) return true;
            DestroyPackData();
            BuildStaticUi();
            layout = MapLayout.Build(pack.Levels, SceneNames.ToSilksong(plan.EntryHkScene));
            foreach (string p in layout.Problems) Log.Debug(p);
            foreach (MapRoom r in layout.Rooms)
            {
                RoomUi ui = new RoomUi { Room = r, HkScene = SceneNames.ToHk(r.Name) };
                GameObject go = NewUi("Room " + r.Name, content);
                ui.Image = go.AddComponent<RawImage>();
                ui.Image.raycastTarget = false;
                SetBottomLeft(ui.Image.rectTransform);
                go.SetActive(false);
                rooms[r.Name] = ui;
            }
            foreach (MapMarker m in MapMarkers.Collect(plan))
            {
                if (layout.Get(m.Scene) == null) continue;
                GameObject go = NewUi("Marker " + m.Kind + " " + m.Scene, content);
                RawImage img = go.AddComponent<RawImage>();
                img.raycastTarget = false;
                img.texture = m.Kind == MapMarkerKind.Spring ? texSpring : (m.Kind == MapMarkerKind.Exit ? texExit : texBoss);
                SetBottomLeft(img.rectTransform);
                go.SetActive(false);
                markers.Add(new MarkerUi { Marker = m, Image = img });
            }
            hero.transform.SetAsLastSibling();
            builtFor = pack;
            Log.Info("Map: " + layout.Rooms.Count + " rooms laid out (" + layout.Problems.Count + " layout notes, see debug log).");
            return true;
        }

        private void EnsureTexture(RoomUi ui)
        {
            if (ui.Tex != null) return;
            MapImage img = MapArt.Render(ui.Room.Level);
            Texture2D tex = new Texture2D(img.Width, img.Height, TextureFormat.RGBA32, false);
            tex.LoadRawTextureData(img.Rgba);
            tex.filterMode = FilterMode.Bilinear;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.Apply(false, true); // no mipmaps, drop the CPU copy
            // Bilewater transitions run Resources.UnloadUnusedAssets; keep it until we destroy it ourselves.
            tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
            ui.Tex = tex;
            if (ui.Image != null) ui.Image.texture = tex;
        }

        private void DestroyPackData()
        {
            Hide();
            foreach (RoomUi r in rooms.Values)
            {
                if (r.Tex != null) Destroy(r.Tex);
                if (r.Image != null) Destroy(r.Image.gameObject);
            }
            rooms.Clear();
            foreach (MarkerUi m in markers) if (m.Image != null) Destroy(m.Image.gameObject);
            markers.Clear();
            layout = null;
            current = null;
            builtFor = null;
        }

        private static GameObject NewUi(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.layer = 5; // UI
            go.transform.SetParent(parent, false);
            return go;
        }

        private static void SetBottomLeft(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.zero;
            rt.pivot = Vector2.zero;
        }

        /// <summary>Canvas, background, title, frame, hero marker and the marker textures (pack-independent, once).</summary>
        private void BuildStaticUi()
        {
            if (canvasGo != null) return;
            canvasGo = new GameObject("Bilewater Map Canvas");
            canvasGo.layer = 5;
            canvasGo.transform.SetParent(transform, false);
            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = SortingOrder;
            // No CanvasScaler: one canvas unit = one screen pixel; Layout() scales everything from Screen.height.
            // No GraphicRaycaster: the map never takes input (HK reads its input through InControl anyway).

            GameObject bgGo = NewUi("Background", canvasGo.transform);
            Image bg = bgGo.AddComponent<Image>();
            bg.raycastTarget = false;
            bg.color = new Color(0.02f, 0.025f, 0.03f, 0.93f);
            RectTransform brt = bg.rectTransform;
            brt.anchorMin = Vector2.zero; brt.anchorMax = Vector2.one;
            brt.offsetMin = Vector2.zero; brt.offsetMax = Vector2.zero;

            GameObject cGo = NewUi("Content", canvasGo.transform);
            content = (RectTransform)cGo.transform;
            content.anchorMin = Vector2.zero; content.anchorMax = Vector2.one;
            content.offsetMin = Vector2.zero; content.offsetMax = Vector2.zero;

            GameObject fGo = NewUi("Current Room Frame", content);
            frame = fGo.AddComponent<Image>();
            frame.raycastTarget = false;
            frame.color = new Color(0.95f, 0.88f, 0.55f, 0.9f);
            SetBottomLeft(frame.rectTransform);

            texDot = MakeMarker(0);
            texSpring = MakeMarker(1);
            texExit = MakeMarker(2);
            texBoss = MakeMarker(3);
            texBossDead = MakeMarker(4);

            GameObject hGo = NewUi("Hero", content);
            hero = hGo.AddComponent<RawImage>();
            hero.raycastTarget = false;
            hero.texture = texDot;
            SetBottomLeft(hero.rectTransform);

            GameObject tGo = NewUi("Title", canvasGo.transform);
            title = tGo.AddComponent<Text>();
            title.raycastTarget = false;
            title.text = "Bilewater";
            title.alignment = TextAnchor.MiddleCenter;
            title.horizontalOverflow = HorizontalWrapMode.Overflow;
            title.verticalOverflow = VerticalWrapMode.Overflow;
            title.color = new Color(0.92f, 0.9f, 0.82f, 1f);
            title.fontSize = 56;
            try { title.font = Resources.GetBuiltinResource<Font>("Arial.ttf"); }
            catch (Exception e) { Log.Warn("Map: built-in font not found, no title (" + e.Message + ")."); }
            RectTransform trt = title.rectTransform;
            trt.anchorMin = new Vector2(0f, 1f); trt.anchorMax = new Vector2(1f, 1f);
            trt.pivot = new Vector2(0.5f, 1f);
            trt.offsetMin = new Vector2(0f, -110f); trt.offsetMax = new Vector2(0f, -20f);

            canvasGo.SetActive(false);
        }

        /// <summary>32x32 marker icons: 0 hero dot, 1 spring (diamond), 2 exit (arch), 3 boss (ringed disc),
        /// 4 defeated boss (grey disc with a cross).</summary>
        private static Texture2D MakeMarker(int kind)
        {
            const int n = 32;
            Color32[] px = new Color32[n * n];
            Color32 clear = new Color32(0, 0, 0, 0);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = x - 15.5f, dy = y - 15.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    Color32 c = clear;
                    switch (kind)
                    {
                        case 0:
                            if (d <= 14f) c = d > 10f ? new Color32(40, 30, 10, 255) : new Color32(255, 255, 255, 255);
                            break;
                        case 1:
                            {
                                float m = Mathf.Abs(dx) + Mathf.Abs(dy);
                                if (m <= 15f) c = m > 11f ? new Color32(20, 40, 60, 255) : new Color32(140, 210, 255, 255);
                                break;
                            }
                        case 2:
                            {
                                // Arch: rectangle bottom half, half-disc top; dark inside, green rim.
                                float r = 12f, baseY = 15.5f;
                                float ad = y < baseY ? Mathf.Abs(dx) : Mathf.Sqrt(dx * dx + (y - baseY) * (y - baseY));
                                if (y >= 2 && ad <= r) c = ad > r - 3.5f || y < 5 ? new Color32(130, 220, 120, 255) : new Color32(15, 35, 15, 255);
                                break;
                            }
                        case 3:
                            if (d <= 15f) c = d > 11f ? new Color32(60, 10, 10, 255) : (d > 6f ? new Color32(230, 90, 60, 255) : new Color32(255, 200, 150, 255));
                            break;
                        default:
                            {
                                bool cross = Mathf.Abs(dx - dy) < 3f || Mathf.Abs(dx + dy) < 3f;
                                if (d <= 15f) c = cross && d <= 13f ? new Color32(230, 70, 50, 255) : (d > 11f ? new Color32(30, 30, 30, 255) : new Color32(120, 120, 115, 255));
                                break;
                            }
                    }
                    px[y * n + x] = c;
                }
            Texture2D t = new Texture2D(n, n, TextureFormat.RGBA32, false);
            t.SetPixels32(px);
            t.filterMode = FilterMode.Bilinear;
            t.wrapMode = TextureWrapMode.Clamp;
            t.Apply(false, true);
            t.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return t;
        }
    }
}
