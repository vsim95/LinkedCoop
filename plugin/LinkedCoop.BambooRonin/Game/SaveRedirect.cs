using System;
using System.IO;
using System.Runtime.CompilerServices;
using BambooRonin.Core.GameState;
using BepInEx;
using HarmonyLib;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Each co-op player gets a save of their own next to the linked game folder,
    /// so the solo save (and its Steam Cloud copy) is never written by a co-op session.
    /// </summary>
    public static class SaveRedirect
    {
        public static string Folder { get; private set; }

        public static void Prepare(CoopConfig config)
        {
            Folder = Path.Combine(Paths.GameRootPath, "coop-saves", "P" + config.Player);
            Directory.CreateDirectory(Folder);
            string coopSave = Path.Combine(Folder, "profile_save.sav");
            string soloSave = Path.Combine(Application.persistentDataPath, "profile_save.sav");
            if (!File.Exists(coopSave) && File.Exists(soloSave))
            {
                // Start from the solo profile so unlocked katanas, maps and vows are there.
                File.Copy(soloSave, coopSave);
                Plugin.Log("Co-op save created from a copy of the solo save.");
            }
        }

        public static void Verify()
        {
            RuntimeHelpers.RunClassConstructor(typeof(SaveManager).TypeHandle);
            string path = SaveManager.FilePath;
            if (path.StartsWith(Folder, StringComparison.OrdinalIgnoreCase))
            {
                Plugin.Log("Saves go to " + path);
                return;
            }
            // The game created its save store before this mod loaded: swap it.
            AccessTools.Field(typeof(SaveManager), "Files").SetValue(null, new SaveFileStore(Path.Combine(Folder, "profile_save.sav")));
            AccessTools.Field(typeof(SaveManager), "profile").SetValue(null, null);
            Plugin.Log("Save store swapped after the fact; saves go to " + SaveManager.FilePath);
        }

        [HarmonyPatch(typeof(SaveFileStore), MethodType.Constructor, new[] { typeof(string) })]
        private static class SaveFileStoreConstructorPatch
        {
            private static void Prefix(ref string savePath)
            {
                if (Folder != null && !savePath.StartsWith(Folder, StringComparison.OrdinalIgnoreCase))
                {
                    savePath = Path.Combine(Folder, Path.GetFileName(savePath));
                }
            }
        }
    }
}
