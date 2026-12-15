// Respawn of ambush enemies within one room visit (research §3.1 Stilkin 3 s / 50 %, §3.3 Squit 5 s once the
// hero is > 8 u away, §5.3.6). The respawner is a plain scene object, so it dies with the room on scene change.
// Never used for battle-wave enemies (Spawn.Wave >= 0).
using System.Collections;
using Bilewater.Actors;
using Bilewater.Pack;
using UnityEngine;

namespace Bilewater.Enemies
{
    public class Respawner : MonoBehaviour
    {
        private EnemySpawn spawn;
        private float delay;
        private float minHeroDist;

        /// <param name="chance">0..1 roll made now</param>
        public static void Schedule(EnemySpawn spawn, float delay, float minHeroDist, float chance)
        {
            if (spawn == null || spawn.Wave >= 0) return;
            if (Random.value > chance) return;
            GameObject go = new GameObject("BW Respawner " + spawn.Type);
            Respawner r = go.AddComponent<Respawner>();
            r.spawn = spawn;
            r.delay = delay;
            r.minHeroDist = minHeroDist;
        }

        private IEnumerator Start()
        {
            float t = delay;
            while (t > 0f) { t -= Time.deltaTime; yield return null; }
            Vector2 home = new Vector2(spawn.X, spawn.Y);
            while (!EnemyBase.HeroActive || (minHeroDist > 0f && EnemyBase.HeroTransform != null
                   && Vector2.Distance(EnemyBase.HeroTransform.position, home) < minHeroDist))
                yield return null;
            EnemyRegistry.Spawn(spawn);
            Destroy(gameObject);
        }
    }
}
