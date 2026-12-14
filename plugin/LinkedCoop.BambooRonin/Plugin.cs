using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BambooRonin.Audio;
using BepInEx;
using HarmonyLib;
using LinkedCoop.Core;
using LinkedCoop.Game;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LinkedCoop
{
    [BepInPlugin("linkedcoop.bambooronin", "LinkedCoop for Bamboo Ronin", "0.1.0")]
    public class Plugin : BaseUnityPlugin
    {
        public new static CoopConfig Config;

        private static StreamWriter logFile;
        private static Plugin instance;
        private Harmony harmony;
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

            SaveRedirect.Prepare(Config);
            harmony = new Harmony("linkedcoop.bambooronin");
            harmony.PatchAll(typeof(Plugin).Assembly);
            SaveRedirect.Verify();
            SceneManager.sceneLoaded += (scene, mode) =>
            {
                InputSplit.Apply(Config);
                ApplyMusicVolume();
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
                // Awake runs while the engine is still starting up (timers and coroutines crash there),
                // so everything that needs a running engine starts on the first frame.
                isStarted = true;
                InputSplit.Apply(Config);
                Performance.Start();
                Session.Start(Config);
                StartCoroutine(PlaceWindow());
                StartCoroutine(KeepMusicVolume());
            }
            Session.Update();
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

        private IEnumerator KeepMusicVolume()
        {
            // The game applies its own audio settings while it boots and when its settings panel closes.
            var wait = new WaitForSecondsRealtime(3f);
            while (Config.Music >= 0f)
            {
                ApplyMusicVolume();
                yield return wait;
            }
        }

        private static void ApplyMusicVolume()
        {
            if (Config.Music >= 0f && AudioManager.Instance)
            {
                AudioManager.Instance.SetVolume(AudioManager.MixerMusic, Config.Music);
            }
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
    }
}
