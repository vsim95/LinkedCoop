using HarmonyLib;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// The game only lets a player move while its window holds the mouse cursor, and there is one cursor for two copies.
    /// The controller player's copy never takes it: it only remembers that the game wanted it and says it has it.
    /// </summary>
    internal static class CursorShare
    {
        private static CursorLockMode wanted = CursorLockMode.None;
        private static bool wantedVisible = true;
        private static string lastReported;

        /// <summary>True while the game shows a mouse pointer: a menu, a shop, the title screen.</summary>
        internal static bool WantsPointer => wantedVisible && wanted != CursorLockMode.Locked;

        private static void Report()
        {
            string now = $"cursor {wanted}, {(wantedVisible ? "shown" : "hidden")}";
            if (now != lastReported)
            {
                lastReported = now;
                Plugin.Log($"The game wants the {now}.");
            }
        }

        private static bool IsPretending => Plugin.Coop.Input == "pad" || Plugin.Coop.Bot;

        [HarmonyPatch(typeof(Cursor), nameof(Cursor.lockState), MethodType.Getter)]
        private static class GetLockPatch
        {
            private static bool Prefix(ref CursorLockMode __result)
            {
                __result = wanted;
                return !IsPretending;
            }
        }

        [HarmonyPatch(typeof(Cursor), nameof(Cursor.lockState), MethodType.Setter)]
        private static class SetLockPatch
        {
            private static bool Prefix(CursorLockMode value)
            {
                wanted = value;
                Report();
                return !IsPretending;
            }
        }

        [HarmonyPatch(typeof(Cursor), nameof(Cursor.visible), MethodType.Setter)]
        private static class SetVisiblePatch
        {
            private static bool Prefix(bool value)
            {
                wantedVisible = value;
                Report();
                return !IsPretending;
            }
        }
    }
}
