// Small helpers for the boss folder: camera shake, safe calls into the core API, the PlayMaker-style random picker.
using System;
using UnityEngine;

namespace Bilewater.Boss
{
    public static class BossFx
    {
        // Camera shake FSM events used by Architect-HK's ShakeCameraBlock (GameCameras.cameraShakeFSM, verified field).
        public const string ShakeSmall = "SmallShake";
        public const string ShakeAverage = "AverageShake";
        public const string ShakeBig = "BigShake";

        public static void Shake(string evt)
        {
            try
            {
                GameCameras gc = GameCameras.instance;
                if (gc != null && gc.cameraShakeFSM != null) gc.cameraShakeFSM.SendEvent(evt);
            }
            catch (Exception) { }
        }

        /// <summary>Short-lived non-damaging visual (splash, water-antic ripple). Uses pack art if the actor exists,
        /// otherwise a translucent placeholder box.</summary>
        public static void Marker(string actor, Vector2 pos, Vector2 size, Color color, float life, Transform parent)
        {
            try
            {
                GameObject go = new GameObject("BW FX " + actor);
                if (parent != null) go.transform.SetParent(parent, false);
                go.transform.position = new Vector3(pos.x, pos.y, -0.05f);
                SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
                sr.sortingOrder = 12;
                Bilewater.Actors.SpriteAnimator sa = go.AddComponent<Bilewater.Actors.SpriteAnimator>();
                sa.Renderer = sr;
                sa.Actor = Bilewater.Actors.ActorLibrary.Get(actor, color, size);
                sa.Play(true, "Splash", "Antic", "Idle", "Loop");
                if (sa.Actor.IsPlaceholder) { go.transform.position = new Vector3(pos.x, pos.y - size.y * 0.5f, -0.05f); }
                UnityEngine.Object.Destroy(go, Mathf.Max(0.05f, life));
            }
            catch (Exception) { }
        }

        public static void Safe(Action a, string what)
        {
            try { a(); }
            catch (Exception e) { Modding.Logger.LogError("[Bilewater] Boss: " + what + " failed: " + e); }
        }
    }

    /// <summary>Like PlayMaker's SendRandomEventV3: weights, a cap on consecutive repeats ("max repeats") and a forced
    /// pick for an option that has not been chosen `missedMax` times in a row.</summary>
    public class RandomPicker
    {
        private readonly string[] names;
        private readonly float[] weights;
        private readonly int[] maxRepeat;
        private readonly int[] missedMax;
        private readonly int[] missed;
        private int last = -1;
        private int repeat;

        public RandomPicker(string[] names, float[] weights, int[] maxRepeat, int[] missedMax)
        {
            this.names = names;
            this.weights = weights;
            this.maxRepeat = maxRepeat;
            this.missedMax = missedMax;
            missed = new int[names.Length];
        }

        public string Next()
        {
            int choice = -1;
            for (int i = 0; i < names.Length; i++)
                if (missed[i] >= missedMax[i] && !(i == last && repeat >= maxRepeat[i])) { choice = i; break; }
            if (choice < 0)
            {
                float total = 0f;
                for (int i = 0; i < names.Length; i++) if (Eligible(i)) total += weights[i];
                if (total > 0f)
                {
                    float r = UnityEngine.Random.value * total;
                    for (int i = 0; i < names.Length; i++)
                    {
                        if (!Eligible(i)) continue;
                        choice = i;
                        r -= weights[i];
                        if (r <= 0f) break;
                    }
                }
                if (choice < 0) choice = (last + 1) % names.Length;
            }
            for (int i = 0; i < names.Length; i++) missed[i] = i == choice ? 0 : missed[i] + 1;
            if (choice == last) repeat++;
            else { last = choice; repeat = 1; }
            return names[choice];
        }

        private bool Eligible(int i)
        {
            return weights[i] > 0f && !(i == last && repeat >= maxRepeat[i]);
        }
    }
}
