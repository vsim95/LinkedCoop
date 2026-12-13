using BambooRonin.Controls;
using BambooRonin.Core;
using HarmonyLib;
using LinkedCoop.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LinkedCoop.Game
{
    /// <summary>
    /// One copy listens only to keyboard and mouse, the other only to controllers,
    /// and both keep running and reading input while their window is not the focused one.
    /// </summary>
    public static class InputSplit
    {
        private static CoopConfig config;
        private static bool isHooked;

        public static void Apply(CoopConfig coopConfig)
        {
            config = coopConfig;
            Application.runInBackground = true;
            if (InputSystem.settings)
            {
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            }
            if (config.Input == "pad")
            {
                PadBridge.Start();
            }
            foreach (InputDevice device in InputSystem.devices.ToArray())
            {
                Filter(device);
            }
            if (!isHooked)
            {
                isHooked = true;
                InputSystem.onDeviceChange += (device, change) =>
                {
                    if (change == InputDeviceChange.Added || change == InputDeviceChange.Reconnected)
                    {
                        Filter(device);
                    }
                };
            }
        }

        private static void Filter(InputDevice device)
        {
            bool isPad = device is Gamepad || device is Joystick;
            bool isKeyboardOrMouse = device is Keyboard || device is Pointer;
            if (PadBridge.IsVirtual(device))
            {
                return;
            }
            bool isForOtherPlayer = config.Input == "pad" ? isKeyboardOrMouse : isPad;
            if (isForOtherPlayer && device.enabled)
            {
                InputSystem.DisableDevice(device);
                Plugin.Log($"Ignoring {device.displayName}: it belongs to the other player.");
            }
            else if (config.Input == "pad" && isPad && device.enabled)
            {
                // This copy reads the controller itself (see PadBridge), so the game's own reading would be a second one.
                InputSystem.DisableDevice(device);
                Plugin.Log($"{device.displayName} is read directly instead of through the game.");
            }
        }

        /// <summary>The guest stays off Steam, so one session doesn't write achievements and stats twice.</summary>
        [HarmonyPatch(typeof(SteamManager), "Connect")]
        private static class SteamConnectPatch
        {
            private static bool Prefix()
            {
                return Plugin.Config == null || !Plugin.Config.Enabled || Plugin.Config.IsHost;
            }
        }

        /// <summary>Steam Input would hand the one controller to both copies, so controllers are read directly.</summary>
        [HarmonyPatch(typeof(SteamInputReader), nameof(SteamInputReader.Start))]
        private static class SteamInputStartPatch
        {
            private static bool Prefix()
            {
                return Plugin.Config == null || !Plugin.Config.Enabled;
            }
        }
    }
}
