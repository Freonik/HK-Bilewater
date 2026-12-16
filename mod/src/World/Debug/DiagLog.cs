// Rate-limited error logging for per-frame debug code: one entry per key every 10 s, with the number of repeats.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bilewater.World.Diag
{
    internal static class DiagLog
    {
        private const float Interval = 10f;
        private static readonly Dictionary<string, float> next = new Dictionary<string, float>();
        private static readonly Dictionary<string, int> suppressed = new Dictionary<string, int>();

        public static void Error(string key, Exception e)
        {
            try
            {
                float now = Time.realtimeSinceStartup;
                float t;
                if (next.TryGetValue(key, out t) && now < t)
                {
                    int n;
                    suppressed.TryGetValue(key, out n);
                    suppressed[key] = n + 1;
                    return;
                }
                next[key] = now + Interval;
                int skipped;
                suppressed.TryGetValue(key, out skipped);
                suppressed[key] = 0;
                Bilewater.Core.Log.Error("Debug tools: " + key + (skipped > 0 ? " (" + skipped + " more since last report)" : ""), e);
            }
            catch (Exception) { }
        }
    }
}
