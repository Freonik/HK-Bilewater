// CONTRACT FILE. Frame animator for a SpriteRenderer, driven by ActorSprites clips.
using System;
using UnityEngine;

namespace Bilewater.Actors
{
    public class SpriteAnimator : MonoBehaviour
    {
        public SpriteRenderer Renderer;
        public ActorSprites Actor;

        public AnimClip Current { get; private set; }
        public bool Finished { get; private set; }
        public int FrameIndex { get; private set; }
        /// <summary>Called once when a non-looping clip reaches its last frame.</summary>
        public event Action<AnimClip> ClipFinished;

        private float timer;

        /// <summary>Plays the first matching clip (see ActorSprites.Find). Restarts only if a different clip is
        /// chosen or restart is true. Returns the duration in seconds of the clip (0 when nothing matched),
        /// so AI code can wait for it.</summary>
        public float Play(bool restart, params string[] candidates)
        {
            AnimClip clip = Actor != null ? Actor.Find(candidates) : null;
            if (clip == null)
            {
                // Keep showing whatever we had (or the first clip) so the actor never disappears.
                if (Current == null && Actor != null)
                    foreach (AnimClip any in Actor.Clips.Values) { SetClip(any); break; }
                return 0f;
            }
            if (clip != Current || restart) SetClip(clip);
            return clip.Frames.Count / Mathf.Max(0.01f, clip.Fps);
        }

        public float Play(params string[] candidates) { return Play(false, candidates); }

        public bool Has(params string[] candidates) { return Actor != null && Actor.Find(candidates) != null; }

        private void SetClip(AnimClip clip)
        {
            Current = clip;
            FrameIndex = 0;
            timer = 0f;
            Finished = false;
            Apply();
        }

        private void Apply()
        {
            if (Renderer != null && Current != null && Current.Frames.Count > 0)
                Renderer.sprite = Current.Frames[Mathf.Clamp(FrameIndex, 0, Current.Frames.Count - 1)];
        }

        private void Update()
        {
            if (Current == null || Finished || Current.Frames.Count <= 1) return;
            timer += Time.deltaTime;
            float frameTime = 1f / Mathf.Max(0.01f, Current.Fps);
            while (timer >= frameTime)
            {
                timer -= frameTime;
                FrameIndex++;
                if (FrameIndex >= Current.Frames.Count)
                {
                    if (Current.Loop) FrameIndex = 0;
                    else
                    {
                        FrameIndex = Current.Frames.Count - 1;
                        Finished = true;
                        Apply();
                        if (ClipFinished != null) ClipFinished(Current);
                        return;
                    }
                }
            }
            Apply();
        }
    }
}
