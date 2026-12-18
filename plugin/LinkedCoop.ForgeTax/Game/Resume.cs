using HarmonyLib;
using UnityEngine;
using Place = GPT6Sword.EnumNPublicSealedva8vUnique;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Saving and picking up a co-op day. Here the partner's swords are held in "Moving", a state the game would save as
    /// it is: they would come back stuck where they were, unusable. So they are saved where the partner really has them,
    /// and after a saved day is picked up, each copy hands the partner's swords back to the sync.
    /// </summary>
    internal static class Resume
    {
        private static bool isPartnerChanged;
        private static float savedAt;

        /// <summary>
        /// The game saves after this player's own actions, and when it is closed. What the partner does doesn't count as
        /// an action here, so after a change of theirs this copy saves too, a few seconds later at most: the day is
        /// then never far behind, even if the game is not closed properly.
        /// </summary>
        internal static void MarkPartnerChanged() => isPartnerChanged = true;

        internal static void SaveIfNeeded(GPT6ForgeRoom room)
        {
            if (!isPartnerChanged || Time.unscaledTime - savedAt < 3f || room.IsTitle() || room.IsSettling() || room.IsBusy())
            {
                return;
            }
            isPartnerChanged = false;
            savedAt = Time.unscaledTime;
            room.SaveNow();
        }

        private static bool IsMine(int serial) => serial % 2 == (Plugin.Coop.IsHost ? 1 : 0);

        /// <summary>The game's snapshot of the day, taken for every save.</summary>
        [HarmonyPatch(typeof(GPT6ForgeRoom), nameof(GPT6ForgeRoom.Method_Public_ForgeSavedRun_0))]
        private static class SnapshotPatch
        {
            private static void Postfix(ForgeSavedRun __result)
            {
                if (__result?.swords == null)
                {
                    return;
                }
                foreach (ForgeSavedSword saved in __result.swords)
                {
                    if (saved == null || IsMine(saved.serial) || (int)saved.place != Forge.Moving
                        || !SwordSync.TryGetPartnerPose(saved.serial, out int place, out Vector3 position, out Quaternion rotation))
                    {
                        continue;
                    }
                    saved.place = (Place)place;
                    saved.position = position;
                    saved.rotation = rotation;
                    saved.velocity = Vector3.zero;
                    saved.angularVelocity = Vector3.zero;
                }
            }
        }

        /// <summary>
        /// Right after a saved day is picked up: the game put every sword back as it was saved, the partner's as well, so
        /// one could be in this player's hand, on their anvil or in their rack. Those go back to the partner.
        /// </summary>
        internal static void HandBackPartnerSwords(GPT6ForgeRoom room)
        {
            int count = 0;
            int freed = 0;
            foreach (GPT6Sword sword in room.DaySwords())
            {
                if (IsMine(sword.serial) && sword.GetPlace() == Forge.Moving && !room.Delivered().Contains(sword))
                {
                    // A save from mod 1.0.0 before co-op continue kept the partner's swords in "Moving", where nobody
                    // can take them: back in their owner's copy they would hang there for good.
                    SetFree(room, sword);
                    freed++;
                    continue;
                }
                if (IsMine(sword.serial) || room.Delivered().Contains(sword) || sword.broken && sword.GetPlace() == Forge.Scrapped)
                {
                    continue;
                }
                if (room.Held() == sword)
                {
                    room.field_Private_GPT6Sword_3 = null;
                }
                if (room.Anvil() == sword)
                {
                    room.field_Private_GPT6Sword_4 = null;
                }
                if (room.rackSlots != null)
                {
                    foreach (GPT6WeaponRackSlot slot in room.rackSlots)
                    {
                        if (slot != null && slot.sword == sword)
                        {
                            slot.sword = null;
                        }
                    }
                }
                if (sword.GetPlace() != Forge.Moving)
                {
                    sword.SetPlace(Forge.Moving, null);
                }
                count++;
            }
            HangBack(room);
            Plugin.Log($"Picked up the saved day: {count} of the partner's swords handed back to them"
                + (freed > 0 ? $", {freed} of this player's set free." : "."));
        }

        /// <summary>
        /// Player 2's copy starts from player 1's save, which doesn't say which place of player 2's rack a sword was in,
        /// only where it hung. It goes back into the nearest place; without one the player couldn't take it any more.
        /// </summary>
        private static void HangBack(GPT6ForgeRoom room)
        {
            foreach (GPT6Sword sword in room.DaySwords())
            {
                if (!IsMine(sword.serial) || sword.GetPlace() != Forge.OnRack || IsInRack(room, sword))
                {
                    continue;
                }
                GPT6WeaponRackSlot slot = Workshop.NearestEmptySlot(room, sword.transform.position);
                if (slot == null)
                {
                    SetFree(room, sword);
                    continue;
                }
                slot.sword = sword;
                sword.SetPlace(Forge.OnRack, slot.socket);
                sword.transform.localPosition = Vector3.zero;
                sword.transform.localRotation = Quaternion.identity;
                slot.ShowLabel();
                Plugin.Log($"Sword {sword.serial} is back in place {slot.index + 1} of this player's rack.");
            }
        }

        private static bool IsInRack(GPT6ForgeRoom room, GPT6Sword sword)
        {
            foreach (GPT6WeaponRackSlot slot in room.rackSlots)
            {
                if (slot != null && slot.sword == sword)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>A broken sword goes to the scrap as usual; a whole one drops to the floor in front of this player's anvil.</summary>
        private static void SetFree(GPT6ForgeRoom room, GPT6Sword sword)
        {
            if (sword.broken)
            {
                sword.SetPlace(Forge.Scrapped, null);
                sword.ShowScrap();
                return;
            }
            Vector3 anvil = room.workStand != null && room.workStand.parent != null ? room.workStand.parent.position : sword.transform.position;
            sword.SetPlace(Forge.Loose, null);
            sword.transform.SetPositionAndRotation(new Vector3(anvil.x, anvil.y + 0.4f, anvil.z - 0.8f), Quaternion.Euler(0f, 90f, 90f));
            Rigidbody body = sword.GetComponent<Rigidbody>();
            if (body != null)
            {
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
        }
    }
}
