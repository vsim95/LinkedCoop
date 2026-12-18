using HarmonyLib;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// The game switches vertical sync off every frame and only caps the frame rate, so pictures change while the screen
    /// is still drawing the last one. On a 60 Hz screen at 60 frames that is one tear that creeps over the whole picture,
    /// and a controller's steady turn shows it at its worst. Player 2's copy therefore draws in step with its screen: at
    /// the frame rate the game or the app asks for, or the nearest one the screen can show evenly.
    /// </summary>
    internal static class Smooth
    {
        private static int refreshes;
        private static int lastWanted;
        private static double lastRefreshRate;
        private static float measuredFrom;
        private static int framesFrom;
        private static int nextRefreshes;

        internal static bool IsOn => Plugin.Coop != null && !Plugin.Coop.IsHost;

        /// <summary>How many screen refreshes each picture stays up: 1 at 60 frames on a 60 Hz screen, 3 on a 180 Hz one.</summary>
        internal static int RefreshesPerFrame(double refreshRate, int frameRate) =>
            frameRate <= 0 || refreshRate <= 0 ? 1 : Mathf.Clamp((int)System.Math.Round(refreshRate / frameRate), 1, 4);

        private static void Use(int count, string reason)
        {
            refreshes = count;
            nextRefreshes = 0;
            measuredFrom = Time.unscaledTime;
            framesFrom = Time.frameCount;
            Plugin.Log($"Drawing in step with the screen, {count} refresh(es) a picture, for {reason}.");
        }

        /// <summary>
        /// With two unlike screens Windows can keep a window in step with the faster one, whichever it is on. So the real
        /// pace counts in the end: when two seconds in a row say another number fits better, that one is used.
        /// </summary>
        private static void Measure(int wanted)
        {
            float time = Time.unscaledTime - measuredFrom;
            if (time < 1f)
            {
                return;
            }
            float frames = (Time.frameCount - framesFrom) / time;
            measuredFrom = Time.unscaledTime;
            framesFrom = Time.frameCount;
            int better = RefreshesPerFrame(frames * refreshes, wanted);
            if (better != refreshes && better == nextRefreshes)
            {
                Use(better, $"{frames:0} frames a second measured, {wanted} wanted");
                return;
            }
            nextRefreshes = better;
        }

        [HarmonyPatch(typeof(ForgeFramePacing), nameof(ForgeFramePacing.Method_Private_Void_0))]
        private static class PacingPatch
        {
            private static bool Prefix()
            {
                if (!IsOn)
                {
                    return true;
                }
                int wanted = ForgeUserSettings.prop_ForgeSettingsData_0?.frameRate ?? 60;
                if (Plugin.Coop.Fps > 0)
                {
                    wanted = wanted <= 0 ? Plugin.Coop.Fps : Mathf.Min(wanted, Plugin.Coop.Fps);
                }
                double refreshRate = Screen.currentResolution.refreshRateRatio.value;
                if (refreshes == 0 || wanted != lastWanted || refreshRate != lastRefreshRate)
                {
                    lastWanted = wanted;
                    lastRefreshRate = refreshRate;
                    Use(RefreshesPerFrame(refreshRate, wanted), $"a {refreshRate:0} Hz screen");
                }
                Measure(wanted);
                if (QualitySettings.vSyncCount != refreshes)
                {
                    QualitySettings.vSyncCount = refreshes;
                }
                if (Application.targetFrameRate != wanted)
                {
                    Application.targetFrameRate = wanted; // Not used while in step with the screen; only a fallback.
                }
                if (!Application.runInBackground)
                {
                    Application.runInBackground = true;
                }
                return false;
            }
        }
    }
}
