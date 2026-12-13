using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// The link between the two copies. Each copy runs its own game; this passes along what one player does
    /// to the shared things (carpets, cleaning, money) so the other copy shows the same.
    /// Tools, skills, upgrades and level-up choices stay each player's own.
    /// </summary>
    public static class Session
    {
        public const byte MsgSnapshotRequest = 2;
        public const byte MsgSnapshot = 3;
        public const byte MsgSpawn = 4;
        public const byte MsgBand = 5;
        public const byte MsgComplete = 6;
        public const byte MsgRemove = 7;
        public const byte MsgMoney = 8;
        public const byte MsgTick = 9;
        public const byte MsgPose = 10;
        public const byte MsgQuit = 11;
        public const byte MsgItem = 12;
        public const byte MsgBubbleSpawn = 13;
        public const byte MsgBubbleRemove = 14;
        public const byte MsgBubbleCollect = 15;
        public const byte MsgBubbleState = 16;
        public const byte MsgBubbleMoves = 17;

        /// <summary>The game warms its tools up on a throwaway carpet right after loading; nothing is shared before that is over.</summary>
        private const float SettleSeconds = 6f;

        private static CoopConfig config;
        private static Link link;
        private static bool isConnected;
        private static string sceneName = string.Empty;
        private static float sceneLoadedAt;
        private static float readyAt;
        private static float nextTickAt;
        private static float nextPoseAt;
        private static float nextSummaryAt;
        private static float nextBotAt;
        private static bool hasAutoStarted;
        private static int botSteps;

        /// <summary>True while a change that came from the other copy is being applied, so it is not sent straight back.</summary>
        internal static bool IsApplyingRemote;
        internal static bool IsReady { get; private set; }
        internal static bool CanSend => isConnected && IsReady;
        internal static SystemManager Sys => SystemManager.instance;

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
            if (link == null || isConnected)
            {
                return null;
            }
            return $"Linked co-op: waiting for player {(config.IsHost ? 2 : 1)}...";
        }

        public static void OnSceneLoaded(string name)
        {
            sceneName = name;
            sceneLoadedAt = Time.unscaledTime;
            IsReady = false;
            CarpetSync.Reset();
            ItemSync.Reset();
            BubbleSync.Reset();
            Ghost.Destroy();
            hasAutoStarted = false;
            Plugin.Log($"Scene '{name}' loaded.");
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
                finally
                {
                    IsApplyingRemote = false;
                }
            }
            if (config.Bot || config.AutoStart)
            {
                AutoStart();
            }
            if (!IsReady)
            {
                CheckReady();
                return;
            }
            if (!Sys)
            {
                IsReady = false;
                return;
            }
            float now = Time.unscaledTime;
            if (isConnected)
            {
                Wallet.SendChanges();
                ItemSync.Update();
                BubbleSync.Update();
                if (config.IsHost && now >= nextTickAt)
                {
                    nextTickAt = now + 2f;
                    float remaining = Sys.remainingMeteoTime;
                    Send(MsgTick, w => w.Write(remaining));
                }
                if (now >= nextPoseAt)
                {
                    nextPoseAt = now + 1f / 15f;
                    SendPose();
                }
            }
            Ghost.Update(Camera.main);
            if (config.Bot && now >= nextBotAt)
            {
                nextBotAt = now + 1.5f;
                CarpetSync.BotStep();
                botSteps++;
                if (config.IsHost)
                {
                    ItemSync.BotStep(botSteps);
                }
                BubbleSync.BotStep(botSteps);
            }
            if (now >= nextSummaryAt)
            {
                nextSummaryAt = now + 10f;
                Plugin.Log($"Status: {CarpetSync.GetSummary()}, {ItemSync.GetSummary()}, {BubbleSync.GetSummary()}, money {Wallet.Describe(0)}, time left {Sys.remainingMeteoTime:0}s.");
            }
        }

        private static void CheckReady()
        {
            if (sceneName != "Game" || !Sys || !Sys.CarpetCleanPainter || !Sys.Player || !Sys.PCShop)
            {
                return;
            }
            if (Time.unscaledTime - sceneLoadedAt < SettleSeconds || CarpetSync.HasWarmUpCarpet())
            {
                return;
            }
            IsReady = true;
            readyAt = Time.unscaledTime;
            Wallet.Reset();
            Ghost.Create(config.IsHost ? 2 : 1);
            Plugin.Log("In the workshop and ready to share.");
            if (isConnected)
            {
                Send(MsgSnapshotRequest);
            }
        }

        private static void Handle(LinkMessage message)
        {
            switch (message.Type)
            {
                case LinkMessage.Connected:
                    isConnected = true;
                    Plugin.Log("Linked with the other copy.");
                    if (IsReady)
                    {
                        Send(MsgSnapshotRequest);
                    }
                    return;
                case LinkMessage.Disconnected:
                    isConnected = false;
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
            if (!IsReady || !Sys)
            {
                // Not in the workshop (title, level-up screen, still loading): a full copy of the state is asked for on arrival.
                return;
            }
            using BinaryReader reader = message.Read();
            IsApplyingRemote = true;
            switch (message.Type)
            {
                case MsgSnapshotRequest:
                    IsApplyingRemote = false;
                    SendSnapshot();
                    break;
                case MsgSnapshot:
                    ReceiveSnapshot(reader);
                    break;
                case MsgSpawn:
                    CarpetSync.ApplySpawn(reader);
                    break;
                case MsgBand:
                    CarpetSync.ApplyBand(reader);
                    break;
                case MsgComplete:
                    CarpetSync.ApplyComplete(reader.ReadInt32());
                    break;
                case MsgRemove:
                    CarpetSync.ApplyRemove(reader.ReadInt32(), animate: true);
                    break;
                case MsgMoney:
                    Wallet.ApplyChange(reader.ReadByte(), reader.ReadString());
                    break;
                case MsgTick:
                    ApplyTime(reader.ReadSingle());
                    break;
                case MsgBubbleSpawn:
                    BubbleSync.ApplySpawn(reader);
                    break;
                case MsgBubbleRemove:
                    BubbleSync.ApplyRemove(reader.ReadInt32());
                    break;
                case MsgBubbleCollect:
                    BubbleSync.ApplyCollect(reader.ReadInt32());
                    break;
                case MsgBubbleState:
                    BubbleSync.ApplyState(reader);
                    break;
                case MsgBubbleMoves:
                    BubbleSync.ApplyMoves(reader);
                    break;
                case MsgItem:
                    ItemSync.Apply(reader);
                    break;
                case MsgPose:
                    Ghost.SetPose(new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()), reader.ReadSingle());
                    break;
            }
        }

        private static void SendSnapshot()
        {
            float readySeconds = Time.unscaledTime - readyAt;
            string money = Wallet.Describe(0);
            string dark = Wallet.Describe(1);
            float remaining = Sys.remainingMeteoTime;
            Send(MsgSnapshot, w =>
            {
                w.Write(readySeconds);
                w.Write(money);
                w.Write(dark);
                w.Write(remaining);
                CarpetSync.WriteAll(w);
                ItemSync.WriteAll(w);
                BubbleSync.WriteAll(w);
            });
            Plugin.Log($"Sent the full state ({CarpetSync.GetSummary()}, money {money}).");
        }

        private static void ReceiveSnapshot(BinaryReader reader)
        {
            float theirReadySeconds = reader.ReadSingle();
            float myReadySeconds = Time.unscaledTime - readyAt;
            if (config.IsHost && theirReadySeconds < myReadySeconds + 3f)
            {
                // Both just arrived, or player 1 was here first: player 1's state is the one that counts.
                IsApplyingRemote = false;
                SendSnapshot();
                return;
            }
            Wallet.SetAbsolute(0, reader.ReadString());
            Wallet.SetAbsolute(1, reader.ReadString());
            ApplyTime(reader.ReadSingle());
            CarpetSync.ReadAll(reader);
            ItemSync.ReadAll(reader);
            BubbleSync.ReadAll(reader);
            Plugin.Log($"Took over the other copy's state ({CarpetSync.GetSummary()}, money {Wallet.Describe(0)}).");
        }

        /// <summary>Both copies count the day down by themselves; this keeps them from drifting apart.</summary>
        private static void ApplyTime(float theirs)
        {
            float mine = Sys.remainingMeteoTime;
            if (theirs > 30f && mine > 30f && Mathf.Abs(theirs - mine) > 2f)
            {
                Sys.remainingMeteoTime = theirs;
            }
        }

        private static void SendPose()
        {
            global::Player player = Sys.Player;
            if (!player)
            {
                return;
            }
            Vector3 position = player.transform.position;
            float yaw = player.mainCamera ? player.mainCamera.transform.eulerAngles.y : player.transform.eulerAngles.y;
            Send(MsgPose, w =>
            {
                w.Write(position.x);
                w.Write(position.y);
                w.Write(position.z);
                w.Write(yaw);
            });
        }

        /// <summary>Test aid: gets from the title screen into the workshop without anyone pressing a button.</summary>
        private static void AutoStart()
        {
            if (hasAutoStarted || Time.unscaledTime - sceneLoadedAt < 4f)
            {
                return;
            }
            if (sceneName == "LevelUP" && LvUpScene.instance)
            {
                hasAutoStarted = true;
                Plugin.Log("Test aid: leaving the level-up screen for the workshop.");
                LvUpScene.instance.GoGame();
                return;
            }
            if (sceneName != "Title" || !TitleScene.instance)
            {
                return;
            }
            hasAutoStarted = true;
            Plugin.Log("Test aid: continuing from the title screen.");
            TitleScene.instance.PlayGame();
        }
    }

    /// <summary>
    /// The shared wallet. Each copy sends how much its money changed, so earnings and purchases from both players add up.
    /// The game keeps money in a big-number type; it is handled through reflection so this mod doesn't depend on that library.
    /// </summary>
    internal static class Wallet
    {
        private static readonly string[] Fields = { "myMoney", "myDark" };
        private static readonly string[] DisplayFields = { "displayMoney", "displayDark" };
        private static readonly string[] TargetFields = { "moneyAnimTarget", "darkAnimTarget" };
        private static readonly string[] RefreshMethods = { "RefreshMoneyTextImmediate", "RefreshDarkTextImmediate" };

        private static readonly object[] last = new object[2];
        private static Type big;
        private static MethodInfo parse;
        private static MethodInfo add;
        private static MethodInfo subtract;
        private static PropertyInfo sign;

        private static FieldInfo Field(string name) => AccessTools.Field(typeof(SystemManager), name);
        private static object Get(int kind) => Field(Fields[kind]).GetValue(Session.Sys);
        private static object Parse(string text) => parse.Invoke(null, new object[] { text });
        private static int Sign(object value) => (int)sign.GetValue(value);

        private static void EnsureTypes()
        {
            if (big != null)
            {
                return;
            }
            big = Field(Fields[0]).FieldType;
            parse = big.GetMethod("Parse", new[] { typeof(string) });
            add = big.GetMethod("op_Addition", new[] { big, big });
            subtract = big.GetMethod("op_Subtraction", new[] { big, big });
            sign = big.GetProperty("Sign");
        }

        public static void Reset()
        {
            EnsureTypes();
            last[0] = Get(0);
            last[1] = Get(1);
        }

        public static string Describe(int kind)
        {
            EnsureTypes();
            return Get(kind).ToString();
        }

        public static void SendChanges()
        {
            for (int kind = 0; kind < 2; kind++)
            {
                object current = Get(kind);
                if (current.Equals(last[kind]))
                {
                    continue;
                }
                string delta = subtract.Invoke(null, new[] { current, last[kind] }).ToString();
                last[kind] = current;
                byte sentKind = (byte)kind;
                Session.Send(Session.MsgMoney, w =>
                {
                    w.Write(sentKind);
                    w.Write(delta);
                });
            }
        }

        public static void ApplyChange(int kind, string deltaText)
        {
            if (kind < 0 || kind > 1)
            {
                return;
            }
            object delta = Parse(deltaText);
            object before = Get(kind);
            object next = add.Invoke(null, new[] { before, delta });
            if (Sign(next) < 0)
            {
                // Both players spent the same money at the same moment.
                next = Parse("0");
            }
            // Only the other player's part moves the "already sent" mark: money this player earned
            // in the same instant must still be noticed and sent.
            object sentMark = add.Invoke(null, new[] { last[kind], subtract.Invoke(null, new[] { next, before }) });
            Set(kind, next);
            last[kind] = sentMark;
            if (kind == 0 && Sign(delta) > 0)
            {
                // Lifetime earnings unlock things in the shop, for both players.
                FieldInfo total = Field("totalMoney");
                object newTotal = add.Invoke(null, new[] { total.GetValue(Session.Sys), delta });
                total.SetValue(Session.Sys, newTotal);
                try
                {
                    PCShop shop = Session.Sys.PCShop;
                    if (shop && !shop.allArrival)
                    {
                        AccessTools.Method(typeof(PCShop), "Arrival").Invoke(shop, new[] { newTotal, false });
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogProblem("shop unlock", ex);
                }
            }
        }

        public static void SetAbsolute(int kind, string valueText)
        {
            EnsureTypes();
            Set(kind, Parse(valueText));
        }

        private static void Set(int kind, object value)
        {
            SystemManager sys = Session.Sys;
            Field(Fields[kind]).SetValue(sys, value);
            last[kind] = value;
            try
            {
                Field(DisplayFields[kind]).SetValue(sys, value);
                Field(TargetFields[kind]).SetValue(sys, value);
                AccessTools.Method(typeof(SystemManager), RefreshMethods[kind]).Invoke(sys, null);
                if (sys.PCShop)
                {
                    sys.PCShop.ImageColorChange();
                }
            }
            catch (Exception ex)
            {
                Plugin.LogProblem("money display", ex);
            }
        }
    }
}
