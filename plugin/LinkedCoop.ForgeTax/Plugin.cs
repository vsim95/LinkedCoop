using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using LinkedCoop.Core;
using LinkedCoop.Game;
using UnityEngine;

namespace LinkedCoop
{
    [BepInPlugin("linkedcoop.forgetax", "LinkedCoop for ForgeTax", "0.1.0")]
    public class Plugin : BasePlugin
    {
        public static CoopConfig Coop;

        private static ManualLogSource logger;
        private static StreamWriter logFile;

        public override void Load()
        {
            logger = base.Log;
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--coop-prepare") >= 0)
            {
                // The app starts one hidden copy like this first. Getting here means the mod loader has finished its
                // one-time work for this game version, which two copies can't do at the same time.
                string ready = Path.Combine(Paths.GameRootPath, "coop-logs");
                Directory.CreateDirectory(ready);
                File.WriteAllText(Path.Combine(ready, "prepared.txt"), "ready");
                System.Diagnostics.Process.GetCurrentProcess().Kill();
                return;
            }
            Coop = CoopConfig.FromArgs(Environment.GetCommandLineArgs());
            if (!Coop.Enabled)
            {
                logger.LogInfo("Started without --coop-player, so the co-op link stays off.");
                return;
            }
            OpenLog();
            Log($"Player {Coop.Player} ({(Coop.IsHost ? "host" : "guest")}), input '{Coop.Input}', port {Coop.Port}, monitor {Coop.Monitor}, frame rate cap {(Coop.Fps > 0 ? Coop.Fps.ToString() : "none")}, graphics '{(Coop.Graphics.Length > 0 ? Coop.Graphics : "game's own")}'.");
            SaveRedirect.Prepare(Coop);

            // One class at a time: if a game update breaks one hook, the log names it. Without the save hook nothing may run.
            var harmony = new Harmony("linkedcoop.forgetax");
            harmony.CreateClassProcessor(typeof(SaveRedirect.DataPathPatch)).Patch();
            if (Application.persistentDataPath != SaveRedirect.Folder)
            {
                Log("PROBLEM: the save redirect doesn't work in this game version, so the game is closed to protect the solo save.");
                System.Diagnostics.Process.GetCurrentProcess().Kill();
                return;
            }
            foreach (Type type in typeof(Plugin).Assembly.GetTypes())
            {
                if (type == typeof(SaveRedirect.DataPathPatch) || type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0)
                {
                    continue;
                }
                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                }
                catch (Exception ex)
                {
                    LogProblem("hook " + type.Name, ex);
                }
            }
            AddComponent<Runner>();
        }

        private static void OpenLog()
        {
            try
            {
                string folder = Path.Combine(Paths.GameRootPath, "coop-logs");
                Directory.CreateDirectory(folder);
                logFile = new StreamWriter(Path.Combine(folder, $"P{Coop.Player}.log"), append: false) { AutoFlush = true };
            }
            catch (Exception ex)
            {
                logger.LogWarning("No co-op log file: " + ex.Message);
            }
        }

        public static new void Log(string message)
        {
            logger.LogInfo(message);
            try
            {
                lock (logger)
                {
                    logFile?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {message}");
                }
            }
            catch
            {
            }
        }

        private static readonly Dictionary<string, int> problemCounts = new Dictionary<string, int>();

        /// <summary>Logs a failure in full the first few times, so one broken step can't flood the log.</summary>
        public static void LogProblem(string where, Exception ex)
        {
            problemCounts.TryGetValue(where, out int count);
            problemCounts[where] = count + 1;
            if (count < 3)
            {
                Log($"PROBLEM in {where}: {ex}");
            }
        }
    }

    /// <summary>Gives the mod its turn every frame.</summary>
    public class Runner : MonoBehaviour
    {
        private bool isStarted;
        private GUIStyle style;

        public Runner(IntPtr pointer) : base(pointer)
        {
        }

        private void Update()
        {
            try
            {
                if (!isStarted)
                {
                    isStarted = true;
                    InputSplit.Apply(Plugin.Coop);
                    Session.Start(Plugin.Coop);
                }
                InputSplit.Update();
                CopySettings.Update(Plugin.Coop);
                Session.Update();
            }
            catch (Exception ex)
            {
                Plugin.LogProblem("Update", ex);
            }
        }

        private void OnApplicationQuit()
        {
            Session.Stop();
        }

        private void OnGUI()
        {
            GUI.depth = -10000;
            PadBridge.DrawPointer();
            string text = Session.GetStatusText();
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            if (style == null)
            {
                style = new GUIStyle();
                style.fontSize = 18;
                style.alignment = TextAnchor.UpperCenter;
                style.fontStyle = FontStyle.Bold;
            }
            style.normal.textColor = Color.white;
            GUI.Box(new Rect(Screen.width / 2f - 260f, Screen.height - 38f, 520f, 32f), string.Empty);
            GUI.Label(new Rect(0f, Screen.height - 34f, Screen.width, 30f), text, style);
        }
    }
}
