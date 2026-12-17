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
    /// and feeds it to the game as a controller of its own. Same idea as in the other games; this one runs on IL2CPP,
    /// where the generic QueueStateEvent can't be relied on, so the event is put together by hand.
    /// </summary>
    public static unsafe class PadBridge
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct XInputState
        {
            public uint PacketNumber;
            public ushort Buttons;
            public byte LeftTrigger;
            public byte RightTrigger;
            public short LeftX;
            public short LeftY;
            public short RightX;
            public short RightY;
        }

        /// <summary>The input system's own layout of a controller event: header, format and state.</summary>
        [StructLayout(LayoutKind.Explicit, Size = 52)]
        private struct PadEvent
        {
            [FieldOffset(0)] public int Type;
            [FieldOffset(4)] public ushort Size;
            [FieldOffset(6)] public ushort DeviceId;
            [FieldOffset(8)] public double Time;
            [FieldOffset(16)] public int EventId;
            [FieldOffset(20)] public int Format;
            [FieldOffset(24)] public uint Buttons;
            [FieldOffset(28)] public float LeftX;
            [FieldOffset(32)] public float LeftY;
            [FieldOffset(36)] public float RightX;
            [FieldOffset(40)] public float RightY;
            [FieldOffset(44)] public float LeftTrigger;
            [FieldOffset(48)] public float RightTrigger;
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

        /// <summary>Test aid (--coop-fake-pad): a made-up controller, so a test needs no real one.</summary>
        private static readonly bool isFake = Array.IndexOf(Environment.GetCommandLineArgs(), "--coop-fake-pad") >= 0;

        private static InputDevice virtualPad;
        private static int controllerIndex = -1;
        private static float nextSearchTime;
        private static uint lastPacket = uint.MaxValue;
        private static bool hasLoggedBackgroundInput;

        public static bool IsFake => isFake;

        public static bool IsVirtual(InputDevice device) => virtualPad != null && device != null && device.Pointer == virtualPad.Pointer;

        public static void Start()
        {
            virtualPad = InputSystem.AddDevice("Gamepad", "LinkedCoop Controller");
            Plugin.Log("Reading the controller directly, so it works while the other player's window has focus.");
        }

        public static void Update()
        {
            if (virtualPad == null)
            {
                return;
            }
            XInputState state;
            if (isFake)
            {
                state = MakeUp();
            }
            else
            {
                if (controllerIndex < 0 && !FindController())
                {
                    return;
                }
                if (XInputGetState((uint)controllerIndex, out state) != 0)
                {
                    Plugin.Log($"Controller {controllerIndex + 1} disconnected.");
                    controllerIndex = -1;
                    Queue(default);
                    return;
                }
            }
            if (state.PacketNumber == lastPacket)
            {
                return;
            }
            lastPacket = state.PacketNumber;
            Queue(state);
            if (!hasLoggedBackgroundInput && !Application.isFocused && (state.Buttons != 0 || Math.Abs((int)state.LeftX) > 12000))
            {
                hasLoggedBackgroundInput = true;
                Plugin.Log("Controller input read while this window is not focused.");
            }
        }

        private static void Queue(XInputState pad)
        {
            uint buttons = 0;
            foreach ((ushort mask, GamepadButton button) in ButtonMap)
            {
                if ((pad.Buttons & mask) != 0)
                {
                    buttons |= 1u << (int)button;
                }
            }
            var padEvent = new PadEvent
            {
                Type = Code("STAT"),
                Size = (ushort)sizeof(PadEvent),
                DeviceId = (ushort)virtualPad.deviceId,
                Time = Time.realtimeSinceStartupAsDouble,
                Format = Code("GPAD"),
                Buttons = buttons,
                LeftX = Axis(pad.LeftX),
                LeftY = Axis(pad.LeftY),
                RightX = Axis(pad.RightX),
                RightY = Axis(pad.RightY),
                LeftTrigger = pad.LeftTrigger / 255f,
                RightTrigger = pad.RightTrigger / 255f
            };
            PadEvent* address = &padEvent;
            // The input system copies the event before this returns.
            InputSystem.QueueEvent(*(InputEventPtr*)&address);
        }

        private static int Code(string four) => (four[0] << 24) | (four[1] << 16) | (four[2] << 8) | four[3];

        private static float Axis(short value) => Mathf.Clamp(value / 32767f, -1f, 1f);

        private static bool FindController()
        {
            if (Time.unscaledTime < nextSearchTime)
            {
                return false;
            }
            nextSearchTime = Time.unscaledTime + 1f;
            int wanted = Plugin.Coop.Pad;
            for (int i = 0; i < 4; i++)
            {
                // A player who was given one particular controller never picks up the other player's by mistake.
                if ((wanted < 1 || wanted > 4 || wanted == i + 1) && XInputGetState((uint)i, out _) == 0)
                {
                    controllerIndex = i;
                    lastPacket = uint.MaxValue;
                    Plugin.Log($"Using controller {i + 1}.");
                    return true;
                }
            }
            return false;
        }

        /// <summary>Wiggles the left stick; that moves the pointer, or scratches when a ticket is open.</summary>
        private static XInputState MakeUp()
        {
            float now = Time.unscaledTime;
            return new XInputState
            {
                PacketNumber = (uint)Time.frameCount,
                LeftX = (short)(Mathf.Sin(now * 9f) * 32000f),
                LeftY = (short)(Mathf.Sin(now * 2f) * 20000f)
            };
        }
    }
}
