using System;

namespace Bilewater.Core
{
    /// <summary>Logging to ModLog.txt with a "[Bilewater]" prefix. Never throws.</summary>
    public static class Log
    {
        private const string P = "[Bilewater] ";

        public static void Info(string m) { try { Modding.Logger.Log(P + m); } catch (Exception) { } }
        public static void Warn(string m) { try { Modding.Logger.LogWarn(P + m); } catch (Exception) { } }
        public static void Error(string m) { try { Modding.Logger.LogError(P + m); } catch (Exception) { } }
        public static void Error(string m, Exception e) { Error(m + ": " + e); }

        /// <summary>Only written when GlobalSettings.DebugLog is on.</summary>
        public static void Debug(string m)
        {
            if (BilewaterMod.GS != null && BilewaterMod.GS.DebugLog) Info("(debug) " + m);
        }
    }
}
