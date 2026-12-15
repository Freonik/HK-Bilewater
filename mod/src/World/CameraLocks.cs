// Arena camera lock: a CameraLockArea without collider handed directly to CameraController.LockToArea (public;
// IL: uses cameraXMin/XMax/YMin/YMax, negative = scene default; maxPriority wins over room areas).
// CameraLockArea.OnDisable calls ReleaseLock, so destroying it (or leaving the scene) also unlocks.
using System;
using Bilewater.Core;
using UnityEngine;

namespace Bilewater.World
{
    public static class CameraLocks
    {
        private static CameraLockArea active;

        /// <summary>Locks the camera CENTRE inside <paramref name="c"/> (world units).</summary>
        public static void Lock(Rect c)
        {
            try
            {
                Unlock();
                GameManager gm = GameManager.instance;
                if (gm == null || gm.cameraCtrl == null) return;
                GameObject go = new GameObject("Bilewater Arena Camera Lock");
                CameraLockArea cla = go.AddComponent<CameraLockArea>();
                cla.cameraXMin = Mathf.Max(0f, c.xMin);
                cla.cameraXMax = Mathf.Max(0f, c.xMax);
                cla.cameraYMin = Mathf.Max(0f, c.yMin);
                cla.cameraYMax = Mathf.Max(0f, c.yMax);
                cla.preventLookUp = false;
                cla.preventLookDown = false;
                cla.maxPriority = true;
                active = cla;
                gm.cameraCtrl.LockToArea(cla);
            }
            catch (Exception e) { Log.Error("CameraLocks.Lock", e); }
        }

        public static void Unlock()
        {
            try
            {
                if (active == null) { active = null; return; }
                GameManager gm = GameManager.instance;
                if (gm != null && gm.cameraCtrl != null) gm.cameraCtrl.ReleaseLock(active);
                UnityEngine.Object.Destroy(active.gameObject);
                active = null;
            }
            catch (Exception e) { Log.Error("CameraLocks.Unlock", e); active = null; }
        }
    }
}
