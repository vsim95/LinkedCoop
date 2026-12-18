using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using LinkedCoop.Core;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace LinkedCoop.Game
{
    /// <summary>
    /// What the app's options mean for this copy: which screen it fills, player 2's music, and the lighter-copy choices.
    /// None of it goes through the game's own options, so what the player picked there stays as it is.
    /// </summary>
    public static class CopySettings
    {
        private static CoopConfig config;
        private static float startedAt = -1f;
        private static float nextCheckAt;
        private static int windowStep;
        private static bool hasLoggedScale;

        public static void Update(CoopConfig coopConfig)
        {
            config = coopConfig;
            float now = Time.unscaledTime;
            if (startedAt < 0f)
            {
                startedAt = now;
            }
            if (config.Monitor > 0 && windowStep < 3 && !Application.isBatchMode && now - startedAt > 1.5f + windowStep * 0.5f)
            {
                windowStep = PlaceWindow(windowStep);
            }
            if (now < nextCheckAt)
            {
                return;
            }
            // Again every half second: the game sets these itself when a scene loads or its options are used.
            nextCheckAt = now + 0.5f;
            if (config.Fps > 0 && !Smooth.IsOn)
            {
                if (QualitySettings.vSyncCount != 0)
                {
                    QualitySettings.vSyncCount = 0; // With it on, the frame rate cap is ignored.
                }
                if (Application.targetFrameRate <= 0 || Application.targetFrameRate > config.Fps)
                {
                    Application.targetFrameRate = config.Fps;
                }
            }
            if (config.Graphics == "medium" || config.Graphics == "low")
            {
                LowerScale(config.Graphics == "low" ? 0.7f : 0.85f);
            }
            if (config.Music >= 0f && Forge.Room != null && !Forge.Room.IsTitle())
            {
                LowerMusic();
            }
        }

        private static void LowerScale(float scale)
        {
            UniversalRenderPipelineAsset pipeline = UniversalRenderPipeline.asset;
            if (pipeline != null && pipeline.renderScale > scale)
            {
                pipeline.renderScale = scale;
                if (!hasLoggedScale)
                {
                    hasLoggedScale = true;
                    Plugin.Log($"Lighter graphics: drawing at {scale:0.00} of the window's size.");
                }
            }
        }

        /// <summary>The only music in this game plays when the dragon comes for the last day.</summary>
        private static void LowerMusic()
        {
            foreach (ForgeTax.DragonBoss.DragonEncounterAudio boss in Resources.FindObjectsOfTypeAll<ForgeTax.DragonBoss.DragonEncounterAudio>())
            {
                if (!boss.gameObject.scene.IsValid() || boss.music == null)
                {
                    continue;
                }
                foreach (AudioSource source in boss.GetComponentsInChildren<AudioSource>(true))
                {
                    if (source.clip == boss.music)
                    {
                        source.mute = config.Music <= 0.001f;
                        source.volume = Mathf.Min(source.volume, config.Music);
                    }
                }
            }
        }

        // ---- The window ----
        // Unity's own way to move a window to another screen is left out of this game's build, so this asks Windows.

        [StructLayout(LayoutKind.Sequential)]
        private struct Area
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        private delegate bool MonitorFound(IntPtr monitor, IntPtr dc, ref Area area, IntPtr data);

        private delegate bool WindowFound(IntPtr window, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorFound found, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(WindowFound found, IntPtr data);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int size);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out Area area);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        /// <summary>One step at a time, as each needs a moment to take effect. Returns the next step; 3 = done.</summary>
        private static int PlaceWindow(int step)
        {
            var screens = new List<Area>();
            MonitorFound add = (IntPtr monitor, IntPtr dc, ref Area area, IntPtr data) =>
            {
                screens.Add(area);
                return true;
            };
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, add, IntPtr.Zero);
            GC.KeepAlive(add);
            // The main screen first (it starts at 0,0), then left to right.
            screens.Sort((a, b) =>
            {
                bool isMainA = a.Left == 0 && a.Top == 0;
                bool isMainB = b.Left == 0 && b.Top == 0;
                return isMainA != isMainB ? (isMainA ? -1 : 1) : a.Left.CompareTo(b.Left);
            });
            IntPtr window = FindWindow();
            if (config.Monitor > screens.Count || window == IntPtr.Zero)
            {
                Plugin.Log($"Screen {config.Monitor} was asked for; {screens.Count} found, so the window stays where it is.");
                return 3;
            }
            Area screen = screens[config.Monitor - 1];
            int width = screen.Right - screen.Left;
            int height = screen.Bottom - screen.Top;
            switch (step)
            {
                case 0:
                    GetWindowRect(window, out Area now);
                    int middleX = (now.Left + now.Right) / 2;
                    int middleY = (now.Top + now.Bottom) / 2;
                    if (middleX >= screen.Left && middleX < screen.Right && middleY >= screen.Top && middleY < screen.Bottom)
                    {
                        return 2;
                    }
                    Screen.SetResolution(1280, 720, FullScreenMode.Windowed);
                    return 1;
                case 1:
                    const uint noSizeNoOrderNoFocus = 0x0001 | 0x0004 | 0x0010;
                    SetWindowPos(window, IntPtr.Zero, screen.Left + 40, screen.Top + 40, 0, 0, noSizeNoOrderNoFocus);
                    return 2;
                default:
                    // Borderless, so the window doesn't minimise when the other player's gets the focus.
                    Screen.SetResolution(width, height, FullScreenMode.FullScreenWindow);
                    Plugin.Log($"Window placed on screen {config.Monitor} ({width}x{height}).");
                    return 3;
            }
        }

        internal static IntPtr FindWindow()
        {
            uint own = (uint)Process.GetCurrentProcess().Id;
            IntPtr result = IntPtr.Zero;
            WindowFound check = (window, data) =>
            {
                GetWindowThreadProcessId(window, out uint process);
                if (process != own)
                {
                    return true;
                }
                var name = new StringBuilder(64);
                GetClassName(window, name, name.Capacity);
                if (name.ToString() != "UnityWndClass")
                {
                    return true;
                }
                result = window;
                return false;
            };
            EnumWindows(check, IntPtr.Zero);
            GC.KeepAlive(check);
            return result;
        }
    }
}
