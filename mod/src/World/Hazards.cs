// Terrain and hazard colliders built from pack ColliderData.
// Terrain: layer 8 (PhysLayers.TERRAIN), non-trigger; hero ground/wall checks raycast with mask 256.
// Spikes / damage: DamageHero on a trigger collider, layer 11 (ENEMIES), the same layer Architect-HK uses for its
//   hazards; HeroBox.CheckForDamage reads the DamageHero of the touched collider. hazardType 2 = spikes (lose a mask,
//   hazard respawn), 1 = normal hit. Never 4 (lava does nothing in 1.5.78).
using System.Collections.Generic;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.World
{
    public static class Hazards
    {
        public const int TerrainLayer = 8;
        public const int EnemiesLayer = 11;

        public static Vector2[] ToVectors(List<float[]> pts)
        {
            Vector2[] v = new Vector2[pts.Count];
            for (int i = 0; i < pts.Count; i++) v[i] = new Vector2(pts[i][0], pts[i][1]);
            return v;
        }

        private static Collider2D AddShape(GameObject go, ColliderData cd, bool trigger)
        {
            Vector2[] pts = ToVectors(cd.Points);
            Collider2D col;
            if (cd.Shape == "poly")
            {
                PolygonCollider2D pc = go.AddComponent<PolygonCollider2D>();
                pc.points = pts;
                col = pc;
            }
            else
            {
                EdgeCollider2D ec = go.AddComponent<EdgeCollider2D>();
                ec.points = pts;
                col = ec;
            }
            col.isTrigger = trigger;
            return col;
        }

        public static GameObject CreateTerrain(ColliderData cd, Transform parent)
        {
            GameObject go = new GameObject("Terrain");
            go.layer = TerrainLayer;
            go.transform.SetParent(parent, false);
            AddShape(go, cd, false);
            return go;
        }

        public static GameObject CreateDamage(ColliderData cd, int hazardType, Transform parent)
        {
            GameObject go = new GameObject(hazardType == 2 ? "Spikes" : "Damage");
            go.layer = EnemiesLayer;
            go.transform.SetParent(parent, false);
            AddShape(go, cd, true);
            DamageHero dh = go.AddComponent<DamageHero>();
            dh.damageDealt = Mathf.Max(1, cd.Damage);
            dh.hazardType = hazardType;
            dh.shadowDashHazard = false;
            return go;
        }

        public static GameObject CreateSolidBox(string name, Vector2 center, Vector2 size, Transform parent)
        {
            GameObject go = new GameObject(name);
            go.layer = TerrainLayer;
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(center.x, center.y, 0f);
            BoxCollider2D bc = go.AddComponent<BoxCollider2D>();
            bc.size = size;
            bc.isTrigger = false;
            return go;
        }

        /// <summary>Room camera area: trigger box (bounding box of the pack collider) with a CameraLockArea whose
        /// camera-centre limits keep the view inside the box. CameraLockArea detects the hero by tag "Player".</summary>
        public static GameObject CreateCameraArea(ColliderData cd, float sceneW, float sceneH, Transform parent)
        {
            float[] b = Geometry.Bounds(cd.Points);
            if (b == null || b[2] - b[0] < 0.5f || b[3] - b[1] < 0.5f) return null;
            float[] lim = Geometry.CameraCentreLimits(b, sceneW, sceneH);
            GameObject go = new GameObject("Camera Lock Area");
            go.SetActive(false); // fields must be set before Awake/Start
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3((b[0] + b[2]) * 0.5f, (b[1] + b[3]) * 0.5f, 0f);
            BoxCollider2D bc = go.AddComponent<BoxCollider2D>();
            bc.size = new Vector2(b[2] - b[0], b[3] - b[1]);
            bc.isTrigger = true;
            CameraLockArea cla = go.AddComponent<CameraLockArea>();
            cla.cameraXMin = lim[0];
            cla.cameraYMin = lim[1];
            cla.cameraXMax = lim[2];
            cla.cameraYMax = lim[3];
            cla.preventLookUp = false;
            cla.preventLookDown = false;
            cla.maxPriority = false;
            go.SetActive(true);
            return go;
        }
    }
}
