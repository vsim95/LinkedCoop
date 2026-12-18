using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace LinkedCoop.Game
{
    /// <summary>
    /// The game only knows mouse and keyboard, and Windows gives input only to the window with focus. So the controller
    /// player's copy reads the controller itself through XInput and gives the game a keyboard and a mouse that do what
    /// the controller says. The keys are the game's standard ones.
    ///
    /// The game's menus (pause, shop, merchant, relics, title) are drawn with Unity's OnGUI, which takes its mouse from
    /// the window's own Windows messages rather than from the input devices. While the game shows a pointer, the
    /// controller therefore moves a pointer of its own, drawn here, and sends this window the mouse messages a real mouse
    /// would: left stick moves, A or the right trigger clicks, B goes back, the right stick scrolls.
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

        [StructLayout(LayoutKind.Sequential)]
        private struct WinPoint
        {
            public int X;
            public int Y;
        }

        private const int EventHeader = 20;
        private const int StateStart = 24;
        private const float LookSpeed = 5000f;
        private const ushort ButtonA = 0x1000;
        private const ushort ButtonB = 0x2000;
        private const ushort ButtonStart = 0x0010;

        private const uint MouseMove = 0x0200;
        private const uint LeftDown = 0x0201;
        private const uint LeftUp = 0x0202;
        private const uint RightDown = 0x0204;
        private const uint RightUp = 0x0205;
        private const uint Wheel = 0x020A;

        [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        private static extern uint XInputGetState(uint userIndex, out XInputState state);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr window, ref WinPoint point);

        private static readonly (ushort Mask, Key Key)[] KeyMap =
        {
            (ButtonA, Key.E), (ButtonB, Key.F), (0x4000, Key.Space), (0x8000, Key.Q),
            (0x0100, Key.LeftBracket), (0x0200, Key.RightBracket), (ButtonStart, Key.Escape), (0x0020, Key.Tab),
            (0x0040, Key.LeftShift), (0x0002, Key.X), (0x0004, Key.LeftArrow), (0x0008, Key.RightArrow)
        };

        /// <summary>Test aid (--coop-fake-pad): a made-up controller, so a test needs no real one.</summary>
        private static readonly bool isFake = Array.IndexOf(Environment.GetCommandLineArgs(), "--coop-fake-pad") >= 0;

        private static InputDevice keyboard;
        private static InputDevice mouse;
        private static int controllerIndex = -1;
        private static float nextSearchTime;
        private static Vector2 pointer;
        private static IntPtr window;
        private static float nextWindowSearch;
        private static bool isMenu;
        private static bool wasLeft;
        private static bool wasRight;
        private static Vector2 sentPointer = new Vector2(-1f, -1f);
        private static float nextWheelAt;
        private static float fakeMenuAt = -1f;
        private static Texture2D dot;

        public static bool IsFake => isFake;

        public static bool IsVirtual(InputDevice device) =>
            device != null && ((keyboard != null && device.Pointer == keyboard.Pointer) || (mouse != null && device.Pointer == mouse.Pointer));

        public static void Start()
        {
            keyboard = InputSystem.AddDevice("Keyboard", "LinkedCoop Keyboard");
            mouse = InputSystem.AddDevice("Mouse", "LinkedCoop Mouse");
            pointer = new Vector2(Screen.width / 2f, Screen.height / 2f);
            Plugin.Log("The controller plays as mouse and keyboard, also while the other player's window has focus.");
        }

        public static void Update()
        {
            if (keyboard == null || mouse == null)
            {
                return;
            }
            XInputState state = default;
            if (isFake)
            {
                state = FakeState();
            }
            else if (controllerIndex >= 0 || FindController())
            {
                if (XInputGetState((uint)controllerIndex, out state) != 0)
                {
                    Plugin.Log($"Controller {controllerIndex + 1} disconnected.");
                    controllerIndex = -1;
                    state = default;
                }
            }
            bool menuNow = CursorShare.WantsPointer;
            if (menuNow != isMenu)
            {
                isMenu = menuNow;
                // A press that opened or closed a menu must not count as a click in what comes next.
                wasLeft = IsLeft(state);
                wasRight = state.LeftTrigger > 60;
            }
            SendKeys(state);
            SendMouse(state);
            if (isMenu)
            {
                SendWindowMouse(state);
            }
        }

        private static bool IsLeft(XInputState pad) => pad.RightTrigger > 60 || (isMenu && (pad.Buttons & ButtonA) != 0);

        private static void SendKeys(XInputState pad)
        {
            byte* keys = stackalloc byte[32];
            new Span<byte>(keys, 32).Clear();
            foreach ((ushort mask, Key key) in KeyMap)
            {
                if (isMenu && mask == ButtonA)
                {
                    continue;
                }
                Press(keys, key, (pad.Buttons & mask) != 0);
            }
            if (isMenu)
            {
                // B is "back" in a menu, like Escape on a keyboard.
                Press(keys, Key.Escape, (pad.Buttons & ButtonB) != 0);
            }
            else
            {
                Press(keys, Key.W, pad.LeftY > 10000);
                Press(keys, Key.S, pad.LeftY < -10000);
                Press(keys, Key.D, pad.LeftX > 10000);
                Press(keys, Key.A, pad.LeftX < -10000);
            }
            Queue(keyboard, "KEYS", keys, 32);
        }

        private static void Press(byte* keys, Key key, bool isDown)
        {
            if (isDown)
            {
                keys[(int)key >> 3] |= (byte)(1 << ((int)key & 7));
            }
        }

        private static void SendMouse(XInputState pad)
        {
            Vector2 delta;
            float step = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
            if (isMenu)
            {
                Vector2 stick = new Vector2(Axis(pad.LeftX), Axis(pad.LeftY));
                delta = stick * (stick.magnitude * Screen.height * 1.3f * step);
            }
            else
            {
                Vector2 look = new Vector2(Axis(pad.RightX), Axis(pad.RightY));
                delta = look * (look.magnitude * LookSpeed * step);
            }
            pointer.x = Mathf.Clamp(pointer.x + delta.x, 0f, Screen.width - 1);
            pointer.y = Mathf.Clamp(pointer.y + delta.y, 0f, Screen.height - 1);
            byte* state = stackalloc byte[32];
            new Span<byte>(state, 32).Clear();
            float* values = (float*)state;
            values[0] = pointer.x;
            values[1] = pointer.y;
            values[2] = delta.x;
            values[3] = delta.y;
            *(ushort*)(state + 24) = (ushort)((IsLeft(pad) ? 1 : 0) | (pad.LeftTrigger > 60 ? 2 : 0));
            Queue(mouse, "MOUS", state, 30);
        }

        /// <summary>The mouse messages a real mouse would send this window, for the game's OnGUI menus.</summary>
        private static void SendWindowMouse(XInputState pad)
        {
            if (window == IntPtr.Zero)
            {
                if (Time.unscaledTime < nextWindowSearch)
                {
                    return;
                }
                nextWindowSearch = Time.unscaledTime + 1f;
                window = CopySettings.FindWindow();
                if (window == IntPtr.Zero)
                {
                    return;
                }
            }
            int x = Mathf.RoundToInt(pointer.x);
            int y = Mathf.RoundToInt(Screen.height - 1 - pointer.y);
            IntPtr at = (IntPtr)((y << 16) | (x & 0xFFFF));
            bool left = IsLeft(pad);
            bool right = pad.LeftTrigger > 60;
            int held = (left ? 1 : 0) | (right ? 2 : 0);
            if (pointer != sentPointer)
            {
                sentPointer = pointer;
                PostMessage(window, MouseMove, (IntPtr)held, at);
            }
            if (left != wasLeft)
            {
                wasLeft = left;
                PostMessage(window, left ? LeftDown : LeftUp, (IntPtr)held, at);
            }
            if (right != wasRight)
            {
                wasRight = right;
                PostMessage(window, right ? RightDown : RightUp, (IntPtr)held, at);
            }
            float scroll = Axis(pad.RightY);
            if (scroll != 0f && Time.unscaledTime >= nextWheelAt)
            {
                nextWheelAt = Time.unscaledTime + 0.12f / Mathf.Abs(scroll);
                var onScreen = new WinPoint { X = x, Y = y };
                ClientToScreen(window, ref onScreen);
                int notches = scroll > 0f ? 120 : -120;
                PostMessage(window, Wheel, (IntPtr)((notches << 16) | held), (IntPtr)((onScreen.Y << 16) | (onScreen.X & 0xFFFF)));
            }
        }

        /// <summary>Draws the controller's pointer while the game shows one; the real one belongs to the other player.</summary>
        public static void DrawPointer()
        {
            if (keyboard == null || !isMenu || Event.current.type != EventType.Repaint)
            {
                return;
            }
            if (dot == null)
            {
                dot = Texture2D.whiteTexture;
            }
            float x = pointer.x;
            float y = Screen.height - 1 - pointer.y;
            Color old = GUI.color;
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(x - 1f, y - 1f, 4f, 22f), dot);
            GUI.DrawTexture(new Rect(x - 1f, y - 1f, 16f, 4f), dot);
            GUI.DrawTexture(new Rect(x - 1f, y - 1f, 14f, 14f), dot);
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(x, y, 2f, 20f), dot);
            GUI.DrawTexture(new Rect(x, y, 14f, 2f), dot);
            GUI.DrawTexture(new Rect(x, y, 12f, 12f), dot);
            GUI.color = old;
        }

        /// <summary>
        /// The made-up controller walks around; 20 seconds into the first day it opens the pause menu, wanders the pointer
        /// over it clicking now and then, and presses Start again to close it.
        /// </summary>
        private static XInputState FakeState()
        {
            XInputState state = default;
            float now = Time.unscaledTime;
            GPT6ForgeRoom room = Forge.Room;
            if (fakeMenuAt < 0f && room != null && !room.IsTitle())
            {
                fakeMenuAt = now + 20f;
            }
            float t = fakeMenuAt < 0f ? -1f : now - fakeMenuAt;
            if (t >= 0f && t < 0.3f)
            {
                state.Buttons = ButtonStart;
            }
            else if (t >= 1f && t < 30f && isMenu)
            {
                // Steer toward one spot after another over the middle of the screen and press A once there.
                int spot = (int)(t - 1f);
                Vector2 target = new Vector2(
                    Screen.width * (0.25f + 0.5f * (spot % 5) / 4f),
                    Screen.height * (0.85f - 0.7f * (spot / 5 % 6) / 5f));
                Vector2 away = target - pointer;
                if (away.magnitude > 6f)
                {
                    Vector2 push = away.normalized * Mathf.Clamp01(away.magnitude / 60f + 0.35f);
                    state.LeftX = (short)(push.x * 32000f);
                    state.LeftY = (short)(push.y * 32000f);
                }
                else if (t % 1f > 0.6f && t % 1f < 0.8f)
                {
                    state.Buttons = ButtonA;
                }
            }
            else if (t >= 30f && t < 30.3f && isMenu)
            {
                state.Buttons = ButtonStart;
            }
            else
            {
                state.LeftY = (short)(now % 4f < 2f ? 32000 : -32000);
                state.RightX = 16000;
            }
            return state;
        }

        /// <summary>Puts a state event together by hand, because the generic way can't be relied on in this kind of game.</summary>
        private static void Queue(InputDevice device, string format, byte* state, int length)
        {
            int size = Math.Min(length, (int)device.stateBlock.alignedSizeInBytes);
            byte* buffer = stackalloc byte[StateStart + 32];
            *(int*)buffer = Code("STAT");
            *(ushort*)(buffer + 4) = (ushort)(StateStart + size);
            *(ushort*)(buffer + 6) = (ushort)device.deviceId;
            *(double*)(buffer + 8) = Time.realtimeSinceStartupAsDouble;
            *(int*)(buffer + 16) = 0;
            *(int*)(buffer + EventHeader) = Code(format);
            Buffer.MemoryCopy(state, buffer + StateStart, 32, size);
            InputSystem.QueueEvent(*(InputEventPtr*)&buffer);
        }

        private static int Code(string four) => (four[0] << 24) | (four[1] << 16) | (four[2] << 8) | four[3];

        private static float Axis(short value)
        {
            float axis = Mathf.Clamp(value / 32767f, -1f, 1f);
            return Mathf.Abs(axis) < 0.2f ? 0f : axis;
        }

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
                    Plugin.Log($"Using controller {i + 1}.");
                    return true;
                }
            }
            return false;
        }
    }
}
