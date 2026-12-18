using System.IO;
using System.Linq;
using BambooRonin.Core.GameState;
using BambooRonin.Progression;
using BambooRonin.UI;
using HarmonyLib;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// The end screen's New Forest and New Run buttons. Player 1 owns the run, so when player 2 presses one,
    /// player 1's copy is asked to start it and player 2 is brought along like always.
    /// </summary>
    public static class NextRun
    {
        public const byte MsgStart = 14;
        public const byte MsgShrines = 15;

        /// <summary>How many shrine rewards player 2 has had, counting the forests before this one. Only used by player 1's copy.</summary>
        private static int partnerShrines;

        private static int CurrentSeed => Session.Context.GameState.Run.Seed;

        public static void Reset() => partnerShrines = 0;

        public static void Handle(byte type, BinaryReader reader)
        {
            // Sent just before a run was left, it can arrive in the next one, where it no longer counts.
            if (reader.ReadInt32() != CurrentSeed || !Plugin.Config.IsHost)
            {
                return;
            }
            if (type == MsgShrines)
            {
                partnerShrines = reader.ReadInt32();
                return;
            }
            int seed = reader.ReadInt32();
            bool keepsUpgrades = reader.ReadBoolean();
            EndScreenPanel panel = Resources.FindObjectsOfTypeAll<EndScreenPanel>().FirstOrDefault(x => x.gameObject.scene.isLoaded);
            if (!panel)
            {
                Plugin.Log("Player 2 asked for a new run, but there is no end screen to start it from.");
                return;
            }
            Plugin.Log($"Player 2 asked for a new run (seed {seed}, upgrades kept: {keepsUpgrades}).");
            Traverse.Create(panel).Method("StartNewRun", new object[] { seed, keepsUpgrades }).GetValue();
        }

        [HarmonyPatch(typeof(EndScreenPanel), "StartNewRun")]
        private static class StartNewRunPatch
        {
            private static bool Prefix(int newSeed, bool keepsUpgrades)
            {
                if (Plugin.Config.IsHost || !Session.CanSend || !Session.IsPartnerConnected)
                {
                    return true;
                }
                int current = CurrentSeed;
                Session.Send(MsgStart, writer =>
                {
                    writer.Write(current);
                    writer.Write(newSeed);
                    writer.Write(keepsUpgrades);
                });
                Plugin.Log($"Asked player 1's copy for a new run (seed {newSeed}, upgrades kept: {keepsUpgrades}).");
                return false;
            }
        }

        [HarmonyPatch(typeof(ProgressionManager), nameof(ProgressionManager.RegisterShrineFound))]
        private static class ShrineFoundPatch
        {
            private static void Postfix(int __result)
            {
                if (Plugin.Config.IsHost || !Session.CanSend)
                {
                    return;
                }
                int current = CurrentSeed;
                Session.Send(MsgShrines, writer =>
                {
                    writer.Write(current);
                    writer.Write(__result + 1);
                });
            }
        }

        /// <summary>Shrines are opened by each player for themselves, so the next forest goes on from whoever opened more.</summary>
        [HarmonyPatch(typeof(ProgressionManager), nameof(ProgressionManager.CaptureKeptProgression))]
        private static class KeptProgressionPatch
        {
            private static void Postfix(ProgressionDataModel __result)
            {
                __result.KeptShrineRewards = Mathf.Max(__result.KeptShrineRewards, partnerShrines);
            }
        }
    }
}
