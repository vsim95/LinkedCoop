using HarmonyLib;
using LinkedCoop.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LinkedCoop.Game
{
    /// <summary>
    /// One copy listens only to keyboard and mouse, the other only to the controller,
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
            // Devices made in code stay on: our own controller stand-in, and the game's on-screen mouse for controller play.
            if (PadBridge.IsVirtual(device) || !device.native)
            {
                return;
            }
            bool isPad = device is Gamepad || device is Joystick;
            bool isKeyboardOrMouse = device is Keyboard || device is Pointer;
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

        /// <summary>The guest stays off Steam, so one session doesn't write achievements twice.</summary>
        [HarmonyPatch(typeof(SteamManager), "Awake")]
        private static class SteamAwakePatch
        {
            private static bool Prefix(SteamManager __instance)
            {
                if (Plugin.Config == null || !Plugin.Config.Enabled || Plugin.Config.IsHost)
                {
                    return true;
                }
                // Keep the one manager object the game expects, just never connect it.
                var current = Traverse.Create(typeof(SteamManager)).Field("s_instance");
                if (current.GetValue<SteamManager>() != null)
                {
                    Object.Destroy(__instance.gameObject);
                    return false;
                }
                current.SetValue(__instance);
                Object.DontDestroyOnLoad(__instance.gameObject);
                Plugin.Log("Player 2 stays off Steam (no achievements from this copy).");
                return false;
            }
        }
    }
}
