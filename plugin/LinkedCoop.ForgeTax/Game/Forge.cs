using System.Collections.Generic;
using UnityEngine;
using Place = GPT6Sword.EnumNPublicSealedva8vUnique;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Readable names for the game parts the mod uses. The game's own names are scrambled and can change with every
    /// update, so this is the only file that mentions them. The comments say what the game does there.
    /// </summary>
    internal static class Forge
    {
        // Where a sword is.
        internal const int Loose = 0;
        internal const int InHand = 1;
        internal const int Moving = 2;
        internal const int OnAnvil = 3;
        internal const int OnRack = 4;
        internal const int OnTribute = 5;
        internal const int Scrapped = 6;

        private static GPT6ForgeRoom room;
        private static float nextSearchAt;

        internal static GPT6ForgeRoom Room
        {
            get
            {
                if (room == null && Time.unscaledTime >= nextSearchAt)
                {
                    nextSearchAt = Time.unscaledTime + 0.5f;
                    foreach (GPT6ForgeRoom found in Resources.FindObjectsOfTypeAll<GPT6ForgeRoom>())
                    {
                        if (found.gameObject.scene.IsValid())
                        {
                            room = found;
                            break;
                        }
                    }
                }
                return room;
            }
        }

        internal static bool IsTitle(this GPT6ForgeRoom r) => r.field_Private_Boolean_29;
        internal static bool IsTitleReady(this GPT6ForgeRoom r) => r.IsTitle() && !r.field_Private_Boolean_30 && !r.field_Private_Boolean_33;
        /// <summary>Test aid: the title waits for a splash screen that a copy without a window never shows.</summary>
        internal static void SkipSplash(this GPT6ForgeRoom r) => r.field_Private_Boolean_33 = false;
        /// <summary>The sword on the title screen was struck; the next press leaves the title.</summary>
        internal static bool IsTitleStruck(this GPT6ForgeRoom r) => r.field_Private_Boolean_31;
        internal static bool IsBusy(this GPT6ForgeRoom r) => r.field_Private_Boolean_16;
        internal static bool IsSettling(this GPT6ForgeRoom r) => r.field_Private_Boolean_7;
        /// <summary>Makes a new run and has the dragon throw down the swords of day 1.</summary>
        internal static void StartRun(this GPT6ForgeRoom r) => r.Method_Public_Void_Boolean_0(false);
        internal static GPT6Sword Held(this GPT6ForgeRoom r) => r.field_Private_GPT6Sword_3;
        internal static GPT6Sword Anvil(this GPT6ForgeRoom r) => r.field_Private_GPT6Sword_4;
        internal static Il2CppSystem.Collections.Generic.List<GPT6Sword> Swords(this GPT6ForgeRoom r) => r.field_Private_List_1_GPT6Sword_2;
        internal static Il2CppSystem.Collections.Generic.List<GPT6Sword> Delivered(this GPT6ForgeRoom r) => r.field_Private_List_1_GPT6Sword_1;
        /// <summary>The player is standing at the anvil with the camera held there.</summary>
        internal static bool IsWorking(this GPT6ForgeRoom r) => r.player != null && r.player.prop_Boolean_1;

        internal static bool PickUp(this GPT6ForgeRoom r, GPT6Sword sword) => r.Method_Public_Boolean_GPT6Sword_Boolean_0(sword, false);
        internal static bool PutOnAnvil(this GPT6ForgeRoom r) => r.Method_Public_Boolean_9();
        internal static void Strike(this GPT6ForgeRoom r) => r.Method_Public_Void_7();
        internal static bool TakeFromAnvil(this GPT6ForgeRoom r) => r.Method_Public_Boolean_Boolean_1(true);
        internal static void Deliver(this GPT6ForgeRoom r) => r.Method_Public_Void_8();
        internal static bool RingBell(this GPT6ForgeRoom r) => r.Method_Public_Boolean_10();
        /// <summary>Works out the quota, the values and the tribute display again.</summary>
        internal static void Refresh(this GPT6ForgeRoom r) => r.Method_Public_Void_9();
        internal static Transform NextTributeSlot(this GPT6ForgeRoom r) => r.Method_Private_Transform_1();
        internal static void PressOnTitle(this GPT6ForgeRoom r) => r.Method_Private_Void_20();
        internal static ForgeCampaign Run(this GPT6ForgeRoom r) => r.campaign;
        /// <summary>Writes the run file now, as the game does when it is closed.</summary>
        internal static void SaveNow(this GPT6ForgeRoom r) => r.Method_Public_Boolean_6();

        internal static void Notice(this GPT6ForgeRoom r, string text)
        {
            r.field_Private_String_3 = text;
            r.field_Private_Single_10 = Time.time + 2.5f;
        }

        internal static int GetPlace(this GPT6Sword s) => (int)s.place;
        internal static void SetPlace(this GPT6Sword s, int place, Transform parent) => s.Method_Public_Void_EnumNPublicSealedva8vUnique_Transform_0((Place)place, parent);
        internal static string Capture(this GPT6Sword s) => JsonUtility.ToJson(ForgeSavedSword.Method_Public_Static_ForgeSavedSword_GPT6Sword_0(s));

        internal static void Restore(this GPT6Sword s, string json)
        {
            JsonUtility.FromJson<ForgeSavedSword>(json).Method_Public_Void_GPT6Sword_0(s);
            ForgeSwordEvolution looks = s.field_Private_ForgeSwordEvolution_0;
            if (looks != null)
            {
                looks.Method_Public_Void_0();
            }
        }

        internal static void ShowScrap(this GPT6Sword s)
        {
            ForgeScrapVisual scrap = s.GetComponent<ForgeScrapVisual>();
            if (scrap != null)
            {
                scrap.Method_Public_Void_GPT6Sword_0(s);
            }
        }

        internal static void ShowLabel(this GPT6WeaponRackSlot slot) => slot.Method_Public_Void_0();
        /// <summary>Puts the held sword in an empty place of the rack, or takes the one hanging there.</summary>
        internal static bool UseRack(this GPT6ForgeRoom r, GPT6WeaponRackSlot slot) => r.Method_Public_Boolean_GPT6WeaponRackSlot_0(slot);
        /// <summary>The place in the rack the player is looking at.</summary>
        internal static GPT6WeaponRackSlot AimedSlot(this GPT6ForgeRoom r) => r.field_Private_GPT6WeaponRackSlot_0;

        internal static void PlaySound(this GPT6ForgeRoom r, GPT6ForgeAudio.Cue cue, Vector3 at)
        {
            if (r.sound != null)
            {
                r.sound.Method_Public_Void_Cue_Vector3_0(cue, at);
            }
        }

        internal static List<GPT6Sword> DaySwords(this GPT6ForgeRoom r)
        {
            var found = new List<GPT6Sword>();
            var list = r.Swords();
            for (int i = 0; list != null && i < list.Count; i++)
            {
                GPT6Sword sword = list[i];
                if (sword != null && sword.serial > 0)
                {
                    found.Add(sword);
                }
            }
            return found;
        }
    }
}
