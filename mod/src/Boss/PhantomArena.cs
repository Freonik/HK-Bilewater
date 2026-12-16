// Phantom arena geometry (agent PHANTOM). The Silksong FSM works in absolute Organ_01 coordinates
// (/home/claude/research/phantom.md §3): side walls ~72 / ~97 (pin "thunk" X), floor top ~102.5 (aerial pin thunk Y 102.58),
// jump/teleport range X 76..93, aerial throw window Y 108..112, Lightfall exit Y 122.2, Lightfall X clamp 76.7..92.84.
// The level pack shifts every room by an unknown amount, so those numbers are re-anchored on the room: the floor under
// Phantom's spawn and the walls left/right of it (raycasts onto the pack terrain). X is mapped linearly between the found
// walls (so a slightly different extraction still keeps every relative position inside the arena), Y relative to the floor.
using Bilewater.Actors;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.Boss
{
    public class PhantomArena
    {
        // ---- [FSM] Silksong absolute values (Organ_01) ----
        public const float SsWallL = 72f, SsWallR = 97f;          // aerial pin thunk X (ground pin: 72.5 / 96.5)
        public const float SsFloorY = 102.5f;                       // TUNE: derived from the aerial pin thunk Y 102.58
        public const float SsLeftX = 76f, SsRightX = 93f;           // "Left X" / "Right X"
        public const float SsGroundThunkL = 72.5f, SsGroundThunkR = 96.5f;
        public const float SsGroundClampL = 73.5f, SsGroundClampR = 95.5f;
        public const float SsPullThunkL = 73.5f, SsPullThunkR = 95.5f; // G Pull Wait thunk check
        public const float SsAirThunkFloorY = 102.58f;
        public const float SsAThrowMinY = 108f, SsAThrowYMin = 110f, SsAThrowYMax = 112f;
        public const float SsTeleAirY = 110f;                       // Fog In 2
        public const float SsDragoonExitY = 122.2f;
        public const float SsDragoonXMin = 76.7f, SsDragoonXMax = 92.84f;
        public const float SsADashStopY = 105f;

        public const float CamHalfW = 14.6f, CamHalfH = 8.3f;       // HK camera half extents (hk_modding.md §5)

        public float RoomW, RoomH;
        public float WallL, WallR, FloorY;
        public float SpawnX;
        public bool WallsFound;

        public float Width { get { return WallR - WallL; } }
        public float CentreX { get { return (WallL + WallR) * 0.5f; } }

        public float MapX(float ssX) { return Mathf.LerpUnclamped(WallL, WallR, (ssX - SsWallL) / (SsWallR - SsWallL)); }
        public float MapY(float ssY) { return FloorY + (ssY - SsFloorY); }
        /// <summary>Silksong distances along X scale with the arena width (1.0 when the walls match the FSM).</summary>
        public float ScaleX { get { return Width / (SsWallR - SsWallL); } }

        public float LeftX { get { return MapX(SsLeftX); } }
        public float RightX { get { return MapX(SsRightX); } }

        /// <summary>Hero inside this region starts the battle. TUNE: the Silksong "Boss Scene" trigger box is not in the
        /// research; this is the arena between the walls, up to 15 u above the floor.</summary>
        public bool InTrigger(Vector2 hero)
        {
            float inset = Mathf.Min(2f, Width * 0.1f); // TUNE
            return hero.x >= WallL + inset && hero.x <= WallR - inset && hero.y >= FloorY - 1.5f && hero.y <= FloorY + 15f;
        }

        /// <summary>Camera-centre bounds while the boss camera lock is on ("CamLock Boss"). The arena (25 u) is narrower
        /// than the HK camera (29.2 u), so X is fixed on the arena centre. TUNE: Y puts the floor 6 u below the centre.</summary>
        public Rect CameraRect()
        {
            float cx = ClampRange(CentreX, CamHalfW, RoomW - CamHalfW);
            float cy = ClampRange(FloorY + 6f, CamHalfH, RoomH - CamHalfH); // TUNE
            return Rect.MinMaxRect(cx, cy, cx, cy);
        }

        private static float ClampRange(float v, float lo, float hi)
        {
            if (hi < lo) return (lo + hi) * 0.5f;
            return Mathf.Clamp(v, lo, hi);
        }

        // =====================================================================================

        public static PhantomArena Compute(LevelData level, EnemySpawn boss)
        {
            PhantomArena a = new PhantomArena();
            a.RoomW = level != null && level.Width > 1f ? level.Width : 60f;
            a.RoomH = level != null && level.Height > 1f ? level.Height : 40f;
            try { Physics2D.SyncTransforms(); } catch { }

            float ax = boss != null && boss.X > 0f && boss.X < a.RoomW ? boss.X : a.RoomW * 0.5f;
            float ay = boss != null && boss.Y > 0f && boss.Y < a.RoomH ? boss.Y : a.RoomH * 0.5f;
            a.SpawnX = ax;

            // Floor: first terrain surface below the spawn (it may hang a little above the floor).
            float d;
            if (CastDist(new Vector2(ax, ay + 1.5f), Vector2.down, 30f, out d)) a.FloorY = ay + 1.5f - d;
            else a.FloorY = Mathf.Max(1f, ay);

            // Walls at "A Dash stop" height (2.5 u above the floor): below the aerial area, above floor bumps.
            float probeY = a.FloorY + 2.5f;
            float dl, dr;
            bool l = CastDist(new Vector2(ax, probeY), Vector2.left, 45f, out dl);
            bool r = CastDist(new Vector2(ax, probeY), Vector2.right, 45f, out dr);
            const float ssW = SsWallR - SsWallL; // 25
            if (l && r && dl + dr >= 14f && dl + dr <= 45f) // TUNE: plausible arena widths
            {
                a.WallL = ax - dl; a.WallR = ax + dr; a.WallsFound = true;
            }
            else if (l && dl <= ssW - 4f)
            {
                a.WallL = ax - dl; a.WallR = a.WallL + ssW;
            }
            else if (r && dr <= ssW - 4f)
            {
                a.WallR = ax + dr; a.WallL = a.WallR - ssW;
            }
            else
            {
                a.WallL = ax - ssW * 0.5f; a.WallR = ax + ssW * 0.5f;
            }
            a.WallL = Mathf.Max(a.WallL, 0.5f);
            a.WallR = Mathf.Min(a.WallR, a.RoomW - 0.5f);
            if (a.WallR - a.WallL < 12f) { a.WallL = ax - 6f; a.WallR = ax + 6f; }

            Modding.Logger.Log("[Bilewater] Phantom arena: walls " + a.WallL.ToString("0.0") + ".." + a.WallR.ToString("0.0")
                               + " floor " + a.FloorY.ToString("0.0") + " spawn x " + ax.ToString("0.0")
                               + (a.WallsFound ? "" : " (walls not both found: research width used)"));
            return a;
        }

        public static bool CastDist(Vector2 from, Vector2 dir, float max, out float dist)
        {
            dist = max;
            RaycastHit2D[] hits = Physics2D.RaycastAll(from, dir, max, EnemyBase.TerrainMask);
            float best = float.MaxValue;
            foreach (RaycastHit2D h in hits)
            {
                if (h.collider == null || h.collider.isTrigger || h.distance <= 0.01f) continue; // started inside a collider
                if (h.distance < best) best = h.distance;
            }
            if (best == float.MaxValue) return false;
            dist = best;
            return true;
        }
    }
}
