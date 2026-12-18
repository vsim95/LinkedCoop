using HarmonyLib;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>Notes in the log when the pause menu opens and closes and which of its buttons is pressed.</summary>
    internal static class MenuLog
    {
        /// <summary>A player in the pause menu isn't done for the day, so the bell waits for them.</summary>
        internal static bool IsPauseOpen { get; private set; }

        [HarmonyPatch(typeof(ForgeLanguageMenu), nameof(ForgeLanguageMenu.Method_Public_Void_0))]
        private static class OpenPatch
        {
            private static void Postfix()
            {
                IsPauseOpen = true;
                Plugin.Log("Pause menu opened.");
            }
        }

        [HarmonyPatch(typeof(ForgeLanguageMenu), nameof(ForgeLanguageMenu.Method_Public_Void_2))]
        private static class ClosePatch
        {
            private static void Postfix()
            {
                IsPauseOpen = false;
                Plugin.Log("Pause menu closed.");
            }
        }

        [HarmonyPatch(typeof(ForgeLanguageMenu), nameof(ForgeLanguageMenu.Method_Private_Boolean_Rect_String_Boolean_0))]
        private static class ButtonPatch
        {
            private static void Postfix(string _2, bool __result)
            {
                if (__result)
                {
                    Plugin.Log($"Pause menu button pressed: {_2}");
                }
            }
        }

        [HarmonyPatch(typeof(ForgeLanguageMenu), nameof(ForgeLanguageMenu.Method_Private_Boolean_Rect_Boolean_0))]
        private static class OtherButtonPatch
        {
            private static void Postfix(Rect _1, bool __result)
            {
                if (__result)
                {
                    Plugin.Log($"Pause menu control pressed at {_1}.");
                }
            }
        }
    }
}
