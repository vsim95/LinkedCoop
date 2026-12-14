using System;
using System.Collections;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Keeps this copy at the frame rate cap and graphics level the app asked for.
    /// Nothing is written to the game's options file: what the player picked in the game's own options
    /// stays as it is, and is only turned down while this copy runs, never up.
    /// </summary>
    public static class Performance
    {
        // The game's Graphics dropdown is its list of quality levels, best first.
        private const string MediumName = "Balanced";
        private const string LowName = "Performant";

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

            // The game sets both again when its options screen loads and when the player changes them there.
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
                    if (level >= 0 && QualitySettings.GetQualityLevel() < level)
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

        /// <summary>The quality level for "medium" or "low", or -1 to leave the game's own.</summary>
        private static int FindLevel(string graphics)
        {
            if (graphics != "medium" && graphics != "low")
            {
                return -1;
            }
            string[] names = QualitySettings.names;
            int found = Array.FindIndex(names, name => string.Equals(name, graphics == "low" ? LowName : MediumName, StringComparison.OrdinalIgnoreCase));
            if (found >= 0)
            {
                return found;
            }
            // A game update renamed the levels: go by place instead, last is lightest.
            return graphics == "low" ? names.Length - 1 : Math.Min(1, names.Length - 1);
        }
    }
}
