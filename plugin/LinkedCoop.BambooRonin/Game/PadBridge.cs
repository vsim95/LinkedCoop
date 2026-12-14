using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Windows gives controller input only to the window that has focus, and in co-op that is the other player's.
    /// So the controller player's copy reads the controller itself through XInput, which works in the background,
    /// and feeds it to the game as a controller of its own. The real controller devices are switched off in this
    /// copy so nothing arrives twice while its window does have focus.
    /// </summary>
    public static class PadBridge
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct XInputGamepad
        {
            public ushort Buttons;
            public byte LeftTrigger;
            public byte RightTrigger;
            public short LeftX;
            public short LeftY;
            public short RightX;
            public short RightY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint PacketNumber;
            public XInputGamepad Gamepad;
        }

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        private static extern uint XInputGetState(uint userIndex, out XInputState state);

        private static readonly (ushort Mask, GamepadButton Button)[] ButtonMap =
        {
            (0x0001, GamepadButton.DpadUp), (0x0002, GamepadButton.DpadDown), (0x0004, GamepadButton.DpadLeft), (0x0008, GamepadButton.DpadRight),
            (0x0010, GamepadButton.Start), (0x0020, GamepadButton.Select), (0x0040, GamepadButton.LeftStick), (0x0080, GamepadButton.RightStick),
            (0x0100, GamepadButton.LeftShoulder), (0x0200, GamepadButton.RightShoulder),
            (0x1000, GamepadButton.South), (0x2000, GamepadButton.East), (0x4000, GamepadButton.West), (0x8000, GamepadButton.North)
        };

        private static Gamepad virtualPad;
        private static bool isBroken;
        private static int controllerIndex = -1;
        private static float nextSearchTime;
        private static uint lastPacket;
        private static bool hasLoggedBackgroundInput;

        public static bool IsVirtual(InputDevice device) => device != null && device == virtualPad;

        public static void Start()
        {
            if (virtualPad != null || isBroken)
            {
                return;
            }
            try
            {
                XInputGetState(0, out _);
                virtualPad = InputSystem.AddDevice<Gamepad>("LinkedCoop Controller");
                InputSystem.onBeforeUpdate += Poll;
                Plugin.Log("Reading the controller directly, so it works while the other player's window has focus.");
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                isBroken = true;
                Plugin.Log("XInput is not available (" + ex.Message + "); the controller only works while this window has focus.");
            }
        }

        /// <summary>The stand-in controller the game sees, or null when the controller is not read directly.</summary>
        public static Gamepad Device => virtualPad;

        /// <summary>When (unscaled game time) the player last moved or pressed something on the controller.</summary>
        public static float LastInputAt { get; private set; } = -100f;

        private static void Poll()
        {
            if (virtualPad == null || !virtualPad.added)
            {
                return;
            }
            if (controllerIndex < 0)
            {
                FindController();
                if (controllerIndex < 0)
                {
                    return;
                }
            }
            if (XInputGetState((uint)controllerIndex, out XInputState state) != 0)
            {
                Plugin.Log($"Controller {controllerIndex + 1} disconnected.");
                controllerIndex = -1;
                InputSystem.QueueStateEvent(virtualPad, new GamepadState());
                return;
            }
            if (state.PacketNumber == lastPacket)
            {
                return;
            }
            lastPacket = state.PacketNumber;
            XInputGamepad pad = state.Gamepad;
            var gamepadState = new GamepadState
            {
                leftStick = new Vector2(Axis(pad.LeftX), Axis(pad.LeftY)),
                rightStick = new Vector2(Axis(pad.RightX), Axis(pad.RightY)),
                leftTrigger = pad.LeftTrigger / 255f,
                rightTrigger = pad.RightTrigger / 255f
            };
            foreach ((ushort mask, GamepadButton button) in ButtonMap)
            {
                gamepadState = gamepadState.WithButton(button, (pad.Buttons & mask) != 0);
            }
            if (pad.Buttons != 0 || gamepadState.leftStick.sqrMagnitude > 0.1f || gamepadState.rightStick.sqrMagnitude > 0.1f ||
                gamepadState.leftTrigger > 0.3f || gamepadState.rightTrigger > 0.3f)
            {
                LastInputAt = Time.unscaledTime;
            }
            InputSystem.QueueStateEvent(virtualPad, gamepadState);
            if (!hasLoggedBackgroundInput && !Application.isFocused)
            {
                hasLoggedBackgroundInput = true;
                Plugin.Log("Controller input read while this window is not focused.");
            }
        }

        private static void FindController()
        {
            if (Time.unscaledTime < nextSearchTime)
            {
                return;
            }
            nextSearchTime = Time.unscaledTime + 1f;
            int wanted = Plugin.Config != null ? Plugin.Config.Pad : 0;
            if (wanted >= 1 && wanted <= 4)
            {
                // This player was given one particular controller, so the other player's is never picked up by mistake.
                if (XInputGetState((uint)(wanted - 1), out _) == 0)
                {
                    controllerIndex = wanted - 1;
                    lastPacket = uint.MaxValue;
                    Plugin.Log($"Using controller {wanted}.");
                }
                return;
            }
            for (uint i = 0; i < 4; i++)
            {
                if (XInputGetState(i, out _) == 0)
                {
                    controllerIndex = (int)i;
                    lastPacket = uint.MaxValue;
                    Plugin.Log($"Using controller {i + 1}.");
                    return;
                }
            }
        }

        private static float Axis(short value) => Mathf.Clamp(value / 32767f, -1f, 1f);
    }
}
