using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Each player has an anvil of their own, in the same places in both copies: player 1 works at the room's anvil, and
    /// player 2 at a second one beside it, between that one and the furnace. Player 2's copy moves the game's whole forging
    /// station (anvil, work spot, sword spot, hammer, gauge) to the second place, so player 2 really works there. Each
    /// copy shows the other player's anvil and hammer as a copy that is only seen, so everything else (swords, hammer,
    /// the partner's figure) is simply shown where the partner's copy says it is.
    /// The weapon rack works the same way: player 1's on the left wall, player 2's on the right.
    /// </summary>
    internal static class Workshop
    {
        /// <summary>Player 2's anvil is a little smaller than the room's, so it fits between that one and the furnace.</summary>
        private const float Scale = 0.85f;
        private const float Gap = 2.05f;

        private static readonly string[] anvilParts = { "stump", "anvil", "striking face", "heel step", "horn", "hoop", "scoring", "cleat", "bolt", "chain" };
        private static readonly string[] otherParts = { "hammer", "instrument", "slag" };

        private static GameObject partnerHammer;
        private static bool isHammerPlaced;

        internal static void ShowPartnerHammer(Vector3 position, Quaternion rotation)
        {
            if (partnerHammer == null)
            {
                return;
            }
            partnerHammer.transform.SetPositionAndRotation(position, rotation);
            isHammerPlaced = true;
        }

        internal static void Prepare(GPT6ForgeRoom room)
        {
            if (room.workStand == null || room.workStand.parent == null || room.hammer == null)
            {
                Plugin.Log("PROBLEM: no forging station found, both players share the one anvil.");
                return;
            }
            Transform station = room.workStand.parent;
            Vector3 first = station.position;
            Vector3 second = first + new Vector3(Gap, 0f, 0f);
            bool isHost = Plugin.Coop.IsHost;

            // The partner's anvil: where player 2's is for player 1, where the room's is for player 2.
            Vector3 partnerAt = isHost ? second : first;
            float partnerScale = isHost ? Scale : 1f;
            var anvil = new GameObject("[LinkedCoop] Partner's anvil");
            int parts = 0;
            var bounds = new Bounds(partnerAt, Vector3.zero);
            for (int i = 0; i < station.childCount; i++)
            {
                Transform part = station.GetChild(i);
                if (!IsAny(part.name, anvilParts) || IsAny(part.name, otherParts))
                {
                    continue;
                }
                foreach (MeshRenderer renderer in part.GetComponentsInChildren<MeshRenderer>())
                {
                    Transform t = renderer.transform;
                    Vector3 at = partnerAt + (t.position - first) * partnerScale;
                    if (Copy(renderer, anvil.transform, at, t.rotation, t.lossyScale * partnerScale))
                    {
                        parts++;
                        bounds.Encapsulate(new Bounds(partnerAt + (renderer.bounds.center - first) * partnerScale, renderer.bounds.size * partnerScale));
                    }
                }
            }
            // Something to bump into, so nobody walks through the other player's anvil.
            BoxCollider solid = anvil.AddComponent<BoxCollider>();
            solid.center = bounds.center;
            solid.size = bounds.size;

            partnerHammer = new GameObject("[LinkedCoop] Partner's hammer");
            int hammerParts = 0;
            foreach (MeshRenderer renderer in room.hammer.GetComponentsInChildren<MeshRenderer>())
            {
                Transform t = renderer.transform;
                hammerParts += Copy(renderer, partnerHammer.transform, room.hammer.InverseTransformPoint(t.position) * partnerScale,
                    Quaternion.Inverse(room.hammer.rotation) * t.rotation, t.lossyScale * partnerScale) ? 1 : 0;
            }
            if (!isHammerPlaced)
            {
                // Until the partner says where it is: resting on their anvil.
                partnerHammer.transform.SetPositionAndRotation(partnerAt + (room.hammerPark.position - first) * partnerScale, room.hammerPark.rotation);
            }

            if (!isHost)
            {
                // A sword already on the anvil (a picked-up day) sits in the anvil's sword spot, so it moves along.
                station.position = second;
                station.localScale *= Scale;
            }
            PrepareRack(room, isHost);
            Plugin.Log($"Player 1's anvil at {first.ToString("F2")}, player 2's at {second.ToString("F2")}. "
                + $"The partner's is made from {parts} parts and their hammer from {hammerParts}.");
        }

        // The bare bricks of the left and the right wall are at x = -2.87 and 3.73, so this is the middle between them.
        private const float MiddleX = 0.43f;

        /// <summary>
        /// Player 2's weapon rack hangs on the right wall, straight across from player 1's on the left. As with the anvil,
        /// player 2's copy moves the game's own rack there, with its three places, and each copy shows the other's as a
        /// copy that is only seen. The partner's swords then hang where the partner's copy says they are.
        /// </summary>
        private static void PrepareRack(GPT6ForgeRoom room, bool isHost)
        {
            Transform rack = room.rackSlots != null && room.rackSlots.Length >= 3 ? room.rackSlots[0].transform.parent : null;
            if (rack == null || room.rackSlots[1].transform.parent != rack || room.rackSlots[2].transform.parent != rack)
            {
                Plugin.Log("PROBLEM: no weapon rack found, both players share the one place for it.");
                return;
            }
            Vector3 middle = room.rackSlots[1].transform.position;
            var turn = Quaternion.Euler(0f, 180f, 0f);
            Vector3 Across(Vector3 at) => new Vector3(2f * MiddleX - at.x, at.y, 2f * middle.z - at.z);

            var partnerRack = new GameObject("[LinkedCoop] Partner's weapon rack");
            int parts = 0;
            foreach (MeshRenderer renderer in rack.GetComponentsInChildren<MeshRenderer>())
            {
                if (renderer.GetComponentInParent<GPT6Sword>() != null)
                {
                    continue;
                }
                Transform t = renderer.transform;
                parts += Copy(renderer, partnerRack.transform, isHost ? Across(t.position) : t.position,
                    isHost ? turn * t.rotation : t.rotation, t.lossyScale) ? 1 : 0;
            }
            if (!isHost)
            {
                rack.SetPositionAndRotation(Across(rack.position), turn * rack.rotation);
            }
            Plugin.Log($"This player's weapon rack is at {room.rackSlots[1].transform.position.ToString("F2")}; the partner's is made from {parts} parts.");
        }

        /// <summary>The empty place in this player's racks nearest to a point, or to the point across the room from it.</summary>
        internal static GPT6WeaponRackSlot NearestEmptySlot(GPT6ForgeRoom room, Vector3 at)
        {
            GPT6WeaponRackSlot best = null;
            float bestDistance = float.MaxValue;
            foreach (GPT6WeaponRackSlot slot in room.rackSlots)
            {
                if (slot == null || slot.sword != null || slot.socket == null)
                {
                    continue;
                }
                Vector3 here = slot.socket.position;
                var across = new Vector3(2f * MiddleX - at.x, at.y, at.z);
                float distance = Mathf.Min((here - at).sqrMagnitude, (here - across).sqrMagnitude);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = slot;
                }
            }
            return best;
        }

        private static bool IsAny(string name, string[] words)
        {
            foreach (string word in words)
            {
                if (name.Contains(word, System.StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Only what is seen of a part: no colliders and no scripts.</summary>
        private static bool Copy(MeshRenderer source, Transform parent, Vector3 position, Quaternion rotation, Vector3 scale)
        {
            MeshFilter filter = source.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || source.isPartOfStaticBatch)
            {
                // A part that was merged with the rest of the room can't be copied on its own.
                return false;
            }
            var part = new GameObject(source.name);
            part.transform.SetParent(parent, worldPositionStays: false);
            part.transform.localPosition = position;
            part.transform.localRotation = rotation;
            part.transform.localScale = scale;
            part.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            part.AddComponent<MeshRenderer>().sharedMaterials = source.sharedMaterials;
            return true;
        }
    }
}
