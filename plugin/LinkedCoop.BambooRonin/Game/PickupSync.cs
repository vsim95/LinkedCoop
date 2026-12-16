using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BambooRonin.CutPieces;
using HarmonyLib;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Shares the collectible bamboo segments lying on the ground. Every segment gets a number both copies agree on:
    /// when one appears in one copy it is laid on the ground in the other, and when one is picked up, swept away
    /// or taken by a panda in one copy it disappears from the other.
    /// </summary>
    public static class PickupSync
    {
        public const byte MsgAdd = 11;
        public const byte MsgRemove = 12;

        private static readonly Dictionary<SegmentPickup, int> IdByPickup = new Dictionary<SegmentPickup, int>();
        private static readonly Dictionary<int, SegmentPickup> PickupById = new Dictionary<int, SegmentPickup>();

        private static readonly MethodInfo GetPickupMethod = AccessTools.Method(typeof(CutPieceManager), "GetPickup");
        private static readonly MethodInfo SetRestingMethod = AccessTools.Method(typeof(CutPieceManager), "SetResting");
        private static readonly MethodInfo AddActiveMethod = AccessTools.Method(typeof(CutPieceManager), "AddActive");
        private static readonly MethodInfo RemoveActiveMethod = AccessTools.Method(typeof(CutPieceManager), "RemoveActive");
        private static readonly MethodInfo GetRestPositionMethod = AccessTools.Method(typeof(CutPieceManager), "GetRestPosition");
        private static readonly MethodInfo ReturnToPoolMethod = AccessTools.Method(typeof(CutPieceManager), "ReturnToPool", new[] { typeof(SegmentPickup) });
        private static readonly FieldInfo ActivePickupsField = AccessTools.Field(typeof(CutPieceManager), "activePickups");
        private static readonly FieldInfo DynamicPickupsField = AccessTools.Field(typeof(CutPieceManager), "dynamicPickups");
        private static readonly FieldInfo PropertyBlockField = AccessTools.Field(typeof(CutPieceManager), "propertyBlock");

        private static int nextLocalId;
        private static int incomingId;

        public static int Added { get; private set; }
        public static int Removed { get; private set; }

        public static int CountActive()
        {
            CutPieceManager manager = Session.Context?.CutPieceManager;
            return manager ? ((List<SegmentPickup>)ActivePickupsField.GetValue(manager)).Count : 0;
        }

        public static void Reset()
        {
            IdByPickup.Clear();
            PickupById.Clear();
            nextLocalId = 0;
        }

        /// <summary>The host tells a guest that just loaded the run about everything lying on its ground.</summary>
        public static void SendAll()
        {
            CutPieceManager manager = Session.Context?.CutPieceManager;
            if (!manager)
            {
                return;
            }
            var active = (List<SegmentPickup>)ActivePickupsField.GetValue(manager);
            foreach (SegmentPickup pickup in active)
            {
                if (!IdByPickup.TryGetValue(pickup, out int id))
                {
                    id = Register(pickup, NewId());
                }
                SendAdd(pickup, id);
            }
            Plugin.Log($"Sent {active.Count} ground pieces to player 2.");
        }

        public static bool Handle(byte type, BinaryReader reader)
        {
            if (type == MsgAdd)
            {
                ApplyAdd(reader);
                return true;
            }
            if (type == MsgRemove)
            {
                ApplyRemove(reader.ReadInt32());
                return true;
            }
            return false;
        }

        private static int NewId() => Plugin.Config.Player * 100_000_000 + nextLocalId++;

        private static int Register(SegmentPickup pickup, int id)
        {
            IdByPickup[pickup] = id;
            PickupById[id] = pickup;
            return id;
        }

        private static void SendAdd(SegmentPickup pickup, int id)
        {
            Vector3 position = pickup.transform.position;
            Quaternion rotation = pickup.transform.rotation;
            float length = pickup.Length;
            float radius = pickup.Radius;
            float age = pickup.Age;
            bool isAirborne = pickup.IsDynamic;
            Session.Send(MsgAdd, writer =>
            {
                writer.Write(id);
                writer.Write(position.x);
                writer.Write(position.y);
                writer.Write(position.z);
                writer.Write(rotation.x);
                writer.Write(rotation.y);
                writer.Write(rotation.z);
                writer.Write(rotation.w);
                writer.Write(length);
                writer.Write(radius);
                writer.Write(age);
                writer.Write(isAirborne);
            });
        }

        private static void ApplyAdd(BinaryReader reader)
        {
            int id = reader.ReadInt32();
            var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var rotation = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            float length = reader.ReadSingle();
            float radius = reader.ReadSingle();
            float age = reader.ReadSingle();
            bool isAirborne = reader.ReadBoolean();
            CutPieceManager manager = Session.Context.CutPieceManager;
            if (!manager || PickupById.ContainsKey(id))
            {
                return;
            }
            if (isAirborne)
            {
                // It is still tumbling in the other copy: here it simply lies on the ground below.
                position = GetRestPosition(manager, position, radius);
                rotation = Quaternion.Euler(90f, Random.Range(0f, 360f), 0f);
            }
            var pickup = (SegmentPickup)GetPickupMethod.Invoke(manager, null);
            Color color = Session.Context.BambooFieldManager.GetAgeColor(age);
            pickup.Place(position, rotation.normalized, length, radius, age, color, (MaterialPropertyBlock)PropertyBlockField.GetValue(manager));
            SetRestingMethod.Invoke(manager, new object[] { pickup });
            incomingId = id;
            AddActiveMethod.Invoke(manager, new object[] { pickup });
            Added++;
        }

        /// <summary>Any settings a game update adds to this step are left at the game's own defaults.</summary>
        private static Vector3 GetRestPosition(CutPieceManager manager, Vector3 position, float radius)
        {
            ParameterInfo[] parameters = GetRestPositionMethod.GetParameters();
            var arguments = new object[parameters.Length];
            arguments[0] = position;
            arguments[1] = radius;
            for (int i = 2; i < parameters.Length; i++)
            {
                arguments[i] = parameters[i].DefaultValue;
            }
            return (Vector3)GetRestPositionMethod.Invoke(manager, arguments);
        }

        private static void ApplyRemove(int id)
        {
            CutPieceManager manager = Session.Context.CutPieceManager;
            if (!manager || !PickupById.TryGetValue(id, out SegmentPickup pickup) || pickup.ListIndex < 0)
            {
                return; // Already picked up here too.
            }
            if (pickup.IsDynamic)
            {
                pickup.SetDynamic(isDynamic: false);
                ((List<SegmentPickup>)DynamicPickupsField.GetValue(manager)).Remove(pickup);
            }
            RemoveActiveMethod.Invoke(manager, new object[] { pickup });
            ReturnToPoolMethod.Invoke(manager, new object[] { pickup });
            Removed++;
        }

        [HarmonyPatch(typeof(CutPieceManager), "AddActive")]
        private static class AddActivePatch
        {
            private static void Postfix(CutPieceManager __instance, SegmentPickup pickup)
            {
                if (Session.Context == null || __instance != Session.Context.CutPieceManager)
                {
                    return;
                }
                if (Session.IsApplyingRemote)
                {
                    Register(pickup, incomingId);
                }
                else if (Session.CanSend)
                {
                    SendAdd(pickup, Register(pickup, NewId()));
                }
            }
        }

        [HarmonyPatch(typeof(CutPieceManager), "RemoveActive")]
        private static class RemoveActivePatch
        {
            private static void Prefix(SegmentPickup pickup)
            {
                if (pickup.ListIndex < 0 || !IdByPickup.TryGetValue(pickup, out int id))
                {
                    return;
                }
                IdByPickup.Remove(pickup);
                PickupById.Remove(id);
                if (Session.CanSend)
                {
                    Session.Send(MsgRemove, writer => writer.Write(id));
                }
            }
        }
    }
}
