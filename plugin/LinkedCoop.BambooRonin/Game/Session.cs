using System;
using System.Collections.Generic;
using System.IO;
using BambooRonin;
using BambooRonin.Abilities;
using BambooRonin.Bamboo;
using BambooRonin.Core;
using BambooRonin.Core.GameState;
using BambooRonin.MainMenu;
using BambooRonin.Progression;
using HarmonyLib;
using LinkedCoop.Core;
using Newtonsoft.Json;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// The shared run. Player 1 owns it: whenever they are in a run, player 2 is loaded into a copy of it.
    /// From then on both copies tell each other what changed: cut bamboo, coins, upgrades, abilities, positions.
    /// </summary>
    public static class Session
    {
        private const byte MsgState = 2;
        private const byte MsgToMenu = 3;
        private const byte MsgCut = 4;
        private const byte MsgRegrow = 5;
        private const byte MsgCurrency = 6;
        private const byte MsgUpgrade = 7;
        private const byte MsgAbility = 8;
        private const byte MsgPose = 9;
        private const byte MsgQuit = 10;
        private const byte MsgUproot = 13; // 11 and 12 are PickupSync's, 14 and 15 are NextRun's.

        private static bool isQuittingWithHost;

        private const string MainMenuAddress = "MainMenu";
        private const float PoseInterval = 0.05f;

        private static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
        {
            TypeNameHandling = TypeNameHandling.Auto,
            ReferenceLoopHandling = ReferenceLoopHandling.Ignore
        };

        private static CoopConfig config;
        private static Link link;

        private static GameplayManager game;
        private static GameContext context;

        /// <summary>The run on screen is the shared one, so changes are sent and received.</summary>
        private static bool isLinked;

        /// <summary>A change from the other copy is being applied, so it must not be sent back.</summary>
        private static bool isApplyingRemote;

        private static bool isNextRunFromHost;
        private static string pendingAddress;
        private static GameDataModel pendingState;
        private static readonly List<LinkMessage> heldMessages = new List<LinkMessage>();

        private static int lastCurrency;
        private static float nextPoseTime;
        private static float statusShownUntil;
        private static int cutsSent;
        private static int cutsReceived;
        private static float nextSummaryTime;
        private static int lastSummary;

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
            if (config.IsHost && !isQuittingWithHost)
            {
                // Closing player 1's game ends the session for both.
                link.Send(MsgQuit);
                Plugin.Log("Closing: told player 2's copy to close too.");
            }
            link.Stop();
        }

        public static string GetStatusText()
        {
            if (link == null)
            {
                return null;
            }
            if (!link.IsConnected)
            {
                return $"Co-op P{config.Player}: waiting for the other player's game";
            }
            if (!config.IsHost && !isLinked)
            {
                return pendingAddress != null ? "Co-op P2: joining player 1's run..." : "Co-op P2: linked. Waiting for player 1 to start a run";
            }
            return Time.unscaledTime < statusShownUntil ? $"Co-op P{config.Player}: linked" : null;
        }

        public static void Update()
        {
            while (link.Inbox.TryDequeue(out LinkMessage message))
            {
                try
                {
                    Handle(message);
                }
                catch (Exception ex)
                {
                    Plugin.Log($"Message {message.Type} failed: {ex}");
                }
            }
            LoadPendingScene();
            AutoStartRun();
            if (isLinked && game)
            {
                SendPose();
                Ghost.Update(context.MainCamera);
                if (config.Bot)
                {
                    Bot.Update(context);
                }
            }
            LogSummary();
        }

        // ---- Starting and leaving the shared run -------------------------------------------------

        private static bool hasAutoStarted;
        private static float autoStartTime;

        /// <summary>Test aid (--coop-autostart): the host starts a new run from the main menu without anyone pressing a button.</summary>
        private static void AutoStartRun()
        {
            if (!config.AutoStart || hasAutoStarted || !config.IsHost || !link.IsConnected || game)
            {
                return;
            }
            MainMenuManager[] menus = Resources.FindObjectsOfTypeAll<MainMenuManager>();
            if (menus.Length == 0 || !menus[0].gameObject.scene.isLoaded)
            {
                autoStartTime = 0f;
                return;
            }
            if (autoStartTime == 0f)
            {
                autoStartTime = Time.unscaledTime + 4f;
            }
            if (Time.unscaledTime < autoStartTime)
            {
                return;
            }
            hasAutoStarted = true;
            RunSetupDataModel setup = SaveManager.Profile.LastRunSetup?.Clone() ?? new RunSetupDataModel();
            if (string.IsNullOrEmpty(setup.Map))
            {
                setup.Map = "BambooForest";
            }
            Plugin.Log($"Auto-start: new run on {setup.Map}.");
            Traverse.Create(menus[0]).Method("NewRunPanel_OnRunConfirmed", new object[] { 424242, setup }).GetValue();
        }

        private static void OnGameplayStarted(GameplayManager manager)
        {
            if (Traverse.Create(manager).Field("managers").GetValue() == null)
            {
                return;
            }
            game = manager;
            context = Traverse.Create(manager).Field("gameContext").GetValue<GameContext>();
            lastCurrency = context.ProgressionManager.Currency;
            PickupSync.Reset();
            NextRun.Reset();
            isLinked = config.IsHost || isNextRunFromHost;
            isNextRunFromHost = false;
            Ghost.Create(config.IsHost ? 2 : 1);
            statusShownUntil = Time.unscaledTime + 8f;
            Plugin.Log($"Run started (seed {context.GameState.Run.Seed}, map {context.GameState.Run.Map}), linked: {isLinked}.");
            if (config.IsHost)
            {
                SendState();
            }
            else if (isLinked)
            {
                List<LinkMessage> held = new List<LinkMessage>(heldMessages);
                heldMessages.Clear();
                foreach (LinkMessage message in held)
                {
                    Handle(message);
                }
            }
        }

        private static void OnGameplayEnding(GameplayManager manager)
        {
            if (manager != game)
            {
                return;
            }
            if (config.IsHost)
            {
                link.Send(MsgToMenu);
            }
            Plugin.Log("Run left.");
            game = null;
            context = null;
            isLinked = false;
            Ghost.Destroy();
        }

        private static void SendState()
        {
            if (!game || !link.IsConnected)
            {
                return;
            }
            GameDataModel state = Traverse.Create(game).Method("CreateSaveState").GetValue<GameDataModel>();
            string json = JsonConvert.SerializeObject(state, JsonSettings);
            string address = context.RunManager.GetRunSceneAddress();
            link.Send(MsgState, writer =>
            {
                writer.Write(address);
                writer.Write(json);
            });
            Plugin.Log($"Sent the run to player 2 ({json.Length / 1024} KB, scene '{address}').");
            PickupSync.SendAll();
        }

        private static void ReceiveState(LinkMessage message)
        {
            using BinaryReader reader = message.Read();
            string address = reader.ReadString();
            GameDataModel state = JsonConvert.DeserializeObject<GameDataModel>(reader.ReadString(), JsonSettings);
            // What player 1 carries and what lies on their ground stays theirs, or every piece would count twice.
            state.Player.CarriedCount = 0;
            state.Pickups = new PickupsDataModel();
            if (state.Pandas?.Pandas != null)
            {
                foreach (PandaDataModel panda in state.Pandas.Pandas)
                {
                    panda.CarriedCount = 0;
                }
            }
            pendingState = state;
            pendingAddress = address;
            heldMessages.Clear();
            Plugin.Log($"Player 1's run received (seed {state.Run.Seed}, scene '{address}').");
        }

        private static void LoadPendingScene()
        {
            if (pendingAddress == null || !SceneLoader.Instance)
            {
                return;
            }
            if (Traverse.Create(SceneLoader.Instance).Field("isLoading").GetValue<bool>())
            {
                return;
            }
            string address = pendingAddress;
            pendingAddress = null;
            if (pendingState != null)
            {
                GameLoadRequest.RequestLoad(pendingState);
                pendingState = null;
                isNextRunFromHost = true;
            }
            else if (!game)
            {
                return; // Already in the menu.
            }
            isLinked = false;
            Plugin.Log($"Loading '{address}'.");
            SceneLoader.Instance.LoadSceneByAddress(address);
        }

        // ---- Messages ----------------------------------------------------------------------------

        private static void Handle(LinkMessage message)
        {
            switch (message.Type)
            {
                case LinkMessage.Connected:
                    Plugin.Log("The other copy is connected.");
                    statusShownUntil = Time.unscaledTime + 8f;
                    if (config.IsHost)
                    {
                        SendState();
                    }
                    return;
                case LinkMessage.Disconnected:
                    Plugin.Log("The other copy is gone.");
                    Ghost.Destroy();
                    return;
                case MsgState:
                    if (!config.IsHost)
                    {
                        ReceiveState(message);
                    }
                    return;
                case MsgQuit:
                    if (!config.IsHost)
                    {
                        Plugin.Log("Player 1 closed the game: closing too.");
                        isQuittingWithHost = true;
                        Application.Quit();
                    }
                    return;
                case MsgToMenu:
                    if (!config.IsHost)
                    {
                        pendingState = null;
                        pendingAddress = MainMenuAddress;
                    }
                    return;
            }
            if (!isLinked || !game)
            {
                // The guest is still loading the run these belong to: keep them for when it has.
                if (!config.IsHost && (pendingAddress != null || isNextRunFromHost) && message.Type != MsgPose)
                {
                    heldMessages.Add(message);
                }
                return;
            }
            using BinaryReader reader = message.Read();
            isApplyingRemote = true;
            try
            {
                switch (message.Type)
                {
                    case MsgCut:
                    {
                        var handle = new StalkHandle(reader.ReadInt32(), reader.ReadInt32());
                        var plane = new Plane(new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()), reader.ReadSingle());
                        bool isTrim = reader.ReadBoolean();
                        if (isTrim)
                        {
                            context.BambooFieldManager.TryTrimStump(handle, plane, out _);
                        }
                        else
                        {
                            context.BambooFieldManager.TryCutStalk(handle, plane);
                        }
                        cutsReceived++;
                        break;
                    }
                    case MsgUproot:
                        context.BambooFieldManager.TryUproot(new StalkHandle(reader.ReadInt32(), reader.ReadInt32()));
                        cutsReceived++;
                        break;
                    case MsgRegrow:
                        context.BambooFieldManager.TryRegrowStalk(new StalkHandle(reader.ReadInt32(), reader.ReadInt32()));
                        break;
                    case MsgCurrency:
                        ApplyCurrency(reader.ReadInt32());
                        break;
                    case MsgUpgrade:
                    {
                        var upgrade = (EUpgrade)reader.ReadInt32();
                        int level = reader.ReadInt32();
                        ProgressionManager progression = context.ProgressionManager;
                        if (level > progression.GetLevel(upgrade))
                        {
                            if (progression.GrantUpgradeLevels(upgrade, level - progression.GetLevel(upgrade)) == 0)
                            {
                                SetEndlessLevel(progression, upgrade, level);
                            }
                            Plugin.Log($"Upgrade from the other player: {upgrade} is now level {progression.GetLevel(upgrade)}.");
                        }
                        break;
                    }
                    case MsgAbility:
                    {
                        var ability = (EAbility)reader.ReadInt32();
                        if (context.ProgressionManager.UnlockAbility(ability))
                        {
                            Plugin.Log($"Ability from the other player: {ability}.");
                        }
                        break;
                    }
                    case PickupSync.MsgAdd:
                    case PickupSync.MsgRemove:
                        PickupSync.Handle(message.Type, reader);
                        break;
                    case NextRun.MsgStart:
                    case NextRun.MsgShrines:
                        NextRun.Handle(message.Type, reader);
                        break;
                    case MsgPose:
                        Ghost.SetPose(new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()), reader.ReadSingle());
                        break;
                }
            }
            finally
            {
                isApplyingRemote = false;
            }
        }

        internal static bool CanSend => isLinked && !isApplyingRemote && game;

        internal static bool IsPartnerConnected => link.IsConnected;

        internal static bool IsApplyingRemote => isApplyingRemote;

        internal static GameContext Context => context;

        internal static void Send(byte type, Action<BinaryWriter> write) => link.Send(type, write);

        private static void SendCut(StalkHandle handle, Plane plane, bool isTrim)
        {
            if (!CanSend)
            {
                return;
            }
            cutsSent++;
            link.Send(MsgCut, writer =>
            {
                writer.Write(handle.Chunk);
                writer.Write(handle.Index);
                writer.Write(plane.normal.x);
                writer.Write(plane.normal.y);
                writer.Write(plane.normal.z);
                writer.Write(plane.distance);
                writer.Write(isTrim);
            });
        }

        private static void SendCurrencyChange(ProgressionManager progression)
        {
            int change = progression.Currency - lastCurrency;
            lastCurrency = progression.Currency;
            if (change != 0 && CanSend)
            {
                link.Send(MsgCurrency, writer => writer.Write(change));
            }
        }

        private static void ApplyCurrency(int change)
        {
            ProgressionManager progression = context.ProgressionManager;
            // The game stops counting at the largest number it can hold; going past that would wrap around and empty the purse.
            int currency = (int)Math.Max(0L, Math.Min(int.MaxValue, (long)progression.Currency + change));
            AccessTools.PropertySetter(typeof(ProgressionManager), nameof(ProgressionManager.Currency)).Invoke(progression, new object[] { currency });
            lastCurrency = currency;
            var changed = AccessTools.Field(typeof(ProgressionManager), "OnCurrencyChanged").GetValue(progression) as Action<int>;
            changed?.Invoke(currency);
        }

        /// <summary>The game refuses to hand out levels of an endless upgrade, so this does what buying one does, without the price.</summary>
        private static void SetEndlessLevel(ProgressionManager progression, EUpgrade upgrade, int level)
        {
            Traverse access = Traverse.Create(progression);
            UpgradeSettings settings = access.Field("settingsByUpgrade").GetValue<UpgradeSettings[]>()[(int)upgrade];
            if (!settings || !settings.IsEndless)
            {
                return;
            }
            access.Field("levels").GetValue<int[]>()[(int)upgrade] = level;
            access.Field("isOpened").GetValue<bool[]>()[(int)upgrade] = true;
            access.Method("UpdateEndlessEffects").GetValue();
            var bought = access.Field("OnUpgradeBought").GetValue() as Action<EUpgrade, int>;
            bought?.Invoke(upgrade, level);
        }

        private static void SendPose()
        {
            if (Time.unscaledTime < nextPoseTime || !context.Player || !context.MainCamera)
            {
                return;
            }
            nextPoseTime = Time.unscaledTime + PoseInterval;
            // The movement module sits on the object that actually walks around.
            var movement = context.Player.GetModule<BambooRonin.Player.PlayerMovementModule>();
            Vector3 position = movement ? movement.transform.position : context.Player.transform.position;
            float yaw = context.MainCamera.transform.eulerAngles.y;
            link.Send(MsgPose, writer =>
            {
                writer.Write(position.x);
                writer.Write(position.y);
                writer.Write(position.z);
                writer.Write(yaw);
            });
        }

        private static void LogSummary()
        {
            if (Time.unscaledTime < nextSummaryTime)
            {
                return;
            }
            nextSummaryTime = Time.unscaledTime + 5f;
            int summary = cutsSent * 100003 + cutsReceived + PickupSync.Added * 31 + PickupSync.Removed * 17 + PickupSync.CountActive();
            if (summary != lastSummary && context != null)
            {
                lastSummary = summary;
                Plugin.Log($"Cuts sent {cutsSent}, received {cutsReceived}; coins {context.ProgressionManager.Currency}; ground pieces {PickupSync.CountActive()} (from partner: {PickupSync.Added} added, {PickupSync.Removed} removed).");
            }
        }

        // ---- Hooks into the game -----------------------------------------------------------------

        [HarmonyPatch(typeof(GameplayManager), "Start")]
        private static class GameplayStartPatch
        {
            private static void Postfix(GameplayManager __instance) => OnGameplayStarted(__instance);
        }

        [HarmonyPatch(typeof(GameplayManager), "OnDestroy")]
        private static class GameplayDestroyPatch
        {
            private static void Prefix(GameplayManager __instance) => OnGameplayEnding(__instance);
        }

        [HarmonyPatch(typeof(BambooFieldManager), nameof(BambooFieldManager.TryCutStalk))]
        private static class CutPatch
        {
            private static void Postfix(StalkHandle handle, Plane worldPlane, bool __result)
            {
                if (__result)
                {
                    SendCut(handle, worldPlane, isTrim: false);
                }
            }
        }

        [HarmonyPatch(typeof(BambooFieldManager), nameof(BambooFieldManager.TryTrimStump))]
        private static class TrimPatch
        {
            private static void Postfix(StalkHandle handle, Plane worldPlane, bool __result)
            {
                if (__result)
                {
                    SendCut(handle, worldPlane, isTrim: true);
                }
            }
        }

        /// <summary>The Last Cut ability takes whole stalks out of the ground instead of cutting them.</summary>
        [HarmonyPatch(typeof(BambooFieldManager), nameof(BambooFieldManager.TryUproot))]
        private static class UprootPatch
        {
            private static void Postfix(StalkHandle handle, bool __result)
            {
                if (__result && CanSend)
                {
                    cutsSent++;
                    link.Send(MsgUproot, writer =>
                    {
                        writer.Write(handle.Chunk);
                        writer.Write(handle.Index);
                    });
                }
            }
        }

        [HarmonyPatch(typeof(BambooFieldManager), nameof(BambooFieldManager.TryRegrowStalk))]
        private static class RegrowPatch
        {
            private static void Postfix(StalkHandle handle, bool __result)
            {
                if (__result && CanSend)
                {
                    link.Send(MsgRegrow, writer =>
                    {
                        writer.Write(handle.Chunk);
                        writer.Write(handle.Index);
                    });
                }
            }
        }

        [HarmonyPatch(typeof(ProgressionManager))]
        private static class ProgressionPatches
        {
            [HarmonyPostfix]
            [HarmonyPatch(nameof(ProgressionManager.AddCurrency))]
            [HarmonyPatch(nameof(ProgressionManager.DepositBamboo))]
            [HarmonyPatch(nameof(ProgressionManager.WithdrawBamboo))]
            private static void CurrencyPostfix(ProgressionManager __instance)
            {
                if (!isApplyingRemote && context != null && __instance == context.ProgressionManager)
                {
                    SendCurrencyChange(__instance);
                }
            }

            [HarmonyPostfix]
            [HarmonyPatch(nameof(ProgressionManager.TryBuyUpgrade))]
            private static void BuyPostfix(ProgressionManager __instance, EUpgrade upgrade, bool __result)
            {
                if (__result && !isApplyingRemote && context != null && __instance == context.ProgressionManager)
                {
                    SendCurrencyChange(__instance);
                    SendUpgrade(__instance, upgrade);
                }
            }

            [HarmonyPostfix]
            [HarmonyPatch(nameof(ProgressionManager.GrantUpgradeLevels))]
            private static void GrantPostfix(ProgressionManager __instance, EUpgrade upgrade, int __result)
            {
                if (__result > 0 && !isApplyingRemote && context != null && __instance == context.ProgressionManager)
                {
                    SendUpgrade(__instance, upgrade);
                }
            }

            [HarmonyPostfix]
            [HarmonyPatch(nameof(ProgressionManager.UnlockAbility))]
            private static void AbilityPostfix(ProgressionManager __instance, EAbility ability, bool __result)
            {
                if (__result && CanSend && __instance == context.ProgressionManager)
                {
                    link.Send(MsgAbility, writer => writer.Write((int)ability));
                }
            }

            private static void SendUpgrade(ProgressionManager progression, EUpgrade upgrade)
            {
                if (CanSend)
                {
                    int level = progression.GetLevel(upgrade);
                    link.Send(MsgUpgrade, writer =>
                    {
                        writer.Write((int)upgrade);
                        writer.Write(level);
                    });
                }
            }
        }
    }
}
