using System;
using System.IO;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>The link between the two copies: who is where, the swords, and ringing the bell together.</summary>
    public static class Session
    {
        internal const byte MsgPlayer = 2;
        internal const byte MsgSwordPose = 3;
        internal const byte MsgSwordState = 4;
        internal const byte MsgBellAsk = 5;
        internal const byte MsgBellYes = 6;
        internal const byte MsgBellNo = 7;
        internal const byte MsgCheck = 8;
        internal const byte MsgQuit = 9;
        internal const byte MsgReady = 10;
        internal const byte MsgBellRung = 11;

        private static CoopConfig config;
        private static Link link;
        private static bool isConnected;
        private static bool isInDay;
        private static int round = -1;
        private static bool isGhostMade;
        private static bool isPartnerInDay;
        private static int partnerRound = -1;
        private static bool isPartnerReady;
        private static float nextReadyAt;
        private static float nextPlayerAt;
        private static float nextCheckAt;
        private static string lastStateLine;
        private static float askedAt = -100f;
        private static float ringUntil = -1f;
        private static float promisedUntil = -1f;
        private static bool isFollowing;

        internal static bool IsConnected => isConnected;
        /// <summary>Both players are in the same day.</summary>
        internal static bool IsTogether => isConnected && isInDay && isPartnerInDay && partnerRound == round;

        public static void Start(CoopConfig coopConfig)
        {
            config = coopConfig;
            link = new Link(config.IsHost, config.Port, Plugin.Log);
            link.Start();
        }

        public static void Stop()
        {
            if (link == null)
            {
                return;
            }
            if (config.IsHost)
            {
                link.Send(MsgQuit);
            }
            link.Stop();
        }

        internal static void Send(byte type, Action<BinaryWriter> write = null) => link.Send(type, write);

        public static string GetStatusText()
        {
            if (link == null)
            {
                return null;
            }
            int other = config.IsHost ? 2 : 1;
            if (!isConnected)
            {
                return $"Linked co-op: waiting for player {other}...";
            }
            if (!isInDay)
            {
                return isStartWanted ? $"Linked co-op: waiting for player {other} to leave the title..." : null;
            }
            if (!IsTogether)
            {
                return $"Linked co-op: player {other} is not in this day yet...";
            }
            GPT6ForgeRoom room = Forge.Room;
            return room == null ? null : $"Shared tribute {room.delivered:N0} / {room.quota:N0}";
        }

        public static void Update()
        {
            GPT6ForgeRoom room = Forge.Room;
            TrackDay(room);
            while (link.Inbox.TryDequeue(out LinkMessage message))
            {
                try
                {
                    Handle(message, room);
                }
                catch (Exception ex)
                {
                    Plugin.LogProblem("message " + message.Type, ex);
                }
            }
            if (room == null)
            {
                return;
            }
            if (config.Bot)
            {
                Bot.Update(room);
            }
            if (isStartWanted)
            {
                StartDay(room);
            }
            if (IsTogether != wasTogether)
            {
                wasTogether = IsTogether;
                if (wasTogether)
                {
                    Plugin.Log($"Both players are in day {round}.");
                    // Whichever copy was in the day first sent things the other couldn't take yet, so both send it all again.
                    SwordSync.SendAll();
                }
            }
            if (!isInDay)
            {
                return;
            }
            SendPlayer(room);
            if (!room.IsSettling())
            {
                SwordSync.Send(room);
                SwordSync.Apply(room);
            }
            Ghost.Update(room.view);
            Resume.SaveIfNeeded(room);
            RingWhenAgreed(room);
            Check(room);
        }

        private static bool isStartWanted;
        private static bool wasTogether;

        /// <summary>This player left the title; the day starts when the partner has left it too.</summary>
        internal static void StartDaySoon() => isStartWanted = true;

        private static void StartDay(GPT6ForgeRoom room)
        {
            // Told all the time, not once: the partner may connect or leave the title later.
            if (Time.unscaledTime >= nextReadyAt)
            {
                nextReadyAt = Time.unscaledTime + 0.5f;
                link.Send(MsgReady);
            }
            if (isPartnerReady || isPartnerInDay)
            {
                isStartWanted = false;
                link.Send(MsgReady);
                Plugin.Log("Both players are ready.");
                room.StartRun();
            }
        }

        private static void TrackDay(GPT6ForgeRoom room)
        {
            bool isNow = room != null && !room.IsTitle() && room.Run() != null && room.DaySwords().Count > 0;
            int day = isNow ? room.Run().round : -1;
            if (isNow == isInDay && day == round)
            {
                return;
            }
            isInDay = isNow;
            round = day;
            SwordSync.Reset(day);
            lastStateLine = null;
            if (!isNow)
            {
                return;
            }
            Plugin.Log($"Day {day} begins: quota {room.Run().Quota:0}, {room.Run().SwordSupply} swords.");
            if (!isGhostMade)
            {
                isGhostMade = true;
                Ghost.Create(config.IsHost ? 2 : 1);
                Workshop.Prepare(room);
                if (SaveRedirect.IsResuming)
                {
                    Resume.HandBackPartnerSwords(room);
                }
            }
        }

        private static void Handle(LinkMessage message, GPT6ForgeRoom room)
        {
            using BinaryReader r = message.Read();
            switch (message.Type)
            {
                case LinkMessage.Connected:
                    Plugin.Log("Connected to the other copy.");
                    isConnected = true;
                    SwordSync.SendAll();
                    break;
                case LinkMessage.Disconnected:
                    Plugin.Log("The other copy is gone.");
                    isConnected = false;
                    isPartnerInDay = false;
                    isPartnerReady = false;
                    promisedUntil = -1f;
                    break;
                case MsgPlayer:
                    isPartnerInDay = r.ReadBoolean();
                    partnerRound = r.ReadInt32();
                    r.ReadBoolean(); // working at their anvil: no longer needed here, as each player has their own
                    Ghost.SetPose(r.ReadVector3(), r.ReadSingle());
                    Workshop.ShowPartnerHammer(r.ReadVector3(), r.ReadQuaternion());
                    break;
                case MsgSwordPose:
                    SwordSync.ReceivePose(r);
                    break;
                case MsgSwordState:
                    SwordSync.ReceiveState(r);
                    break;
                case MsgBellAsk:
                    AnswerBell(room, r.ReadString());
                    break;
                case MsgBellYes:
                    askedAt = -100f;
                    ringUntil = Time.unscaledTime + 1.5f;
                    break;
                case MsgBellRung:
                    promisedUntil = -1f;
                    isFollowing = true;
                    break;
                case MsgBellNo:
                    askedAt = -100f;
                    room?.Notice("Your partner is still working.");
                    Plugin.Log("BELL refused by the partner.");
                    break;
                case MsgCheck:
                    Compare(room, r.ReadString());
                    break;
                case MsgReady:
                    isPartnerReady = true;
                    break;
                case MsgQuit:
                    Plugin.Log("Player 1 closed the game.");
                    Application.Quit();
                    break;
            }
        }

        private static void SendPlayer(GPT6ForgeRoom room)
        {
            if (Time.unscaledTime < nextPlayerAt || room.view == null || room.player == null)
            {
                return;
            }
            nextPlayerAt = Time.unscaledTime + 1f / 30f;
            Transform view = room.view.transform;
            Vector3 feet = view.position - Vector3.up * room.player.eyeHeight;
            link.Send(MsgPlayer, w =>
            {
                w.Write(isInDay);
                w.Write(round);
                w.Write(room.IsWorking());
                w.Write(feet);
                w.Write(view.eulerAngles.y);
                w.Write(room.hammer.position);
                w.Write(room.hammer.rotation);
            });
        }

        // ---- the bell ends the day for both, so both have to be done ----

        // Ask, get a yes, ring, and only then does the partner's copy ring as well. If the first ring fails, nobody's day ends.

        /// <summary>The partner was told yes, so nothing may be picked up until their bell has rung.</summary>
        internal static bool IsBellPending => Time.unscaledTime < promisedUntil || isFollowing;

        private static bool CanRing(GPT6ForgeRoom room) =>
            !room.IsTitle() && !room.IsBusy() && !room.IsSettling() && !room.IsWorking() && room.Held() == null
            && !MenuLog.IsPauseOpen;

        /// <summary>Called when this copy's player (or the mod) rings. False = not yet; the partner is asked first.</summary>
        internal static bool MayRing()
        {
            GPT6ForgeRoom room = Forge.Room;
            if (room == null || room.IsTitle() || isFollowing || Time.unscaledTime < ringUntil || !isConnected)
            {
                return true;
            }
            if (!IsTogether)
            {
                room.Notice("Your partner hasn't joined this day yet.");
                return false;
            }
            if (Time.unscaledTime - askedAt > 2f && !IsBellPending && CanRing(room))
            {
                askedAt = Time.unscaledTime;
                string state = SwordSync.Describe(room);
                Plugin.Log("BELL asking the partner.");
                link.Send(MsgBellAsk, w => w.Write(state));
            }
            return false;
        }

        private static void AnswerBell(GPT6ForgeRoom room, string theirs)
        {
            if (config.IsHost && Time.unscaledTime - askedAt < 2f)
            {
                // Both rang at once: player 2 answers player 1.
                return;
            }
            bool isFree = IsTogether && room != null && CanRing(room);
            bool isSame = isFree && theirs == SwordSync.Describe(room);
            if (isSame)
            {
                promisedUntil = Time.unscaledTime + 2f;
            }
            link.Send(isSame ? MsgBellYes : MsgBellNo);
            Plugin.Log($"BELL partner rang: {(isSame ? "agreed" : isFree ? "not yet, the swords differ" : "not yet, still working")}.");
        }

        private static void RingWhenAgreed(GPT6ForgeRoom room)
        {
            if (isFollowing)
            {
                // The partner's day is over, so this one has to end too, however long it takes.
                if (room.IsSettling() || room.RingBell())
                {
                    isFollowing = false;
                    Plugin.Log("BELL rung with the partner. " + SwordSync.Describe(room));
                }
            }
            else if (Time.unscaledTime < ringUntil && room.RingBell())
            {
                ringUntil = -1f;
                link.Send(MsgBellRung);
                Plugin.Log("BELL rung. " + SwordSync.Describe(room));
            }
        }

        // ---- test aid: both copies tell each other what they think the day looks like ----

        private static void Check(GPT6ForgeRoom room)
        {
            if (Time.unscaledTime < nextCheckAt || !IsTogether || room.IsSettling())
            {
                return;
            }
            nextCheckAt = Time.unscaledTime + 1f;
            string state = SwordSync.Describe(room);
            if (state != lastStateLine)
            {
                lastStateLine = state;
                Plugin.Log("STATE " + state);
            }
            link.Send(MsgCheck, w => w.Write(state));
        }

        private static string lastTheirs;
        private static int differences;

        private static void Compare(GPT6ForgeRoom room, string theirs)
        {
            if (room == null || !IsTogether || room.IsSettling())
            {
                return;
            }
            string ours = SwordSync.Describe(room);
            // Something may be on its way, and a copy that started the day later may still see swords landing; only a
            // difference that stays counts.
            differences = theirs == ours ? 0 : differences + 1;
            if (differences == 6)
            {
                Plugin.Log($"PROBLEM the copies differ. Here: {ours} There: {theirs}");
            }
            lastTheirs = theirs;
        }
    }
}
