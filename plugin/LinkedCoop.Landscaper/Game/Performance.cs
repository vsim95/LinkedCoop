using System;
using System.Collections;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Keeps this copy at the frame rate cap and graphics level the app asked for.
    /// Nothing is written to the game's options: what the player picked in the game's own options
    /// stays as it is, and is only turned down while this copy runs, never up.
    /// </summary>
    public static class Performance
    {
        public static IEnumerator Keep()
        {
            CoopConfig config = Plugin.Config;
            int cap = config.Fps;
            int level = FindLevel(config.Graphics);
            if (cap <= 0 && level < 0)
            {
                yield break;
            }
            Plugin.Log($"Lighter copy: frame rate cap {(cap > 0 ? cap.ToString() : "none")}, graphics level {(level >= 0 ? $"'{QualitySettings.names[level]}'" : "game's own")} of [{string.Join(", ", QualitySettings.names)}].");

            // The game sets both again when a save loads and when the player changes its options.
            var wait = new WaitForSecondsRealtime(1f);
            while (true)
            {
                try
                {
                    if (cap > 0)
                    {
                        if (QualitySettings.vSyncCount != 0)
                        {
                            QualitySettings.vSyncCount = 0; // With it on, the frame rate cap is ignored.
                        }
                        if (Application.targetFrameRate <= 0 || Application.targetFrameRate > cap)
                        {
                            Application.targetFrameRate = cap;
                        }
                    }
                    if (level >= 0 && QualitySettings.GetQualityLevel() > level)
                    {
                        QualitySettings.SetQualityLevel(level);
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogProblem("Performance", ex);
                    yield break;
                }
                yield return wait;
            }
        }

        /// <summary>
        /// The quality level for "medium" or "low", or -1 to leave the game's own.
        /// The game's levels run lightest first, the usual order for this engine.
        /// </summary>
        private static int FindLevel(string graphics)
        {
            int count = QualitySettings.names.Length;
            if (count == 0)
            {
                return -1;
            }
            if (graphics == "low")
            {
                return 0;
            }
            if (graphics == "medium")
            {
                return Math.Max(0, (count - 1) / 2);
            }
            return -1;
        }
    }
}
