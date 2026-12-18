using System.Collections.Generic;
using System.IO;
using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Both copies have all the swords of the day. Each player forges their own half; their copy sends where those swords
    /// are and what became of them, and this copy makes its own swords with the same numbers follow.
    /// </summary>
    internal static class SwordSync
    {
        private class Partner
        {
            public int Place;
            public bool IsDelivered;
            public Vector3 Position;
            public Quaternion Rotation = Quaternion.identity;
            public bool HasPose;
            public string State;
            public string AppliedState;
        }

        private class Mine
        {
            public int Place = -1;
            public bool IsDelivered;
            public Vector3 Position;
            public Quaternion Rotation;
            public string Key;
        }

        private static readonly Dictionary<int, Partner> partners = new Dictionary<int, Partner>();
        private static readonly Dictionary<int, Mine> mine = new Dictionary<int, Mine>();
        private static int round = -1;
        private static float nextPoseAt;

        internal static void Reset(int newRound)
        {
            round = newRound;
            partners.Clear();
            mine.Clear();
        }

        /// <summary>Where the partner last said one of their swords is.</summary>
        internal static bool TryGetPartnerPose(int serial, out int place, out Vector3 position, out Quaternion rotation)
        {
            place = 0;
            position = default;
            rotation = Quaternion.identity;
            if (!partners.TryGetValue(serial, out Partner partner) || !partner.HasPose || partner.IsDelivered)
            {
                return false;
            }
            place = partner.Place;
            position = partner.Position;
            rotation = partner.Rotation;
            return true;
        }

        /// <summary>Sends everything again, for a partner who just connected.</summary>
        internal static void SendAll() => mine.Clear();

        // ---- this player's swords ----

        internal static void Send(GPT6ForgeRoom room)
        {
            bool sendPoses = Time.unscaledTime >= nextPoseAt;
            if (sendPoses)
            {
                nextPoseAt = Time.unscaledTime + 1f / 30f;
            }
            var delivered = room.Delivered();
            foreach (GPT6Sword sword in room.DaySwords())
            {
                if (!Rules.IsMine(sword))
                {
                    continue;
                }
                int serial = sword.serial;
                if (!mine.TryGetValue(serial, out Mine last))
                {
                    mine[serial] = last = new Mine();
                }
                string key = $"{sword.grade}|{sword.value}|{sword.strikes}|{sword.broken}|{sword.heated}|{sword.resultStreak}";
                if (key != last.Key)
                {
                    last.Key = key;
                    string state = sword.Capture();
                    Session.Send(Session.MsgSwordState, w =>
                    {
                        w.Write(round);
                        w.Write(serial);
                        w.Write(state);
                    });
                }
                int place = sword.GetPlace();
                bool isDelivered = delivered.Contains(sword);
                bool isChanged = place != last.Place || isDelivered != last.IsDelivered;
                if (!isChanged && !sendPoses)
                {
                    continue;
                }
                Vector3 position = sword.transform.position;
                Quaternion rotation = sword.transform.rotation;
                if (!isChanged && (position - last.Position).sqrMagnitude < 1e-6f && Quaternion.Angle(rotation, last.Rotation) < 0.2f)
                {
                    continue;
                }
                last.Place = place;
                last.IsDelivered = isDelivered;
                last.Position = position;
                last.Rotation = rotation;
                Session.Send(Session.MsgSwordPose, w =>
                {
                    w.Write(round);
                    w.Write(serial);
                    w.Write((byte)place);
                    w.Write(isDelivered);
                    w.Write(position);
                    w.Write(rotation);
                });
            }
        }

        // ---- the partner's swords ----

        internal static void ReceivePose(BinaryReader r)
        {
            int day = r.ReadInt32();
            int serial = r.ReadInt32();
            if (day != round)
            {
                return;
            }
            Partner partner = Get(serial);
            int place = r.ReadByte();
            bool isDelivered = r.ReadBoolean();
            if (place != partner.Place || isDelivered != partner.IsDelivered)
            {
                Resume.MarkPartnerChanged();
            }
            partner.Place = place;
            partner.IsDelivered = isDelivered;
            partner.Position = r.ReadVector3();
            partner.Rotation = r.ReadQuaternion();
            partner.HasPose = true;
        }

        internal static void ReceiveState(BinaryReader r)
        {
            int day = r.ReadInt32();
            int serial = r.ReadInt32();
            if (day == round)
            {
                Get(serial).State = r.ReadString();
                Resume.MarkPartnerChanged();
            }
        }

        private static Partner Get(int serial)
        {
            if (!partners.TryGetValue(serial, out Partner partner))
            {
                partners[serial] = partner = new Partner();
            }
            return partner;
        }

        internal static void Apply(GPT6ForgeRoom room)
        {
            foreach (GPT6Sword sword in room.DaySwords())
            {
                if (Rules.IsMine(sword) || !partners.TryGetValue(sword.serial, out Partner partner) || !partner.HasPose)
                {
                    continue;
                }
                ApplyState(room, sword, partner);
                ApplyPlace(room, sword, partner);
            }
        }

        private static void ApplyState(GPT6ForgeRoom room, GPT6Sword sword, Partner partner)
        {
            if (partner.State == null || partner.State == partner.AppliedState)
            {
                return;
            }
            partner.AppliedState = partner.State;
            int oldGrade = sword.grade;
            int oldStrikes = sword.strikes;
            bool wasBroken = sword.broken;
            sword.Restore(partner.State);
            Vector3 at = partner.Position;
            if (sword.broken && !wasBroken)
            {
                sword.ShowScrap();
                room.PlaySound(GPT6ForgeAudio.Cue.SwordDamage, at);
                Plugin.Log($"Partner broke sword {sword.serial}.");
            }
            else if (sword.strikes != oldStrikes)
            {
                room.PlaySound(sword.grade < oldGrade ? GPT6ForgeAudio.Cue.SwordDamage : GPT6ForgeAudio.Cue.SwordSet, at);
                Plugin.Log($"Partner struck sword {sword.serial}: grade {oldGrade} to {sword.grade}, worth {sword.value:0}.");
            }
            room.Refresh();
        }

        private static void ApplyPlace(GPT6ForgeRoom room, GPT6Sword sword, Partner partner)
        {
            var delivered = room.Delivered();
            bool isDelivered = delivered.Contains(sword);
            if (partner.IsDelivered)
            {
                if (!isDelivered)
                {
                    Transform slot = room.NextTributeSlot();
                    sword.SetPlace(Forge.OnTribute, slot);
                    sword.transform.localPosition = Vector3.zero;
                    sword.transform.localRotation = Quaternion.identity;
                    delivered.Add(sword);
                    room.delivered += sword.value;
                    room.ordersLeft = Mathf.Max(0, room.ordersLeft - 1);
                    room.PlaySound(GPT6ForgeAudio.Cue.SwordFeed, sword.transform.position);
                    room.Refresh();
                    Plugin.Log($"Partner delivered sword {sword.serial}, worth {sword.value:0}. Shared total {room.delivered:0} of {room.quota:0}.");
                }
                return;
            }
            if (isDelivered)
            {
                // The partner took it back from the dragon's table.
                delivered.Remove(sword);
                room.delivered = System.Math.Max(0, room.delivered - sword.value);
                room.ordersLeft++;
                room.Refresh();
            }
            if (sword.GetPlace() != Forge.Moving)
            {
                // "Moving" is a place this copy's player can't take anything from, and it switches physics off.
                sword.SetPlace(Forge.Moving, null);
            }
            float blend = 1f - Mathf.Exp(-18f * Time.unscaledDeltaTime);
            Vector3 target = partner.Position;
            Transform transform = sword.transform;
            bool isFar = (transform.position - target).sqrMagnitude > 9f;
            transform.SetPositionAndRotation(
                isFar ? target : Vector3.Lerp(transform.position, target, blend),
                isFar ? partner.Rotation : Quaternion.Slerp(transform.rotation, partner.Rotation, blend));
        }

        /// <summary>
        /// A new day keeps the unbroken swords left on the floor or the weapon rack and gives new swords the lowest free
        /// numbers. The partner's swords are held in "Moving" here, which the game would throw away, so the ones the partner
        /// left on the floor or the rack are set down as loose swords first: both copies then keep the same swords and number
        /// the new ones the same way. The partner's next update puts each back where it really is.
        /// </summary>
        [HarmonyLib.HarmonyPatch(typeof(GPT6ForgeRoom), nameof(GPT6ForgeRoom.Method_Private_Void_Boolean_Boolean_Boolean_0))]
        private static class NewDayPatch
        {
            private static void Prefix(GPT6ForgeRoom __instance)
            {
                if (__instance.IsTitle())
                {
                    return;
                }
                var delivered = __instance.Delivered();
                foreach (GPT6Sword sword in __instance.DaySwords())
                {
                    if (Rules.IsMine(sword) || sword.broken || delivered.Contains(sword)
                        || !partners.TryGetValue(sword.serial, out Partner partner) || !partner.HasPose
                        || (partner.Place != Forge.Loose && partner.Place != Forge.OnRack) || partner.IsDelivered)
                    {
                        continue;
                    }
                    sword.SetPlace(Forge.Loose, null);
                                        Plugin.Log($"Partner's sword {sword.serial} stays for the next day.");
                }
            }
        }

        /// <summary>
        /// The racks of the extension the players can buy later hang in the same spot in both copies, and a place the
        /// partner filled looks empty to this copy's game. It must not take a second sword.
        /// </summary>
        [HarmonyLib.HarmonyPatch(typeof(GPT6ForgeRoom), nameof(GPT6ForgeRoom.Method_Public_Boolean_GPT6WeaponRackSlot_0))]
        private static class UseRackPatch
        {
            private static bool Prefix(GPT6ForgeRoom __instance, GPT6WeaponRackSlot __0, ref bool __result)
            {
                if (__0 == null || __0.sword != null || __0.socket == null)
                {
                    return true;
                }
                Vector3 at = __0.socket.position;
                foreach (Partner partner in partners.Values)
                {
                    if (partner.HasPose && !partner.IsDelivered && partner.Place == Forge.OnRack && (partner.Position - at).sqrMagnitude < 0.04f)
                    {
                        __instance.Notice("Your partner's sword hangs there.");
                        __result = false;
                        return false;
                    }
                }
                return true;
            }
        }

        /// <summary>One line with every sword and the total, the same in both copies when they agree.</summary>
        internal static string Describe(GPT6ForgeRoom room)
        {
            var parts = new List<string>();
            var delivered = room.Delivered();
            foreach (GPT6Sword sword in room.DaySwords())
            {
                string where = sword.broken ? "broken" : delivered.Contains(sword) ? "paid" : "open";
                parts.Add($"{sword.serial}:g{sword.grade}:{sword.value:0}:{where}");
            }
            parts.Sort(string.CompareOrdinal);
            return $"day {room.Run().round} quota {room.quota:0} paid {room.delivered:0} [{string.Join(" ", parts)}]";
        }
    }

    internal static class LinkTypes
    {
        internal static void Write(this BinaryWriter w, Vector3 v)
        {
            w.Write(v.x);
            w.Write(v.y);
            w.Write(v.z);
        }

        internal static void Write(this BinaryWriter w, Quaternion q)
        {
            w.Write(q.x);
            w.Write(q.y);
            w.Write(q.z);
            w.Write(q.w);
        }

        internal static Vector3 ReadVector3(this BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        internal static Quaternion ReadQuaternion(this BinaryReader r) => new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }
}
