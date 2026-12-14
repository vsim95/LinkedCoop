using System;
using System.IO;
using BepInEx;
using HarmonyLib;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Each co-op copy keeps its saves in its own folder next to the linked game, seeded from a copy of the solo save.
    /// The solo save itself is never written. The game asks the engine for its save folder in several places
    /// (career save, level saves, the washing and mowing masks), so the answer itself is changed.
    /// </summary>
    public static class SaveRedirect
    {
        private static string original;
        private static string redirected;

        /// <summary>This copy's save folder.</summary>
        public static string Folder => redirected;

        /// <summary>
        /// Must run before anything else of the mod touches the game's code: the game notes its save folder down
        /// the first time its save code is used, and that has to happen with the co-op folder already in place.
        /// False means the folder could not be moved, and the game must not go on (it would write the solo save).
        /// </summary>
        public static bool Prepare(CoopConfig config, Harmony harmony)
        {
            // Read before the patch below is applied, so this is the real solo folder.
            original = Application.persistentDataPath;
            string target = Path.Combine(Paths.GameRootPath, "coop-saves", "P" + config.Player);
            bool isNew = !Directory.Exists(target);
            Directory.CreateDirectory(target);
            if (isNew)
            {
                try
                {
                    Seed(original, target, withLevels: config.IsHost);
                }
                catch (Exception ex)
                {
                    Plugin.Log("Could not copy the solo save (" + ex.Message + "); co-op starts from a new one.");
                }
            }
            redirected = target.Replace('\\', '/');
            harmony.Patch(AccessTools.PropertyGetter(typeof(Application), nameof(Application.persistentDataPath)),
                postfix: new HarmonyMethod(typeof(SaveRedirect), nameof(AnswerWithCoopFolder)));
            string answer = Application.persistentDataPath;
            var careerFolder = AccessTools.Field(typeof(SaveService), "Folder");
            string career = careerFolder?.GetValue(null) as string;
            if (careerFolder != null && career != redirected)
            {
                // The game noted the solo folder down before the mod got here; put the co-op one in its place.
                try
                {
                    careerFolder.SetValue(null, redirected);
                }
                catch (Exception ex)
                {
                    Plugin.Log("Could not move the career save: " + ex.Message);
                }
                career = careerFolder.GetValue(null) as string;
            }
            Plugin.Log($"Saves go to {answer} (career save: {career}).");
            return answer == redirected && career == redirected;
        }

        private static void AnswerWithCoopFolder(ref string __result)
        {
            if (redirected != null)
            {
                __result = redirected;
            }
        }

        /// <summary>Player 1 starts from the solo career and its unfinished levels. Player 2 only needs the career: its levels come from player 1.</summary>
        private static void Seed(string from, string to, bool withLevels)
        {
            if (!Directory.Exists(from))
            {
                return;
            }
            foreach (string name in new[] { "save.ls", "save_backup.ls" })
            {
                string source = Path.Combine(from, name);
                if (File.Exists(source))
                {
                    File.Copy(source, Path.Combine(to, name), overwrite: true);
                }
            }
            if (!withLevels)
            {
                return;
            }
            foreach (string levelFolder in Directory.GetDirectories(from))
            {
                string levelName = Path.GetFileName(levelFolder);
                if (!File.Exists(Path.Combine(levelFolder, "LevelSave_" + levelName + ".json")))
                {
                    continue; // Not a level's folder (the engine keeps other things here too).
                }
                string targetFolder = Path.Combine(to, levelName);
                Directory.CreateDirectory(targetFolder);
                foreach (string file in Directory.GetFiles(levelFolder))
                {
                    File.Copy(file, Path.Combine(targetFolder, Path.GetFileName(file)), overwrite: true);
                }
            }
            Plugin.Log("Co-op save started as a copy of the solo one.");
        }
    }
}
