using System;
using System.IO;
using HarmonyLib;
using LinkedCoop.Core;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LinkedCoop.Game
{
    /// <summary>
    /// The link between the two copies. Each copy runs its own game; this passes along what one player does
    /// to the shared things (weeds, trash, washing, mowing, the career) so the other copy shows the same.
    /// Player 1 picks the level. Player 2's copy follows into it, starts it blank and takes over player 1's progress,
    /// so player 1's co-op save is the one that counts.
    /// </summary>
    public static class Session
    {
        public const byte MsgWhere = 2;
        public const byte MsgHello = 3;
        public const byte MsgArrived = 4;
        public const byte MsgCareer = 5;
        public const byte MsgLevelState = 6;
        public const byte MsgGrass = 7;
        public const byte MsgTrash = 8;
        public const byte MsgSurfaceDone = 9;
        public const byte MsgMask = 10;
        public const byte MsgMoney = 11;
        public const byte MsgUpgrade = 12;
        public const byte MsgStar = 13;
        public const byte MsgPose = 14;
        public const byte MsgQuit = 15;
        public const byte MsgSound = 16;

        private const string MenuScene = "MenuNavigable";
        /// <summary>A level needs a moment after loading before its weeds, trash and masks are all set up.</summary>
        private const float SettleSeconds = 4f;

        private static CoopConfig config;
        private static Link link;
        private static bool isConnected;
        private static string sceneName = string.Empty;
        private static string levelName = string.Empty;
        private static float sceneLoadedAt;
        private static float nextPoseAt;
        private static float nextSummaryAt;

        // Player 1: every time a level is entered it gets a new number, so player 2 can tell a restart from the same visit.
        private static int visit;
        private static bool hasGuest;

        // Player 2: where player 1 is, and which visit this copy went after and arrived in.
        private static bool hasHello;
        private static string hostLevel = string.Empty;
        private static int hostVisit;
        private static int followedVisit;
        private static int joinedVisit = -1;
        private static bool hasCareer;
        private static float nextFollowAt;
        private static float nextCareerAskAt;
        private static float noticeUntil;

        internal static bool IsReady { get; private set; }
        internal static bool IsConnected => isConnected;
        /// <summary>Both players are in the same visit of the same level, so what happens in it is passed on.</summary>
        internal static bool IsLevelLinked => isConnected && IsReady && (config.IsHost ? hasGuest : joinedVisit > 0 && joinedVisit == hostVisit);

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
                // Closing player 1's game closes player 2's as well.
                link.Send(MsgQuit);
            }
            link.Stop();
        }

        internal static void Send(byte type, Action<BinaryWriter> write = null)
        {
            link?.Send(type, write);
        }

        public static string GetStatusText()
        {
            if (link == null)
            {
                return null;
            }
            if (!isConnected)
            {
                return $"Linked co-op: waiting for player {(config.IsHost ? 2 : 1)}...";
            }
            if (config.IsHost)
            {
                return null;
            }
            float now = Time.unscaledTime;
            if (now < noticeUntil)
            {
                return "Linked co-op: player 1 picks the level.";
            }
            if (!IsReady && hasHello && hostLevel.Length > 0 && followedVisit == hostVisit && sceneName == MenuScene && now - sceneLoadedAt > 3f)
            {
                return "Linked co-op: player 1 is in a level. Start any mission to join.";
            }
            return null;
        }

        public static void OnSceneLoaded(string name)
        {
            sceneName = name;
            sceneLoadedAt = Time.unscaledTime;
            IsReady = false;
            hasGuest = false;
            joinedVisit = -1;
            levelName = string.Empty;
            WorldSync.Reset();
            PaintSync.Reset();
            Ghost.Destroy();
            Plugin.Log($"Scene '{name}' loaded.");
            if (config != null && config.IsHost && isConnected)
            {
                SendHello();
            }
        }

        public static void Update()
        {
            if (link == null)
            {
                return;
            }
            while (link.Inbox.TryDequeue(out LinkMessage message))
            {
                try
                {
                    Handle(message);
                }
                catch (Exception ex)
                {
                    Plugin.LogProblem("message " + message.Type, ex);
                }
            }
            float now = Time.unscaledTime;
            CareerSync.Update(isConnected && (config.IsHost || hasCareer));
            if (config.IsHost)
            {
                SoundSync.UpdateHost(isConnected, Send);
            }
            else
            {
                SoundSync.UpdateGuest(config);
            }
            if (!config.IsHost && isConnected)
            {
                if (!hasCareer && SaveService.Current != null && now >= nextCareerAskAt)
                {
                    nextCareerAskAt = now + 2f;
                    Send(MsgWhere);
                }
                FollowHost(now);
            }
            if (!IsReady)
            {
                CheckReady(now);
            }
            PaintSync.Update(IsLevelLinked);
            if (!IsReady)
            {
                return;
            }
            if (!LevelSaveManager.Instance || !GameManager.instance)
            {
                IsReady = false;
                return;
            }
            if (IsLevelLinked)
            {
                WorldSync.Update();
                if (now >= nextPoseAt)
                {
                    nextPoseAt = now + 1f / 15f;
                    SendPose();
                }
            }
            Ghost.Update(Camera.main);
            if (now >= nextSummaryAt)
            {
                nextSummaryAt = now + 10f;
                Plugin.Log($"Status: level '{levelName}', {(IsLevelLinked ? "shared" : "not shared yet")}, {WorldSync.GetSummary()}, {PaintSync.GetSummary()}, wallet {SaveService.GetWalletCents()} cents.");
            }
        }

        private static void CheckReady(float now)
        {
            if (!LevelSaveManager.Instance || !CompletionManager.instance || !GameManager.instance || !GameManager.instance.Player)
            {
                return;
            }
            if (now - sceneLoadedAt < SettleSeconds)
            {
                return;
            }
            levelName = SceneManager.GetActiveScene().name;
            IsReady = true;
            WorldSync.Build();
            PaintSync.Build();
            Ghost.Create(config.IsHost ? 2 : 1);
            if (config.IsHost)
            {
                visit++;
                hasGuest = false;
                Plugin.Log($"In level '{levelName}' (visit {visit}).");
                SendHello();
            }
            else if (hasHello && levelName == hostLevel && followedVisit == hostVisit)
            {
                joinedVisit = hostVisit;
                Plugin.Log($"Arrived in player 1's level '{levelName}'.");
                int arrived = joinedVisit;
                Send(MsgArrived, w => w.Write(arrived));
            }
            else
            {
                Plugin.Log($"In level '{levelName}', which is not where player 1 is; nothing is shared here.");
            }
        }

        private static void SendHello()
        {
            string level = IsReady ? levelName : string.Empty;
            int number = visit;
            Send(MsgHello, w =>
            {
                w.Write(level);
                w.Write(number);
            });
        }

        private static void SendCareer()
        {
            if (SaveService.Current != null)
            {
                Send(MsgCareer, CareerSync.WriteAll);
            }
        }

        private static void SendLevelState()
        {
            Send(MsgLevelState, w =>
            {
                WorldSync.WriteAll(w);
                PaintSync.WriteFinished(w);
            });
            PaintSync.SendEverything();
            Plugin.Log($"Sent the level as it is ({WorldSync.GetSummary()}).");
        }

        /// <summary>Player 2 goes where player 1 goes: into a level when player 1 enters one, back to the menu when player 1 leaves.</summary>
        private static void FollowHost(float now)
        {
            if (!hasHello || now < nextFollowAt)
            {
                return;
            }
            nextFollowAt = now + 0.5f;
            SceneLoader loader = SceneLoader.Instance;
            if (!loader || Traverse.Create(loader).Field("isLoading").GetValue<bool>())
            {
                return;
            }
            bool isInLevel = LevelSaveManager.Instance;
            if (hostLevel.Length == 0)
            {
                if (isInLevel && joinedVisit > 0)
                {
                    Plugin.Log("Player 1 left the level; going back to the menu too.");
                    Time.timeScale = 1f;
                    joinedVisit = -1;
                    loader.LoadScene(MenuScene);
                    nextFollowAt = now + 5f;
                }
                return;
            }
            if (followedVisit == hostVisit)
            {
                return;
            }
            bool isInMenu = sceneName == MenuScene && UnityEngine.Object.FindFirstObjectByType<LSS_MainMenuManager>();
            if (!isInLevel && !isInMenu)
            {
                return; // Still on the opening screens.
            }
            followedVisit = hostVisit;
            try
            {
                // This copy's level starts blank and then takes over player 1's progress.
                string folder = Path.Combine(SaveRedirect.Folder, hostLevel);
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception ex)
            {
                Plugin.LogProblem("clear level folder", ex);
            }
            Plugin.Log($"Following player 1 into '{hostLevel}'.");
            Time.timeScale = 1f;
            loader.LoadSceneAndWaitUntilEventIsTriggered(hostLevel);
            nextFollowAt = now + 5f;
        }

        /// <summary>Player 2 pressed the menu's start button: that means "join player 1" here.</summary>
        private static void OnGuestPressedStart()
        {
            if (isConnected && hasHello && hostLevel.Length > 0)
            {
                followedVisit = 0;
                nextFollowAt = 0f;
            }
            else
            {
                noticeUntil = Time.unscaledTime + 4f;
            }
        }

        private static void Handle(LinkMessage message)
        {
            switch (message.Type)
            {
                case LinkMessage.Connected:
                    isConnected = true;
                    Plugin.Log("Linked with the other copy.");
                    if (config.IsHost)
                    {
                        SendCareer();
                        SendHello();
                    }
                    else
                    {
                        hasCareer = false;
                        Send(MsgWhere);
                    }
                    return;
                case LinkMessage.Disconnected:
                    isConnected = false;
                    hasGuest = false;
                    Plugin.Log("The other copy is gone.");
                    return;
                case MsgQuit:
                    if (!config.IsHost)
                    {
                        Plugin.Log("Player 1 closed the game; closing this copy too.");
                        Application.Quit();
                    }
                    return;
            }
            using BinaryReader reader = message.Read();
            switch (message.Type)
            {
                case MsgWhere:
                    if (config.IsHost)
                    {
                        SendCareer();
                        SendHello();
                    }
                    return;
                case MsgHello:
                    if (!config.IsHost)
                    {
                        ReceiveHello(reader.ReadString(), reader.ReadInt32());
                    }
                    return;
                case MsgCareer:
                    if (!config.IsHost && CareerSync.ReadAll(reader))
                    {
                        hasCareer = true;
                    }
                    return;
                case MsgArrived:
                    if (config.IsHost && IsReady && reader.ReadInt32() == visit)
                    {
                        hasGuest = true;
                        Plugin.Log("Player 2 arrived in the level.");
                        SendLevelState();
                    }
                    return;
                case MsgMoney:
                    CareerSync.ApplyMoney(reader.ReadInt64());
                    return;
                case MsgUpgrade:
                    CareerSync.ApplyUpgrade(reader.ReadString(), reader.ReadInt32());
                    return;
                case MsgStar:
                    CareerSync.ApplyStar(reader.ReadString(), reader.ReadInt32(), reader.ReadInt64());
                    return;
            }
            if (!IsLevelLinked)
            {
                // Not in the same level right now: the whole level is sent again on arrival.
                return;
            }
            switch (message.Type)
            {
                case MsgLevelState:
                    WorldSync.ReadAll(reader);
                    PaintSync.ReadFinished(reader, Plugin.Runner);
                    Plugin.Log($"Took over the other copy's level ({WorldSync.GetSummary()}).");
                    break;
                case MsgGrass:
                    WorldSync.ApplyGrass(reader.ReadString(), reader.ReadSingle());
                    break;
                case MsgTrash:
                    WorldSync.ApplyTrash(reader.ReadString(), reader.ReadSingle());
                    break;
                case MsgSurfaceDone:
                    PaintSync.ApplyFinished(reader.ReadString(), Plugin.Runner);
                    break;
                case MsgMask:
                    PaintSync.Receive(reader);
                    break;
                case MsgSound:
                    SoundSync.Receive(reader);
                    break;
                case MsgPose:
                    Ghost.SetPose(new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()), reader.ReadSingle());
                    break;
            }
        }

        private static void ReceiveHello(string level, int number)
        {
            if (!hasHello || level != hostLevel || number != hostVisit)
            {
                Plugin.Log(level.Length > 0 ? $"Player 1 is in '{level}' (visit {number})." : "Player 1 is not in a level.");
            }
            hasHello = true;
            hostLevel = level;
            hostVisit = number;
            if (IsReady && level.Length > 0 && level == levelName && number == joinedVisit)
            {
                // The link dropped and came back while both stayed in the level: swap what each has.
                Send(MsgArrived, w => w.Write(number));
                SendLevelState();
            }
        }

        private static void SendPose()
        {
            REController player = GameManager.instance.Player;
            if (!player)
            {
                return;
            }
            Vector3 position = player.transform.position;
            float yaw = player.playerCamera ? player.playerCamera.transform.eulerAngles.y : player.transform.eulerAngles.y;
            Send(MsgPose, w =>
            {
                w.Write(position.x);
                w.Write(position.y);
                w.Write(position.z);
                w.Write(yaw);
            });
        }

        [HarmonyPatch(typeof(LSS_MainMenuManager), nameof(LSS_MainMenuManager.OnMissionStart))]
        private static class MissionStartPatch
        {
            private static bool Prefix()
            {
                if (config == null || !config.Enabled || config.IsHost)
                {
                    return true;
                }
                OnGuestPressedStart();
                return false;
            }
        }
    }
}
