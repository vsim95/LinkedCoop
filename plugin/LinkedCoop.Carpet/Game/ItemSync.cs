using System.IO;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Shares the things a player puts down in the workshop: the two fans and the hydrant.
    /// A few times a second each copy looks at where its own ones are (and whether the hydrant runs);
    /// when that changed, the other copy puts its ones in the same state.
    /// </summary>
    public static class ItemSync
    {
        private const int SlotCount = 3; // 0 = fan, 1 = second fan, 2 = hydrant
        private static readonly string[] Names = { "fan", "second fan", "hydrant" };

        private struct State
        {
            public bool Placed;
            public Vector3 Position;
            public Quaternion Rotation;
            public bool On;

            public bool Differs(State other)
            {
                if (Placed != other.Placed)
                {
                    return true;
                }
                if (!Placed)
                {
                    return false;
                }
                return On != other.On
                    || (Position - other.Position).sqrMagnitude > 0.02f * 0.02f
                    || Quaternion.Angle(Rotation, other.Rotation) > 1f;
            }
        }

        /// <summary>What the other copy was last told, or last told us.</summary>
        private static readonly State[] known = new State[SlotCount];
        private static float nextCheckAt;

        public static void Reset()
        {
            for (int i = 0; i < SlotCount; i++)
            {
                known[i] = default;
            }
        }

        private static GameObject GetObject(global::Player player, int slot) =>
            slot == 0 ? player.nowFan : slot == 1 ? player.nowFan2 : player.nowFountain;

        private static void SetObject(global::Player player, int slot, GameObject item)
        {
            if (slot == 0)
            {
                player.nowFan = item;
            }
            else if (slot == 1)
            {
                player.nowFan2 = item;
            }
            else
            {
                player.nowFountain = item;
            }
        }

        private static State Read(global::Player player, int slot)
        {
            GameObject item = GetObject(player, slot);
            if (!item || !item.activeSelf)
            {
                // Not bought, or picked up and being carried around.
                return default;
            }
            var state = new State { Placed = true, Position = item.transform.position, Rotation = item.transform.rotation, On = true };
            if (slot == 2)
            {
                Merlion hydrant = item.GetComponent<Merlion>();
                state.On = hydrant && hydrant.isWater;
            }
            return state;
        }

        public static void Update()
        {
            if (!Session.CanSend || Time.unscaledTime < nextCheckAt)
            {
                return;
            }
            nextCheckAt = Time.unscaledTime + 0.2f;
            global::Player player = Session.Sys.Player;
            for (int slot = 0; slot < SlotCount; slot++)
            {
                State state = Read(player, slot);
                if (!state.Differs(known[slot]))
                {
                    continue;
                }
                known[slot] = state;
                int sentSlot = slot;
                Session.Send(Session.MsgItem, w => Write(w, sentSlot, state));
                Plugin.Log(state.Placed
                    ? $"Told the other copy: {Names[slot]} at {state.Position}{(slot == 2 ? (state.On ? ", running" : ", off") : string.Empty)}."
                    : $"Told the other copy: {Names[slot]} picked up.");
            }
        }

        private static void Write(BinaryWriter w, int slot, State state)
        {
            w.Write((byte)slot);
            w.Write(state.Placed);
            w.Write(state.Position.x);
            w.Write(state.Position.y);
            w.Write(state.Position.z);
            w.Write(state.Rotation.x);
            w.Write(state.Rotation.y);
            w.Write(state.Rotation.z);
            w.Write(state.Rotation.w);
            w.Write(state.On);
        }

        private static State ReadState(BinaryReader reader, out int slot)
        {
            slot = reader.ReadByte();
            return new State
            {
                Placed = reader.ReadBoolean(),
                Position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                Rotation = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                On = reader.ReadBoolean()
            };
        }

        public static void Apply(BinaryReader reader)
        {
            State state = ReadState(reader, out int slot);
            Apply(slot, state, hideWhenNotPlaced: true);
        }

        /// <summary>Part of the full state: the things the other copy has standing are put down here too; anything only this copy has stays.</summary>
        public static void WriteAll(BinaryWriter w)
        {
            global::Player player = Session.Sys.Player;
            for (int slot = 0; slot < SlotCount; slot++)
            {
                Write(w, slot, Read(player, slot));
            }
        }

        public static void ReadAll(BinaryReader reader)
        {
            for (int i = 0; i < SlotCount; i++)
            {
                State state = ReadState(reader, out int slot);
                Apply(slot, state, hideWhenNotPlaced: false);
            }
        }

        private static void Apply(int slot, State state, bool hideWhenNotPlaced)
        {
            if (slot < 0 || slot >= SlotCount)
            {
                return;
            }
            global::Player player = Session.Sys.Player;
            GameObject item = GetObject(player, slot);
            if (!state.Placed)
            {
                if (hideWhenNotPlaced && item && item.activeSelf)
                {
                    item.SetActive(false);
                    known[slot] = state;
                    Plugin.Log($"The other player picked up the {Names[slot]}.");
                }
                return;
            }
            if (!item)
            {
                // A copy that hasn't bought this yet still has the game's own one standing by, switched off.
                PCShop shop = Session.Sys.PCShop;
                item = slot == 0 ? shop.fan : slot == 1 ? shop.fan2 : shop.fountain;
                if (item)
                {
                    SetObject(player, slot, item);
                    if (slot != 2)
                    {
                        ApplyFanReach(item);
                    }
                }
            }
            if (!item)
            {
                GameObject prefab = slot == 0 ? player.realFanPrefab : slot == 1 ? player.realFanPrefab2 : player.realFountainPrefab;
                if (!prefab)
                {
                    return;
                }
                item = Object.Instantiate(prefab, state.Position, state.Rotation);
                SetObject(player, slot, item);
                if (slot != 2)
                {
                    ApplyFanReach(item);
                }
            }
            else
            {
                item.transform.SetPositionAndRotation(state.Position, state.Rotation);
                Rigidbody body = item.GetComponent<Rigidbody>();
                if (body && !body.isKinematic)
                {
                    body.linearVelocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }
                if (!item.activeSelf)
                {
                    item.SetActive(true);
                }
            }
            if (slot == 2)
            {
                Merlion hydrant = item.GetComponent<Merlion>();
                if (hydrant && hydrant.isWater != state.On)
                {
                    if (state.On)
                    {
                        hydrant.StartParticle();
                    }
                    else
                    {
                        hydrant.StopParticle();
                    }
                }
            }
            known[slot] = Read(player, slot);
            Plugin.Log($"The other player's {Names[slot]} is now at {state.Position}{(slot == 2 ? (state.On ? ", running" : ", off") : string.Empty)}.");
        }

        /// <summary>How far a fan blows comes from this player's own shop upgrade, the same way the game sets it.</summary>
        private static void ApplyFanReach(GameObject fan)
        {
            Wind wind = fan.GetComponent<Wind>();
            if (!wind || !wind.windCollider)
            {
                return;
            }
            float[] widths = { 0f, 1f, 1.4f, 1.8f, 2.4f, 3f };
            int level = Session.Sys.PCShop.fanAreaUpCount;
            if (level >= 1 && level < widths.Length)
            {
                wind.windCollider.size = new Vector3(widths[level], 0.2f, 1f);
            }
        }

        public static string GetSummary()
        {
            global::Player player = Session.Sys.Player;
            string text = string.Empty;
            for (int slot = 0; slot < SlotCount; slot++)
            {
                State state = Read(player, slot);
                if (state.Placed)
                {
                    text += $" [{Names[slot]} {state.Position}{(slot == 2 ? (state.On ? " running" : " off") : string.Empty)}]";
                }
            }
            return text.Length == 0 ? "no fans or hydrant" : text.Trim();
        }

        /// <summary>Test aid: player 1 puts down a fan and a hydrant, moves the fan, switches the hydrant off, picks the fan up.</summary>
        public static void BotStep(int step)
        {
            global::Player player = Session.Sys.Player;
            Vector3 spot = player.transform.position + player.transform.forward * 2f;
            switch (step)
            {
                case 4:
                    Plugin.Log("Test aid: putting down a fan and a hydrant.");
                    if (!player.nowFan)
                    {
                        player.nowFan = Object.Instantiate(player.realFanPrefab, spot, Quaternion.identity);
                    }
                    if (!player.nowFountain)
                    {
                        player.nowFountain = Object.Instantiate(player.realFountainPrefab, spot + Vector3.right * 2f, Quaternion.identity);
                        player.nowFountain.GetComponent<Merlion>().StartParticle();
                    }
                    break;
                case 10:
                    Plugin.Log("Test aid: moving and turning the fan.");
                    player.nowFan.transform.SetPositionAndRotation(player.nowFan.transform.position + new Vector3(1.5f, 0f, 0.5f), Quaternion.Euler(0f, 90f, 0f));
                    break;
                case 14:
                    Plugin.Log("Test aid: switching the hydrant off.");
                    player.nowFountain.GetComponent<Merlion>().StopParticle();
                    break;
                case 18:
                    Plugin.Log("Test aid: picking the fan up.");
                    player.nowFan.SetActive(false);
                    break;
                case 22:
                    Plugin.Log("Test aid: putting the fan back down.");
                    player.nowFan.SetActive(true);
                    break;
            }
        }
    }
}
