using System;
using System.Collections.Generic;
using System.IO;
using LinkedCoop.Core;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LinkedCoop.Game
{
    /// <summary>
    /// The link between the two copies. Player 1's save is the shared game: player 2 is given a copy of it and loads it.
    /// From then on each player has their own open ticket, and each copy repeats what the other player gets done (buy, cash
    /// out, trash), so money, ticket levels and unlocks move along in both. Player 1's table and money are the truth and are sent regularly to correct
    /// anything that went differently in player 2's copy.
    /// </summary>
    public static class Session
    {
        public const byte MsgSnapshotRequest = 2;
        public const byte MsgSnapshot = 3;
        public const byte MsgTable = 4;
        public const byte MsgMoney = 5;
        public const byte MsgCursor = 6;
        public const byte MsgQuit = 8;
        // From here on: things a player did. They are counted, see SendTruth.
        public const byte MsgItemAdd = 20;
        public const byte MsgItemRemove = 21;
        public const byte MsgItemMove = 22;
        public const byte MsgOpen = 23;
        public const byte MsgHide = 24;
        public const byte MsgUse = 25;
        public const byte MsgCashOut = 26;
        public const byte MsgBuy = 27;
        public const byte MsgTrashItem = 28;
        public const byte MsgTrashTicket = 29;
        private const byte FirstAction = 20;

        private const string GameScene = "Game";
        private const float SettleSeconds = 1f;

        private static CoopConfig config;
        private static Link link;
        private static bool isConnected;
        private static string sceneName = string.Empty;
        private static float loadedSince;
        private static bool isLoaded;
        private static bool isWaitingForLoad;
        private static float nextMoneyAt;
        private static float nextTableAt;
        private static double lastMoneySent = double.NaN;
        private static int lastAckSent = -1;
        private static int actionsSent;
        private static int actionsHandled;
        private static readonly Queue<LinkMessage> waiting = new Queue<LinkMessage>();

        /// <summary>True while something the other player did is being repeated here, so it is not sent straight back.</summary>
        internal static bool IsRemote;
        /// <summary>Player 1: something went differently in player 2's copy that only loading the game again puts right.</summary>
        internal static bool NeedsSnapshot;
        /// <summary>Both copies are in the same game and everything that happens here is passed on.</summary>
        internal static bool IsLive { get; private set; }
        internal static bool IsHost => config.IsHost;
        internal static Player Me => isLoaded ? SingletonMonoBehaviour<Player>.Current : null;

        public static void Start(CoopConfig coopConfig)
        {
            config = coopConfig;
            Table.Reset();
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
            if (type >= FirstAction)
            {
                actionsSent++;
            }
            link.Send(type, write);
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
            if (!IsLive)
            {
                return config.IsHost ? null : "Linked co-op: waiting for player 1 to start the game...";
            }
            TableItem theirs = Table.Find(Table.PartnerTicket);
            return theirs == null ? null : $"Player {(config.IsHost ? 2 : 1)} is scratching {theirs.Data.id}";
        }

        public static void Update()
        {
            Actions.ResetFrame();
            TrackScene();
            while (link.Inbox.TryDequeue(out LinkMessage message))
            {
                switch (message.Type)
                {
                    case LinkMessage.Connected:
                        Plugin.Log("Connected to the other copy.");
                        isConnected = true;
                        IsLive = false;
                        actionsSent = actionsHandled = 0;
                        waiting.Clear();
                        if (!config.IsHost)
                        {
                            link.Send(MsgSnapshotRequest);
                        }
                        break;
                    case LinkMessage.Disconnected:
                        Plugin.Log("The other copy is gone.");
                        isConnected = false;
                        IsLive = false;
                        waiting.Clear();
                        Table.SetPartnerTicket(0);
                        PartnerCursor.Hide();
                        break;
                    case MsgSnapshotRequest:
                        if (config.IsHost && isLoaded)
                        {
                            SendSnapshot();
                        }
                        break;
                    case MsgSnapshot:
                        ReceiveSnapshot(message);
                        break;
                    case MsgQuit:
                        Plugin.Log("Player 1 closed the game.");
                        Application.Quit();
                        break;
                    default:
                        waiting.Enqueue(message);
                        break;
                }
            }
            if (!isLoaded || isWaitingForLoad)
            {
                return;
            }
            while (waiting.Count > 0)
            {
                LinkMessage message = waiting.Dequeue();
                try
                {
                    IsRemote = true;
                    Handle(message);
                }
                catch (Exception ex)
                {
                    Plugin.LogProblem("message " + message.Type, ex);
                }
                finally
                {
                    IsRemote = false;
                    Actions.ResetFrame();
                    if (message.Type >= FirstAction)
                    {
                        actionsHandled++;
                    }
                }
            }
            if (NeedsSnapshot)
            {
                NeedsSnapshot = false;
                SendSnapshot();
            }
            if (config.Bot)
            {
                Bot.Update(config);
            }
            if (!IsLive)
            {
                return;
            }
            PartnerCursor.Update();
            if (config.IsHost)
            {
                SendTruth();
            }
        }

        private static void TrackScene()
        {
            string name = SceneManager.GetActiveScene().name;
            if (name != sceneName)
            {
                Plugin.Log($"Scene '{name}'.");
                SceneChanged(name);
            }
            if (isLoaded || sceneName != GameScene)
            {
                if (config.Bot && sceneName != GameScene)
                {
                    Bot.UpdateMenu(config);
                }
                return;
            }
            SaveManager saves = SingletonMonoBehaviour<SaveManager>.Current;
            if (saves == null || !saves.LoadCompleted)
            {
                loadedSince = Time.unscaledTime;
                return;
            }
            if (Time.unscaledTime - loadedSince < SettleSeconds)
            {
                return;
            }
            isLoaded = true;
            isWaitingForLoad = false;
            Plugin.Log("The game is loaded. " + Describe());
            if (config.IsHost && isConnected)
            {
                SendSnapshot();
            }
        }

        private static void SceneChanged(string name)
        {
            sceneName = name;
            isLoaded = false;
            IsLive = false;
            loadedSince = Time.unscaledTime;
            Table.Reset();
            PartnerCursor.Reset();
        }

        private static void SendSnapshot()
        {
            SingletonMonoBehaviour<SaveManager>.Current.SaveNow();
            byte[] save = File.ReadAllBytes(SaveRedirect.SavePath);
            waiting.Clear();
            actionsSent = actionsHandled = 0;
            lastMoneySent = double.NaN;
            link.Send(MsgSnapshot, w =>
            {
                w.Write(save.Length);
                w.Write(save);
            });
            Table.NumberAll();
            IsLive = true;
            SendTable();
            Actions.SendOpenTicket();
            Plugin.Log($"Sent the game to player 2 ({save.Length} bytes, {Describe()}).");
        }

        private static void ReceiveSnapshot(LinkMessage message)
        {
            BinaryReader r = message.Read();
            byte[] save = r.ReadBytes(r.ReadInt32());
            waiting.Clear();
            actionsSent = actionsHandled = 0;
            SaveRedirect.Replace(save);
            isWaitingForLoad = true;
            Plugin.Log($"Got player 1's game ({save.Length} bytes); loading it.");
            SceneManager.LoadScene(GameScene);
            SceneChanged("(loading)");
        }

        /// <summary>
        /// Each message carries how many of player 2's actions were in it. Player 2 only takes it over when that is all
        /// of them: otherwise it is from before something player 2 just did, and a newer one is on its way.
        /// </summary>
        private static void SendTruth()
        {
            float now = Time.unscaledTime;
            if (now >= nextMoneyAt)
            {
                nextMoneyAt = now + 0.2f;
                double money = Me.Wallet.Money;
                if (money != lastMoneySent || lastAckSent != actionsHandled)
                {
                    lastMoneySent = money;
                    lastAckSent = actionsHandled;
                    Send(MsgMoney, w => { w.Write(actionsHandled); w.Write(money); });
                }
            }
            if (now >= nextTableAt)
            {
                nextTableAt = now + 2f;
                SendTable();
            }
        }

        private static void SendTable()
        {
            Send(MsgTable, w =>
            {
                w.Write(actionsHandled);
                w.Write(Progress());
                Table.WriteAll(w);
            });
        }

        private static void Handle(LinkMessage message)
        {
            BinaryReader r = message.Read();
            switch (message.Type)
            {
                case MsgTable:
                    bool isCurrent = r.ReadInt32() == actionsSent;
                    string progress = r.ReadString();
                    if (isCurrent)
                    {
                        Table.TakeOver(r);
                        IsLive = true;
                        if (progress != Progress())
                        {
                            Plugin.Log($"DIFFERENT progress: player 1 has {progress}, here it is {Progress()}.");
                        }
                    }
                    break;
                case MsgMoney:
                    int ack = r.ReadInt32();
                    double money = r.ReadDouble();
                    double mine = Me.Wallet.Money;
                    if (ack == actionsSent && Math.Abs(mine - money) > Math.Max(1e-6, Math.Abs(money) * 1e-9))
                    {
                        Plugin.Log($"Money corrected from {mine} to {money}.");
                        Me.Wallet.SetMoney(money);
                    }
                    break;
                case MsgCursor:
                    PartnerCursor.Receive(r);
                    break;
                default:
                    Actions.Receive(message.Type, r);
                    break;
            }
        }

        /// <summary>A short text that is the same in both copies as long as levels and upgrades are.</summary>
        internal static string Progress()
        {
            PrestigeLayerOneData run = SaveData.Current.layerOne;
            int levels = 0, xp = 0, upgrades = 0;
            foreach (var entry in run.ticketProgressionDict)
            {
                levels += entry.Value.level;
                xp += entry.Value.xp;
            }
            foreach (var entry in run.upgradeDataDict)
            {
                upgrades += entry.Value.buyCount;
            }
            return $"tickets {run.ticketsCompleted}, levels {levels}, xp {xp}, upgrades {upgrades}";
        }

        internal static string Describe() => $"money {Me.Wallet.Money}, {Table.Describe()}, {Progress()}";
    }
}
