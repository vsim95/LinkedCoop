using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using HarmonyLib;
using LinkedCoop.Core;
using LinkedCoop.Game;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LinkedCoop
{
    [BepInPlugin("linkedcoop.landscaper", "LinkedCoop for Landscaper Simulator", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public new static CoopConfig Config;

        private static StreamWriter logFile;
        private static Plugin instance;
        /// <summary>Something that can run the mod's coroutines.</summary>
        public static MonoBehaviour Runner => instance;
        private GUIStyle overlayStyle;
        private bool isStarted;

        private void Awake()
        {
            instance = this;
            Config = CoopConfig.FromArgs(Environment.GetCommandLineArgs());
            if (!Config.Enabled)
            {
                Logger.LogInfo("Started without --coop-player, so the co-op link stays off.");
                return;
            }
            OpenLog();
            Log($"Player {Config.Player} ({(Config.IsHost ? "host" : "guest")}), input '{Config.Input}', port {Config.Port}, monitor {Config.Monitor}, frame rate cap {(Config.Fps > 0 ? Config.Fps.ToString() : "none")}, graphics '{(Config.Graphics.Length > 0 ? Config.Graphics : "game's own")}'.");

            var harmony = new Harmony("linkedcoop.landscaper");
            if (!SaveRedirect.Prepare(Config, harmony))
            {
                // Better no co-op than co-op that writes over the player's own save.
                Log("PROBLEM: the save folder could not be moved to the co-op one. Closing this copy so the solo save is left alone.");
                Config.Player = 0;
                Application.Quit();
                return;
            }
            harmony.PatchAll(typeof(Plugin).Assembly);
            SceneManager.sceneLoaded += (scene, mode) =>
            {
                InputSplit.Apply(Config);
                if (mode == LoadSceneMode.Single)
                {
                    Session.OnSceneLoaded(scene.name);
                }
            };
        }

        private void Update()
        {
            if (Config == null || !Config.Enabled)
            {
                return;
            }
            if (!isStarted)
            {
                // Awake runs while the engine is still starting up (coroutines crash there),
                // so everything that needs a running engine starts on the first frame.
                isStarted = true;
                InputSplit.Apply(Config);
                StartCoroutine(Performance.Keep());
                Session.Start(Config);
                StartCoroutine(PlaceWindow());
            }
            try
            {
                InputGuard.Update(Config);
                Session.Update();
            }
            catch (Exception ex)
            {
                LogProblem("Update", ex);
            }
        }

        private void OnApplicationQuit()
        {
            Session.Stop();
        }

        private void OnGUI()
        {
            if (Config == null || !Config.Enabled)
            {
                return;
            }
            string text = Session.GetStatusText();
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            overlayStyle ??= new GUIStyle(GUI.skin.label) { fontSize = 18, alignment = TextAnchor.UpperCenter, fontStyle = FontStyle.Bold };
            var area = new Rect(0f, 8f, Screen.width, 30f);
            overlayStyle.normal.textColor = Color.black;
            GUI.Label(new Rect(area.x + 1f, area.y + 1f, area.width, area.height), text, overlayStyle);
            overlayStyle.normal.textColor = Color.white;
            GUI.Label(area, text, overlayStyle);
        }

        private IEnumerator PlaceWindow()
        {
            if (Config.Monitor <= 0)
            {
                yield break;
            }
            yield return new WaitForSecondsRealtime(1.5f);
            var displays = new List<DisplayInfo>();
            Screen.GetDisplayLayout(displays);
            // Primary first (its work area starts at 0,0), then left to right.
            displays.Sort((a, b) =>
            {
                bool aPrimary = a.workArea.x == 0 && a.workArea.y == 0;
                bool bPrimary = b.workArea.x == 0 && b.workArea.y == 0;
                if (aPrimary != bPrimary)
                {
                    return aPrimary ? -1 : 1;
                }
                return a.workArea.x.CompareTo(b.workArea.x);
            });
            if (Config.Monitor > displays.Count)
            {
                Log($"Monitor {Config.Monitor} was asked for but only {displays.Count} found; the window stays where it is.");
                yield break;
            }
            DisplayInfo display = displays[Config.Monitor - 1];
            Screen.fullScreenMode = FullScreenMode.Windowed;
            yield return null;
            yield return Screen.MoveMainWindowTo(display, Vector2Int.zero);
            Screen.SetResolution(display.width, display.height, FullScreenMode.FullScreenWindow);
            Log($"Window placed on monitor {Config.Monitor} ({display.name}, {display.width}x{display.height}).");
        }

        private static void OpenLog()
        {
            try
            {
                string folder = Path.Combine(Paths.GameRootPath, "coop-logs");
                Directory.CreateDirectory(folder);
                logFile = new StreamWriter(Path.Combine(folder, $"P{Config.Player}.log"), append: false) { AutoFlush = true };
            }
            catch (Exception ex)
            {
                instance.Logger.LogWarning("No co-op log file: " + ex.Message);
            }
        }

        public static void Log(string message)
        {
            instance.Logger.LogInfo(message);
            try
            {
                logFile?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {message}");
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
}
