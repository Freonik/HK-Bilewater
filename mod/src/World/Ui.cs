// Area and boss titles through the vanilla "Area Title Control" FSM on AreaTitle.instance (the same calls as
// AreaTitleController.VisitPause/UnvisitPause: SetActive(true), then FSMUtility.SetBool/SetString on GetFSM).
// The FSM reads "<Area Event>_SUPER/_MAIN/_SUB" from the "Titles" sheet; Ui.OnLanguageGet answers those keys.
using System;
using System.Collections;
using Bilewater.Core;
using UnityEngine;

namespace Bilewater.World
{
    public static class Ui
    {
        public const string AreaKey = "BILEWATER";
        public const string BossKey = "BILEWATER_BOSS";
        private static string bossMain = "", bossSub = "";

        private static void Show(string areaEvent, bool visited, bool displayRight)
        {
            if (AreaTitle.instance == null) { Log.Warn("AreaTitle not available, title skipped."); return; }
            GameObject title = AreaTitle.instance.gameObject;
            title.SetActive(true);
            PlayMakerFSM fsm = FSMUtility.GetFSM(title);
            if (fsm == null) { Log.Warn("Area Title FSM not found."); return; }
            FSMUtility.SetBool(fsm, "Visited", visited);
            FSMUtility.SetBool(fsm, "NPC Title", false);
            FSMUtility.SetBool(fsm, "Display Right", displayRight);
            FSMUtility.SetString(fsm, "Area Event", areaEvent);
        }

        /// <summary>"Bilewater" title: large the first time in this save, small afterwards.</summary>
        public static void ShowAreaTitle()
        {
            try
            {
                SaveData ls = BilewaterMod.LS;
                bool first = ls != null && !ls.visitedTitle;
                Show(AreaKey, !first, false);
                if (ls != null) ls.visitedTitle = true;
            }
            catch (Exception e) { Log.Error("Ui.ShowAreaTitle", e); }
        }

        /// <summary>Small right-side boss title, e.g. ("Groal", "the Great").</summary>
        public static void ShowBossTitle(string main, string sub)
        {
            try
            {
                bossMain = main ?? "";
                bossSub = sub ?? "";
                Show(BossKey, true, true);
            }
            catch (Exception e) { Log.Error("Ui.ShowBossTitle", e); }
        }

        internal static IEnumerator AreaTitleDelayed(float delay)
        {
            yield return new WaitForSeconds(delay);
            HeroController h = HeroController.instance;
            if (RoomBuilder.Current != null && h != null && !h.cState.dead) ShowAreaTitle();
        }

        /// <summary>ModHooks.LanguageGetHook handler.</summary>
        internal static string OnLanguageGet(string key, string sheet, string orig)
        {
            if (sheet != "Titles" || key == null || !key.StartsWith(AreaKey, StringComparison.Ordinal)) return orig;
            switch (key)
            {
                case AreaKey + "_MAIN": return "Bilewater";
                case AreaKey + "_SUB": return "";
                case AreaKey + "_SUPER": return "";
                case BossKey + "_MAIN": return bossMain;
                case BossKey + "_SUB": return bossSub;
                case BossKey + "_SUPER": return "";
                default: return orig;
            }
        }
    }
}
