using System.Runtime.InteropServices;

namespace LinkedCoop.Launcher;

/// <summary>Which controllers are plugged in, in Windows' own numbering (the same one the game mods use).</summary>
public static class Pads
{
    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState(uint userIndex, IntPtr state);

    public static bool IsConnected(int number)
    {
        IntPtr buffer = Marshal.AllocHGlobal(32);
        try
        {
            return XInputGetState((uint)(number - 1), buffer) == 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static int FirstConnected()
    {
        for (int number = 1; number <= 4; number++)
        {
            if (IsConnected(number))
            {
                return number;
            }
        }
        return 0;
    }
}
