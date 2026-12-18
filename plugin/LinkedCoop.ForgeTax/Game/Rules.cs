using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Networking;

namespace LinkedCoop.Game
{
    /// <summary>What co-op changes about the day: twice the swords for twice the tribute, half of the swords for each player.</summary>
    internal static class Rules
    {
        internal const int SwordFactor = 2;
        internal const double QuotaFactor = 2;

        /// <summary>Swords are numbered from 1. Player 1 forges the odd ones, player 2 the even ones.</summary>
        internal static bool IsMine(GPT6Sword sword) => sword.serial % 2 == (Plugin.Coop.IsHost ? 1 : 0);

        [HarmonyPatch(typeof(ForgeCampaign), nameof(ForgeCampaign.Quota), MethodType.Getter)]
        private static class QuotaPatch
        {
            private static void Postfix(ref double __result) => __result *= Bot.IsRacking ? 0.02 : QuotaFactor;
        }

        [HarmonyPatch(typeof(ForgeCampaign), nameof(ForgeCampaign.SwordSupply), MethodType.Getter)]
        private static class SupplyPatch
        {
            private static void Postfix(ref int __result) => __result *= SwordFactor;
        }

        /// <summary>A co-op run skips the dragon's opening story and the free relic after it, and starts with day 1.</summary>
        [HarmonyPatch(typeof(ForgeOpeningTutorial), nameof(ForgeOpeningTutorial.Method_Public_Void_GPT6ForgeRoom_ForgeSavedRun_0))]
        private static class OpeningPatch
        {
            private static bool Prefix(ForgeOpeningTutorial __instance, GPT6ForgeRoom _1)
            {
                _1.field_Private_ForgeOpeningTutorial_0 = null;
                UnityEngine.Object.Destroy(__instance);
                Session.StartDaySoon();
                return false;
            }
        }

        [HarmonyPatch(typeof(GPT6ForgeRoom), nameof(GPT6ForgeRoom.Method_Public_Boolean_GPT6Sword_Boolean_0))]
        private static class PickUpPatch
        {
            private static bool Prefix(GPT6ForgeRoom __instance, GPT6Sword _1, ref bool __result)
            {
                if (Session.IsBellPending)
                {
                    __result = false;
                    return false;
                }
                if (_1 == null || _1.serial <= 0 || IsMine(_1) || __instance.IsTitle())
                {
                    return true;
                }
                __instance.Notice("That sword is your partner's.");
                __result = false;
                return false;
            }
        }

        [HarmonyPatch(typeof(GPT6ForgeRoom), nameof(GPT6ForgeRoom.Method_Public_Boolean_10))]
        private static class BellPatch
        {
            private static bool Prefix(ref bool __result)
            {
                if (Session.MayRing())
                {
                    return true;
                }
                __result = false;
                return false;
            }
        }

        /// <summary>The end of the day: what was paid, and whether the dragon accepts it.</summary>
        [HarmonyPatch(typeof(ForgeCampaign), nameof(ForgeCampaign.Method_Public_Boolean_Double_Func_1_Double_Boolean_0))]
        private static class SettlePatch
        {
            private static void Prefix(ForgeCampaign __instance, double _1, out string __state) =>
                __state = $"day {__instance.round}, paid {_1:0} of {__instance.Quota:0}, {(_1 >= __instance.Quota ? "enough" : "too little")}, lives {__instance.RemainingLives}";

            private static void Postfix(ForgeCampaign __instance, string __state) =>
                Plugin.Log($"SETTLE {__state} to {__instance.RemainingLives} of {__instance.MaxLives}, wallet {__instance.wallet:0}");
        }

        /// <summary>
        /// The game reports anonymous play statistics and scores. Co-op days follow other rules and must not end up
        /// between the solo ones, so nothing is sent from a co-op copy.
        /// </summary>
        [HarmonyPatch(typeof(UnityWebRequest), nameof(UnityWebRequest.SendWebRequest))]
        private static class WebPatch
        {
            private static void Prefix(UnityWebRequest __instance) => __instance.url = "http://127.0.0.1:9/";
        }

        /// <summary>Achievements and scores are made for the solo rules, so both copies stay off Steam.</summary>
        [HarmonyPatch(typeof(ForgeSteamSession), nameof(ForgeSteamSession.TryStart))]
        private static class SteamPatch
        {
            private static bool Prefix() => false;
        }
    }
}
