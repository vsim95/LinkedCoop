using System.Collections.Generic;
using LinkedCoop.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Keeps the controller player's input alive while their window is in the background. The input library
    /// switches devices off when a window loses focus and only switches them back on when it is clicked, and the
    /// game only listens to the controller once it has changed over to its "Gamepad" way of playing. Both are
    /// checked twice a second and put right, and each kind of repair is written to the log the first time.
    /// </summary>
    public static class InputGuard
    {
        private const string PadScheme = "Gamepad";
        private static float nextCheckAt;
        private static readonly HashSet<string> logged = new HashSet<string>();

        public static void Update(CoopConfig config)
        {
            if (config.Input != "pad" || Time.unscaledTime < nextCheckAt)
            {
                return;
            }
            nextCheckAt = Time.unscaledTime + 0.5f;

            if (InputSystem.settings && InputSystem.settings.backgroundBehavior != InputSettings.BackgroundBehavior.IgnoreFocus)
            {
                InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
                LogOnce("settings", "Input was set to stop in the background again; turned that back off.");
            }

            // Devices made in code: the stand-in controller and the game's on-screen mouse. Real ones stay as InputSplit left them.
            foreach (InputDevice device in InputSystem.devices.ToArray())
            {
                if (!device.native && !device.enabled)
                {
                    InputSystem.EnableDevice(device);
                    LogOnce("device " + device.name, $"{device.displayName} had been switched off while this window was in the background; switched it back on.");
                }
            }

            Gamepad pad = PadBridge.Device;
            PlayerInput player = InputManager.instance ? InputManager.instance.playerInput : null;
            if (pad == null || !pad.added || !player || !player.isActiveAndEnabled || !player.user.valid)
            {
                return;
            }
            bool isPadInUse = Time.unscaledTime - PadBridge.LastInputAt < 1f;
            if (!isPadInUse || player.currentControlScheme == PadScheme)
            {
                return;
            }
            // The controller is being used but the game has not changed over to it by itself.
            var devices = new List<InputDevice> { pad };
            foreach (InputDevice paired in player.devices)
            {
                if (!paired.native && paired != pad)
                {
                    devices.Add(paired);
                }
            }
            string before = player.currentControlScheme;
            try
            {
                player.SwitchCurrentControlScheme(PadScheme, devices.ToArray());
                LogOnce("scheme", $"The game was still on '{before}' while the controller was in use (window focused: {Application.isFocused}); changed it over to '{PadScheme}'.");
            }
            catch (System.Exception ex)
            {
                LogOnce("scheme failed", "Could not change the game over to the controller: " + ex.Message);
            }
        }

        private static void LogOnce(string what, string text)
        {
            if (logged.Add(what))
            {
                Plugin.Log(text);
            }
        }
    }
}
