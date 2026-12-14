using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;

namespace LinkedCoop.Game
{
    /// <summary>
    /// The career both players share: one wallet, one set of tool upgrades, one list of stars.
    /// Player 1's career is the one that counts when the copies link up; after that each copy passes on its changes.
    /// </summary>
    public static class CareerSync
    {
        private static long lastWallet;
        private static bool hasWallet;

        private static SaveGame Save => SaveService.Current;

        /// <summary>Sends how much this copy's money changed, so purchases from both players add up.</summary>
        public static void Update(bool isConnected)
        {
            if (Save == null)
            {
                return;
            }
            long now = Save.walletCents;
            if (!hasWallet || !isConnected)
            {
                hasWallet = true;
                lastWallet = now;
                return;
            }
            if (now == lastWallet)
            {
                return;
            }
            long delta = now - lastWallet;
            lastWallet = now;
            Session.Send(Session.MsgMoney, w => w.Write(delta));
        }

        public static void ApplyMoney(long delta)
        {
            if (Save == null)
            {
                return;
            }
            // Both players spent the same money at the same moment: it stops at zero.
            long next = Math.Max(0L, Save.walletCents + delta);
            ChangeWalletQuietly(next - Save.walletCents);
            SaveService.Save();
            Raise("OnWalletChanged");
        }

        /// <summary>Changes the wallet without that change being sent on as this player's own.</summary>
        private static void ChangeWalletQuietly(long delta)
        {
            Save.walletCents += delta;
            lastWallet += delta;
        }

        public static void ApplyUpgrade(string key, int level)
        {
            if (Save == null || Save.upgrades == null)
            {
                return;
            }
            Save.upgrades.TryGetValue(key, out int mine);
            if (level <= mine)
            {
                return;
            }
            Save.upgrades[key] = level;
            SaveService.Save();
            Raise("OnUpgradesChanged");
        }

        public static void ApplyStar(string levelId, int stars, long rewardCents)
        {
            if (Save == null)
            {
                return;
            }
            LevelCareerProgress level = SaveService.GetCareerLevel(levelId);
            if (level.stars >= stars)
            {
                return; // This copy reached the star by itself and already paid its reward.
            }
            level.stars = stars;
            ChangeWalletQuietly(rewardCents);
            SaveService.Save();
            Raise("OnWalletChanged");
            Raise("CareerProgressChanged");
        }

        /// <summary>Player 1's whole career, sent when the copies link up.</summary>
        public static void WriteAll(BinaryWriter writer)
        {
            SaveGame save = Save;
            writer.Write(save.walletCents);
            var upgrades = save.upgrades ?? new Dictionary<string, int>();
            writer.Write(upgrades.Count);
            foreach (KeyValuePair<string, int> pair in upgrades)
            {
                writer.Write(pair.Key);
                writer.Write(pair.Value);
            }
            var career = save.career ?? new Dictionary<string, LevelCareerProgress>();
            writer.Write(career.Count);
            foreach (KeyValuePair<string, LevelCareerProgress> pair in career)
            {
                writer.Write(pair.Key);
                writer.Write(pair.Value.stars);
                writer.Write(pair.Value.percent);
                writer.Write(pair.Value.fullyCompleted);
            }
        }

        /// <summary>False when this copy has not loaded its own save yet, so there is nothing to put the career into.</summary>
        public static bool ReadAll(BinaryReader reader)
        {
            SaveGame save = Save;
            long wallet = reader.ReadInt64();
            var upgrades = new Dictionary<string, int>();
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string key = reader.ReadString();
                upgrades[key] = reader.ReadInt32();
            }
            var career = new List<LevelCareerProgress>();
            count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                career.Add(new LevelCareerProgress
                {
                    levelId = reader.ReadString(),
                    stars = reader.ReadInt32(),
                    percent = reader.ReadSingle(),
                    fullyCompleted = reader.ReadBoolean()
                });
            }
            if (save == null)
            {
                return false;
            }
            save.walletCents = wallet;
            lastWallet = wallet;
            hasWallet = true;
            save.upgrades = upgrades;
            save.career ??= new Dictionary<string, LevelCareerProgress>();
            foreach (LevelCareerProgress theirs in career)
            {
                LevelCareerProgress mine = SaveService.GetCareerLevel(theirs.levelId);
                mine.stars = theirs.stars;
                mine.percent = theirs.percent;
                mine.fullyCompleted = theirs.fullyCompleted;
            }
            SaveService.Save();
            Raise("OnWalletChanged");
            Raise("OnUpgradesChanged");
            Raise("CareerProgressChanged");
            Plugin.Log($"Took over player 1's career: {wallet} cents, {upgrades.Count} upgrade(s), {career.Count} level(s).");
            return true;
        }

        /// <summary>Tells the game's own screens (wallet, upgrade shop, level list) that something changed.</summary>
        private static void Raise(string eventName)
        {
            try
            {
                var handlers = AccessTools.Field(typeof(SaveService), eventName)?.GetValue(null) as Delegate;
                handlers?.DynamicInvoke();
            }
            catch (Exception ex)
            {
                Plugin.LogProblem("refresh after " + eventName, ex);
            }
        }

        [HarmonyPatch(typeof(SaveService), nameof(SaveService.TryBuyUpgrade))]
        private static class BuyUpgradePatch
        {
            private static void Postfix(string key, bool __result)
            {
                SendUpgrade(key, __result);
            }
        }

        [HarmonyPatch(typeof(SaveService), nameof(SaveService.TryUpgrade))]
        private static class UpgradePatch
        {
            private static void Postfix(string key, bool __result)
            {
                SendUpgrade(key, __result);
            }
        }

        private static void SendUpgrade(string key, bool wasBought)
        {
            if (!wasBought || !Session.IsConnected)
            {
                return;
            }
            int level = SaveService.GetUpgradeLevel(key);
            Session.Send(Session.MsgUpgrade, w =>
            {
                w.Write(key);
                w.Write(level);
            });
        }

        /// <summary>
        /// Each copy works out the stars of the level it shows, so both usually earn a star (and its reward) by themselves.
        /// The reward is therefore kept out of the money changes that are sent, and the star is sent instead,
        /// for the case where the other copy has not reached it.
        /// </summary>
        [HarmonyPatch(typeof(SaveService), nameof(SaveService.EarnCareerStar))]
        private static class EarnStarPatch
        {
            private static void Prefix(string levelId, out long[] __state)
            {
                __state = null;
                if (Save != null)
                {
                    __state = new[] { SaveService.GetCareerLevel(levelId).stars, Save.walletCents };
                }
            }

            private static void Postfix(string levelId, long[] __state)
            {
                if (__state == null || Save == null)
                {
                    return;
                }
                int stars = SaveService.GetCareerLevel(levelId).stars;
                if (stars <= __state[0])
                {
                    return;
                }
                long reward = Save.walletCents - __state[1];
                if (hasWallet)
                {
                    lastWallet += reward;
                }
                if (Session.IsConnected)
                {
                    Session.Send(Session.MsgStar, w =>
                    {
                        w.Write(levelId);
                        w.Write(stars);
                        w.Write(reward);
                    });
                }
            }
        }
    }
}
