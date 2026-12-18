using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>Test aid: plays a day by itself through the same functions the game calls for a player.</summary>
    internal static class Bot
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern System.IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint process);

        private static float nextAt = 8f;
        private static float stuckSince;
        private static string lastStep;
        private static int strikes;
        /// <summary>--coop-lazy: strikes every sword only once, so the tribute falls short.</summary>
        /// <summary>--coop-hold: after striking its second sword twice, stops at the anvil (to test quitting mid-day).</summary>
        private static readonly bool isHolding = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "--coop-hold") >= 0;
        /// <summary>--coop-rack: hangs its first finished sword of each day in its rack instead of delivering it, until the rack is full.</summary>
        internal static readonly bool IsRacking = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "--coop-rack") >= 0;
        private static int rackedOnDay;
        private static int swordsStarted;
        /// <summary>--coop-quit-after N: player 1 closes the game N seconds after starting, as a player closing the window.</summary>
        private static readonly float quitAfter = QuitAfter();

        private static float QuitAfter()
        {
            string[] args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, "--coop-quit-after");
            return i >= 0 && i + 1 < args.Length && float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float s) ? s : -1f;
        }
        private static readonly int strikesPerSword = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "--coop-lazy") >= 0 ? 1 : 4;

        internal static void Update(GPT6ForgeRoom room)
        {
            if (quitAfter > 0f && Plugin.Coop.IsHost && Time.unscaledTime > quitAfter)
            {
                Plugin.Log("BOT closing the game.");
                Application.Quit();
                return;
            }
            if (Time.unscaledTime < nextAt || !Session.IsConnected)
            {
                return;
            }
            nextAt = Time.unscaledTime + 0.4f;
            string step = Step(room);
            if (step != lastStep)
            {
                lastStep = step;
                stuckSince = Time.unscaledTime;
                Plugin.Log("BOT " + step);
            }
            else if (Time.unscaledTime - stuckSince > 25f)
            {
                stuckSince = Time.unscaledTime;
                Plugin.Log($"BOT stuck at '{step}': title {room.IsTitle()}, busy {room.IsBusy()}, settling {room.IsSettling()}, working {room.IsWorking()}, held {room.Held()?.serial}, anvil {room.Anvil()?.serial}, notice '{room.field_Private_String_3}', player {room.player.transform.position.ToString()} stand {room.workStand.position.ToString()}, inspecting {room.field_Private_ForgeWorkInspection_0 != null}, ready at {room.field_Private_Single_11 - Time.time:0.0}, time scale {Time.timeScale}");
            }
        }

        private static string Step(GPT6ForgeRoom room)
        {
            if (room.IsTitle())
            {
                if (room.IsTitleStruck())
                {
                    room.PressOnTitle();
                    return "leaving the title";
                }
                if (room.IsTitleReady())
                {
                    room.Strike();
                    return "striking the title sword";
                }
                room.SkipSplash();
                return "waiting on the title";
            }
            if (!Session.IsTogether)
            {
                return "waiting for both to be in the day";
            }
            if (PadBridge.IsFake)
            {
                // The made-up controller plays here: this only notes whether the player moves and looks around.
                GetWindowThreadProcessId(GetForegroundWindow(), out uint owner);
                bool isForeground = owner == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                Plugin.Log($"PAD player {room.player.transform.position.ToString()}, facing {room.view.transform.eulerAngles.y:0}, frames {1f / Time.smoothDeltaTime:0} (cap {Application.targetFrameRate}), window in front {isForeground}");
                nextAt = Time.unscaledTime + 1f;
                return "the controller plays";
            }
            if (room.IsSettling())
            {
                return "the day is over";
            }
            if (room.IsBusy())
            {
                return lastStep;
            }
            GPT6Sword held = room.Held();
            GPT6Sword anvil = room.Anvil();
            if (isHolding && swordsStarted >= 2 && strikes >= 2)
            {
                return "holding: sword on the anvil, standing at it";
            }
            if (anvil != null && !room.IsWorking() && room.Held() == null)
            {
                return $"stepping up to the anvil with sword {anvil.serial} on it: {room.PutOnAnvil()}";
            }
            if (anvil != null)
            {
                if (!anvil.broken && strikes < strikesPerSword)
                {
                    int before = anvil.strikes;
                    room.Strike();
                    if (room.IsBusy() || anvil.strikes != before)
                    {
                        strikes++;
                    }
                    return $"striking sword {anvil.serial}, strike {strikes}";
                }
                return $"taking sword {anvil.serial} off the anvil: {room.TakeFromAnvil()}";
            }
            if (held != null)
            {
                if (strikes > 0)
                {
                    int day = room.Run().round;
                    if (IsRacking && !held.broken && rackedOnDay != day)
                    {
                        foreach (GPT6WeaponRackSlot slot in room.rackSlots)
                        {
                            if (slot.sword == null)
                            {
                                rackedOnDay = day;
                                return $"hanging sword {held.serial} in rack place {slot.index + 1}: {room.UseRack(slot)}";
                            }
                        }
                    }
                    room.Deliver();
                    return $"delivering sword {held.serial}";
                }
                return $"putting sword {held.serial} on the anvil: {room.PutOnAnvil()}";
            }
            foreach (GPT6Sword sword in room.DaySwords())
            {
                if (Rules.IsMine(sword) && !sword.broken && !room.Delivered().Contains(sword)
                    && !(IsRacking && sword.GetPlace() == Forge.OnRack))
                {
                    strikes = 0;
                    swordsStarted++;
                    return $"picking up sword {sword.serial}: {room.PickUp(sword)}";
                }
            }
            if (room.IsWorking())
            {
                return $"stepping away from the anvil: {room.TakeFromAnvil()}";
            }
            if (Plugin.Coop.IsHost)
            {
                return $"ringing the bell: {room.RingBell()}";
            }
            return "done, waiting for the bell";
        }
    }
}
