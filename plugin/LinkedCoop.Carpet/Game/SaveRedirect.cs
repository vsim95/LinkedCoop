using System;
using System.IO;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Each co-op copy keeps its save in its own folder next to the linked game, seeded from a copy of the solo save.
    /// The solo save itself is never written.
    /// </summary>
    public static class SaveRedirect
    {
        private static string original;
        private static string redirected;

        public static void Prepare(CoopConfig config)
        {
            original = Application.persistentDataPath.Replace('\\', '/');
            redirected = Path.Combine(Paths.GameRootPath, "coop-saves", "P" + config.Player).Replace('\\', '/');
            Directory.CreateDirectory(redirected);
            foreach (string name in new[] { "SaveFile.es3", "OptionFile.es3" })
            {
                string source = Path.Combine(original, name);
                string target = Path.Combine(redirected, name);
                if (!File.Exists(target) && File.Exists(source))
                {
                    File.Copy(source, target);
                    Plugin.Log($"Co-op save {name} started as a copy of the solo one.");
                }
            }
            try
            {
                Type io = AccessTools.TypeByName("ES3Internal.ES3IO");
                FieldInfo field = AccessTools.Field(io, "persistentDataPath");
                field.SetValue(null, redirected);
                Plugin.Log($"Saves go to {field.GetValue(null)}.");
            }
            catch (Exception ex)
            {
                Plugin.Log("Could not move the save folder directly (" + ex.Message + "); relying on the path patch.");
            }
        }

        private static string Redirect(string path)
        {
            if (string.IsNullOrEmpty(path) || redirected == null)
            {
                return path;
            }
            string normal = path.Replace('\\', '/');
            return normal.StartsWith(original, StringComparison.OrdinalIgnoreCase) ? redirected + normal.Substring(original.Length) : path;
        }

        /// <summary>Second line of defence: whatever path the save library works out, it ends up in the co-op folder.</summary>
        [HarmonyPatch(typeof(ES3Settings), nameof(ES3Settings.FullPath), MethodType.Getter)]
        private static class FullPathPatch
        {
            private static void Postfix(ref string __result)
            {
                __result = Redirect(__result);
            }
        }

        /// <summary>The title screen deletes a broken save by its solo path; point that at the co-op copy.</summary>
        [HarmonyPatch(typeof(TitleScene), "DeleteFile")]
        private static class DeleteFilePatch
        {
            private static bool Prefix(string fileName)
            {
                string path = Path.Combine(redirected, fileName);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                return false;
            }
        }
    }
}
