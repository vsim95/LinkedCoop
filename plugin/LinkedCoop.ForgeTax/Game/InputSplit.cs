using System;
using System.Collections.Generic;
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
    }
}
