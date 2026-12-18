using HarmonyLib;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// When its window loses focus, ForgeTax slows itself to 15 frames a second and stops reading input. In co-op only one
    /// of the two windows can have focus, and the controller player's never does, so both copies are told they have it.
    /// The keyboard and mouse still only reach the window Windows gives them to.
    /// </summary>
    internal static class Focus
    {
        [HarmonyPatch(typeof(Application), nameof(Application.isFocused), MethodType.Getter)]
        private static class IsFocusedPatch
        {
            private static bool Prefix(ref bool __result)
            {
                __result = true;
                return false;
            }
        }

        /// <summary>The game also hears about focus changes directly; those are dropped too.</summary>
        [HarmonyPatch(typeof(ForgeFramePacing), nameof(ForgeFramePacing.OnApplicationFocus))]
        private static class PacingFocusPatch
        {
            private static bool Prefix() => false;
        }

        [HarmonyPatch(typeof(GPT6FirstPerson), nameof(GPT6FirstPerson.OnApplicationFocus))]
        private static class WalkerFocusPatch
        {
            private static bool Prefix() => false;
        }
    }
}
