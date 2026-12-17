using System;
using System.Collections.Generic;
using HarmonyLib;
using LinkedCoop.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LinkedCoop.Game
{
    /// <summary>
    /// One copy listens only to keyboard and mouse, the other only to the controller, and both keep running while their
    /// window is not the focused one.
    /// </summary>
    public static class InputSplit
    {
        private static CoopConfig config;
        private static bool isStarted;
        private static float nextCheckAt;
        private static float nextReportAt;
        private static readonly HashSet<int> reported = new HashSet<int>();

        public static void Apply(CoopConfig coopConfig)
        {
            config = coopConfig;
            Application.runInBackground = true;
            if (config.Bot || PadBridge.IsFake)
            {
                AudioListener.volume = 0f;
            }
        }

        public static void Update()
        {
            if (!isStarted)
            {
                if (InputSystem.settings == null)
                {
                    return;
                }
                isStarted = true;
                if (config.Input == "pad")
                {
                    // Only here: the mouse player's copy should not see clicks that are meant for another window.
                    InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                    PadBridge.Start();
                }
            }
            // Again every second: devices can be plugged in later, and the game may switch one back on.
            if (Time.unscaledTime >= nextCheckAt)
            {
                nextCheckAt = Time.unscaledTime + 1f;
                var devices = InputSystem.devices;
                var all = new List<InputDevice>();
                for (int i = 0; i < devices.Count; i++)
                {
                    all.Add(devices[i]);
                }
                all.ForEach(Filter);
            }
            PadBridge.Update();
            if (PadBridge.IsFake && Time.unscaledTime >= nextReportAt)
            {
                nextReportAt = Time.unscaledTime + 2f;
                Plugin.Log($"INPUT controller mode {PlayerInputHelper.IsGamepadActive}, pointer {PlayerInputHelper.MousePos.ToString()}, focused {Application.isFocused}");
            }
        }

        private static void Filter(InputDevice device)
        {
            if (device == null || PadBridge.IsVirtual(device))
            {
                return;
            }
            bool isPad = device.TryCast<Gamepad>() != null || device.TryCast<Joystick>() != null;
            bool isKeyboardOrMouse = device.TryCast<Keyboard>() != null || device.TryCast<Pointer>() != null;
            // The controller player's copy reads the controller itself, so there the game's own reading goes off as well.
            bool isOff = isPad || (isKeyboardOrMouse && config.Input == "pad");
            if (isOff && device.enabled)
            {
                InputSystem.DisableDevice(device);
            }
            if (reported.Add(device.deviceId))
            {
                Plugin.Log($"{device.name}: {(device.enabled ? "used by this player" : "ignored here")}.");
            }
        }

        /// <summary>The guest stays off Steam, so one session doesn't write achievements twice.</summary>
        [HarmonyPatch(typeof(SteamManager), nameof(SteamManager.Awake))]
        private static class SteamAwakePatch
        {
            private static bool Prefix()
            {
                if (Plugin.Coop.IsHost && !Plugin.Coop.Bot)
                {
                    return true;
                }
                Plugin.Log("This copy stays off Steam.");
                return false;
            }
        }

        /// <summary>The game signs in to Unity's online services for its statistics; one sign-in per PC is enough.</summary>
        [HarmonyPatch(typeof(AnalyticsManager), nameof(AnalyticsManager.Start))]
        private static class AnalyticsPatch
        {
            private static bool Prefix() => Plugin.Coop.IsHost && !Plugin.Coop.Bot;
        }
    }
}
