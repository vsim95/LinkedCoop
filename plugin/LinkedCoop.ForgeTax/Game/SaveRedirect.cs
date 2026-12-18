using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using BepInEx;
using HarmonyLib;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Each co-op player has a folder of their own next to the linked game. The solo save is never written.
    ///
    /// The game saves the whole day as it is played and picks it up again at the next start, so co-op does the same.
    /// Player 1's save is the shared run: player 2's copy starts from a copy of it, keeping only where player 2 stands,
    /// so both copies always pick up the very same day. With no run of player 1's, both start a new one.
    /// </summary>
    public static class SaveRedirect
    {
        private const string RunFile = "run_release24_v1_1.json";

        public static string Folder { get; private set; }

        /// <summary>This copy picked up a saved day rather than starting a new run.</summary>
        internal static bool IsResuming { get; private set; }

        public static void Prepare(CoopConfig config)
        {
            string original = Path.Combine(Application.persistentDataPath, "Save");
            string prefix = config.Bot ? "Test" : "P";
            Folder = Path.Combine(Paths.GameRootPath, "coop-saves", prefix + config.Player);
            string saves = Path.Combine(Folder, "Save");
            bool isTestResume = Array.IndexOf(Environment.GetCommandLineArgs(), "--coop-resume") >= 0;
            if (config.Bot && !isTestResume && Directory.Exists(saves))
            {
                Directory.Delete(saves, true);
            }
            Directory.CreateDirectory(saves);
            // The solo game's settings and "tutorial seen" come along the first time.
            foreach (string name in new[] { "settings.json", "tutorial.json" })
            {
                string source = Path.Combine(original, name);
                string target = Path.Combine(saves, name);
                if (!File.Exists(target) && File.Exists(source))
                {
                    File.Copy(source, target);
                }
            }
            Plugin.Log("Saves go to " + Folder);

            if (config.IsHost)
            {
                JsonObject own = ReadRun(Path.Combine(saves, RunFile));
                IsResuming = IsActive(own);
                Plugin.Log(IsResuming ? $"Picking up the saved run at day {Round(own)}." : "No saved run: a new one starts.");
                return;
            }
            string hostSaves = Path.Combine(Paths.GameRootPath, "coop-saves", prefix + "1", "Save");
            JsonObject host = ReadRun(Path.Combine(hostSaves, RunFile)) ?? ReadRun(Path.Combine(hostSaves, RunFile + ".previous"));
            if (!IsActive(host))
            {
                foreach (string run in Directory.GetFiles(saves, "run_*"))
                {
                    File.Delete(run);
                }
                Plugin.Log("Player 1 has no saved run: a new one starts.");
                return;
            }
            JsonObject own2 = ReadRun(Path.Combine(saves, RunFile));
            JsonObject shared = Payload(host);
            bool isSameRun = own2 != null && IsSameDay(Payload(own2), shared);
            if (isSameRun)
            {
                JsonObject mine = Payload(own2);
                shared["playerEye"] = Clone(mine["playerEye"]);
                shared["playerRotation"] = Clone(mine["playerRotation"]);
            }
            else
            {
                // Player 2's own place in the room: in front of their anvil, looking at it.
                shared["playerEye"] = new JsonObject { ["x"] = 1.26, ["y"] = shared["playerEye"]?["y"]?.GetValue<double>() ?? 1.75, ["z"] = 0.9 };
                shared["playerRotation"] = new JsonObject { ["x"] = 0.0, ["y"] = 0.0, ["z"] = 0.0, ["w"] = 1.0 };
            }
            // Never back at work: the game would put player 2 at the room's own anvil, which only moves to player 2's
            // place once the day is under way. They step up to their anvil again, as after walking away from it.
            shared["working"] = false;
            WriteRun(Path.Combine(saves, RunFile), shared);
            WriteRun(Path.Combine(saves, RunFile + ".previous"), shared);
            IsResuming = true;
            Plugin.Log($"Picking up player 1's saved run at day {Round(host)}" + (isSameRun ? "." : ", from player 2's spot by their anvil."));
        }

        private static JsonNode Clone(JsonNode node) => node == null ? null : JsonNode.Parse(node.ToJsonString());

        private static bool IsActive(JsonObject file)
        {
            JsonObject payload = Payload(file);
            return payload != null && payload["active"]?.GetValue<bool>() == true;
        }

        private static int Round(JsonObject file) => Payload(file)?["campaign"]?["round"]?.GetValue<int>() ?? 0;

        private static bool IsSameDay(JsonObject a, JsonObject b) =>
            a?["campaign"]?["anonymousRunId"]?.ToJsonString() == b?["campaign"]?["anonymousRunId"]?.ToJsonString()
            && a?["campaign"]?["round"]?.ToJsonString() == b?["campaign"]?["round"]?.ToJsonString();

        private static JsonObject Payload(JsonObject file)
        {
            try
            {
                string text = file?["payload"]?.GetValue<string>();
                return text == null ? null : JsonNode.Parse(text) as JsonObject;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>A run file whose checksum holds, or null. Tried a few times, as player 1 may be writing it.</summary>
        private static JsonObject ReadRun(string path)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (!File.Exists(path))
                    {
                        return null;
                    }
                    var file = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                    string payload = file?["payload"]?.GetValue<string>();
                    if (payload != null && file["checksum"]?.GetValue<string>() == Checksum(payload))
                    {
                        return file;
                    }
                }
                catch (Exception)
                {
                }
                Thread.Sleep(200);
            }
            return null;
        }

        private static void WriteRun(string path, JsonObject payload)
        {
            string text = payload.ToJsonString();
            var file = new JsonObject { ["version"] = 1, ["payload"] = text, ["checksum"] = Checksum(text) };
            File.WriteAllText(path, file.ToJsonString());
        }

        /// <summary>The game checks a run file with the SHA-256 of its payload.</summary>
        private static string Checksum(string payload) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));

        /// <summary>Every save path in the game is built from this folder.</summary>
        [HarmonyPatch(typeof(Application), nameof(Application.persistentDataPath), MethodType.Getter)]
        public static class DataPathPatch
        {
            private static void Postfix(ref string __result) => __result = Folder;
        }
    }
}
