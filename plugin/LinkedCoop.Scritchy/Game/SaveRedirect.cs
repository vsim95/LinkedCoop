using System;
using System.IO;
using BepInEx;
using HarmonyLib;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Co-op has its own save next to the linked game, started from a copy of the solo one. The solo save is never written.
    /// Player 1's save is the co-op save. Player 2 gets a copy of it over the link and never writes one.
    /// </summary>
    public static class SaveRedirect
    {
        public const string SaveName = "save.json";
        public static string Folder { get; private set; }
        public static string SavePath => Path.Combine(Folder, SaveName);

        public static void Prepare(CoopConfig config)
        {
            string original = Application.persistentDataPath;
            Folder = Path.Combine(Paths.GameRootPath, "coop-saves", "P" + config.Player);
            Directory.CreateDirectory(Folder);
            string source = Path.Combine(original, SaveName);
            if (config.IsHost && !File.Exists(SavePath) && File.Exists(source))
            {
                File.Copy(source, SavePath);
                Plugin.Log("The co-op save started as a copy of the solo one.");
            }
            Plugin.Log("Saves go to " + Folder);
        }

        /// <summary>Player 2: put player 1's save where the game will look for it, with no older files left to prefer.</summary>
        public static void Replace(byte[] save)
        {
            foreach (string file in Directory.GetFiles(Folder))
            {
                if (file.Contains(".json", StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(file);
                }
            }
            File.WriteAllBytes(SavePath, save);
        }

        /// <summary>Every save path in the game is built from this folder.</summary>
        [HarmonyPatch(typeof(Application), nameof(Application.persistentDataPath), MethodType.Getter)]
        public static class DataPathPatch
        {
            private static void Postfix(ref string __result) => __result = Folder;
        }

        [HarmonyPatch(typeof(SaveManager), nameof(SaveManager.SaveNow))]
        private static class SaveNowPatch
        {
            private static bool Prefix() => Plugin.Coop.IsHost;
        }

        [HarmonyPatch(typeof(AutoSaver), nameof(AutoSaver.Save))]
        private static class AutoSavePatch
        {
            private static bool Prefix() => Plugin.Coop.IsHost;
        }
    }
}
