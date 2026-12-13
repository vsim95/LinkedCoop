using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Shares the bubbles (the game calls them "Form"): they appear on both screens, get wet, merge, move and
    /// disappear on both. Each copy still runs its own physics, so a bubble one player pushes is nudged along
    /// on the other screen rather than moved pixel for pixel.
    /// The copy that made a bubble pays out its money, so a bubble that reaches the drain on both screens pays once.
    /// </summary>
    public static class BubbleSync
    {
        private const int IdBlock = 100_000_000;
        /// <summary>A new bubble flies in an arc for a moment; it is announced once it has landed.</summary>
        private const float AnnounceDelay = 1f;
        private const float MovingSpeedSqr = 0.01f;

        private class Entry
        {
            public Form Form;
            public Rigidbody Body;
            public bool WasMoving;
            /// <summary>Until this time the other copy is moving this bubble, so its positions are followed and not sent back.</summary>
            public float RemoteUntil;
        }

        private struct Pending
        {
            public Form Form;
            public float At;
        }

        private static readonly Dictionary<int, Entry> byId = new Dictionary<int, Entry>();
        private static readonly Dictionary<Form, int> ids = new Dictionary<Form, int>();
        private static readonly List<Pending> pending = new List<Pending>();
        private static readonly HashSet<int> changed = new HashSet<int>();
        private static readonly List<int> scratch = new List<int>();
        private static int nextLocalId;
        private static bool isQuietReturn;
        private static float nextMoveAt;
        private static int sent;
        private static int received;
        private static int paidForPartner;

        private static bool IsMine(int id) => id / IdBlock == Plugin.Config.Player;

        public static void Reset()
        {
            byId.Clear();
            ids.Clear();
            pending.Clear();
            changed.Clear();
        }

        public static string GetSummary() => $"{byId.Count} bubble(s) (told {sent}, heard {received}, paid out for partner {paidForPartner})";

        private static void Register(int id, Form form)
        {
            byId[id] = new Entry { Form = form, Body = form.rb ? form.rb : form.GetComponent<Rigidbody>() };
            ids[form] = id;
        }

        private static void Unregister(int id)
        {
            if (byId.TryGetValue(id, out Entry entry))
            {
                byId.Remove(id);
                ids.Remove(entry.Form);
                changed.Remove(id);
            }
        }

        private static int ValueOf(Form form)
        {
            int value = 1;
            for (int type = form.GetPriceType(); type > 1; type--)
            {
                value *= 10;
            }
            return value;
        }

        private static bool IsMoving(Rigidbody body) =>
            body && !body.isKinematic && !body.IsSleeping() && body.linearVelocity.sqrMagnitude > MovingSpeedSqr;

        // ---- Hooks into the game ----

        [HarmonyPatch(typeof(ObjectPool), nameof(ObjectPool.Rent))]
        private static class RentPatch
        {
            private static void Postfix(GameObject __result)
            {
                if (!__result || Session.IsApplyingRemote || !Session.CanSend)
                {
                    return;
                }
                if (__result.TryGetComponent(out Form form))
                {
                    pending.Add(new Pending { Form = form, At = Time.time + AnnounceDelay });
                }
            }
        }

        [HarmonyPatch(typeof(ObjectPool), nameof(ObjectPool.Return))]
        private static class ReturnPatch
        {
            private static void Prefix(GameObject go)
            {
                if (!go || !go.TryGetComponent(out Form form))
                {
                    return;
                }
                for (int i = pending.Count - 1; i >= 0; i--)
                {
                    if (pending[i].Form == form)
                    {
                        pending.RemoveAt(i);
                    }
                }
                if (!ids.TryGetValue(form, out int id))
                {
                    return;
                }
                Unregister(id);
                if (!Session.IsApplyingRemote && !isQuietReturn && Session.CanSend)
                {
                    Session.Send(Session.MsgBubbleRemove, w => w.Write(id));
                }
            }
        }

        /// <summary>A bubble reached the drain. Its maker pays; the other copy just reports it.</summary>
        [HarmonyPatch(typeof(Form), nameof(Form.CollectByDrainer))]
        private static class CollectPatch
        {
            private static bool Prefix(Form __instance)
            {
                if (Session.IsApplyingRemote || !Session.CanSend || !ids.TryGetValue(__instance, out int id) || IsMine(id))
                {
                    return true;
                }
                Session.Send(Session.MsgBubbleCollect, w => w.Write(id));
                isQuietReturn = true;
                try
                {
                    __instance.GetComponent<PooledObject>().Pool.Return(__instance.gameObject);
                }
                finally
                {
                    isQuietReturn = false;
                }
                return false;
            }
        }

        [HarmonyPatch(typeof(Form))]
        private static class ChangePatch
        {
            [HarmonyPostfix]
            [HarmonyPatch(nameof(Form.OKSqueegee))]
            [HarmonyPatch(nameof(Form.PromotePrice))]
            [HarmonyPatch(nameof(Form.PromotePriceKeepVisual))]
            [HarmonyPatch(nameof(Form.GrowUnknownSize))]
            private static void Postfix(Form __instance)
            {
                if (!Session.IsApplyingRemote && ids.TryGetValue(__instance, out int id))
                {
                    changed.Add(id);
                }
            }
        }

        /// <summary>Bubbles merge into bigger ones on a timer. Only player 1's copy decides which, so both don't merge different ones.</summary>
        [HarmonyPatch(typeof(FoamFusionManager), "TryFusion")]
        private static class FusionPatch
        {
            private static bool Prefix()
            {
                return Plugin.Config == null || !Plugin.Config.Enabled || Plugin.Config.IsHost || !Session.CanSend;
            }
        }

        // ---- Sending ----

        public static void Update()
        {
            if (!Session.CanSend)
            {
                pending.Clear();
                return;
            }
            float now = Time.time;
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                Pending item = pending[i];
                if (now < item.At)
                {
                    continue;
                }
                pending.RemoveAt(i);
                if (!item.Form || !item.Form.gameObject.activeInHierarchy || ids.ContainsKey(item.Form))
                {
                    continue;
                }
                int id = Plugin.Config.Player * IdBlock + ++nextLocalId;
                Register(id, item.Form);
                Form form = item.Form;
                Session.Send(Session.MsgBubbleSpawn, w => WriteBubble(w, id, form));
                sent++;
            }

            if (changed.Count > 0)
            {
                scratch.Clear();
                scratch.AddRange(changed);
                changed.Clear();
                foreach (int id in scratch)
                {
                    if (byId.TryGetValue(id, out Entry entry) && entry.Form)
                    {
                        Form form = entry.Form;
                        Session.Send(Session.MsgBubbleState, w => WriteBubble(w, id, form));
                    }
                }
            }

            if (Time.unscaledTime >= nextMoveAt)
            {
                nextMoveAt = Time.unscaledTime + 0.15f;
                SendMoves(now);
            }
        }

        private static void WriteBubble(BinaryWriter w, int id, Form form)
        {
            Vector3 position = form.transform.position;
            Vector3 scale = form.transform.localScale;
            w.Write(id);
            w.Write(position.x);
            w.Write(position.y);
            w.Write(position.z);
            w.Write(ValueOf(form));
            w.Write(form.isUnknown);
            w.Write(form.isPremium);
            w.Write(form.isWet);
            w.Write(scale.x);
            w.Write(scale.y);
            w.Write(scale.z);
            w.Write(form.lifeTime);
        }

        private static void SendMoves(float now)
        {
            var moves = new List<(int id, Vector3 position, Vector3 velocity, bool isResting)>();
            foreach (KeyValuePair<int, Entry> pair in byId)
            {
                Entry entry = pair.Value;
                if (!entry.Form || now < entry.RemoteUntil || entry.Form.isFusing)
                {
                    continue;
                }
                bool isMoving = IsMoving(entry.Body);
                if (isMoving)
                {
                    moves.Add((pair.Key, entry.Body.position, entry.Body.linearVelocity, false));
                }
                else if (entry.WasMoving)
                {
                    moves.Add((pair.Key, entry.Form.transform.position, Vector3.zero, true));
                }
                entry.WasMoving = isMoving;
                if (moves.Count >= 400)
                {
                    break;
                }
            }
            if (moves.Count == 0)
            {
                return;
            }
            Session.Send(Session.MsgBubbleMoves, w =>
            {
                w.Write(moves.Count);
                foreach ((int id, Vector3 position, Vector3 velocity, bool isResting) in moves)
                {
                    w.Write(id);
                    w.Write(position.x);
                    w.Write(position.y);
                    w.Write(position.z);
                    w.Write(velocity.x);
                    w.Write(velocity.y);
                    w.Write(velocity.z);
                    w.Write(isResting);
                }
            });
        }

        // ---- Receiving ----

        public static void ApplySpawn(BinaryReader reader)
        {
            ReadBubble(reader, isNew: true);
            received++;
        }

        public static void ApplyState(BinaryReader reader)
        {
            ReadBubble(reader, isNew: false);
        }

        private static void ReadBubble(BinaryReader reader, bool isNew)
        {
            int id = reader.ReadInt32();
            var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            int value = reader.ReadInt32();
            bool isUnknown = reader.ReadBoolean();
            bool isPremium = reader.ReadBoolean();
            bool isWet = reader.ReadBoolean();
            var scale = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            float lifeTime = reader.ReadSingle();

            Form form;
            if (byId.TryGetValue(id, out Entry entry))
            {
                form = entry.Form;
                if (!form)
                {
                    return;
                }
            }
            else
            {
                if (!isNew)
                {
                    return;
                }
                ObjectPool pool = Session.Sys.Player.FormPool;
                GameObject made = pool ? pool.Rent(position, Quaternion.identity) : null;
                if (!made || !made.TryGetComponent(out form))
                {
                    return;
                }
                Register(id, form);
                // The maker's copy decides when it pops; this one only pops it by itself if that never arrives.
                form.lifeTime = lifeTime + 5f;
                form.isUnknown = false;
            }

            if (isNew || ValueOf(form) != value || form.isUnknown != isUnknown)
            {
                if (isUnknown)
                {
                    form.SetUnknownFoamByValue(value);
                }
                else
                {
                    form.isUnknown = false;
                    form.SetCoinType(value);
                }
            }
            form.isPremium = isPremium;
            if (isUnknown && (form.transform.localScale - scale).sqrMagnitude > 0.0001f)
            {
                form.transform.localScale = scale;
                if (form.TryGetComponent(out HitWater hitWater))
                {
                    hitWater.RefreshSamplesByScale();
                }
            }
            if (isWet && !form.isWet)
            {
                form.OKSqueegee();
            }
            if (form.isWet == isWet || !isWet)
            {
                form.isWet = isWet;
                ParticleSystemRenderer renderer = form.particleSystem ? form.particleSystem.GetComponent<ParticleSystemRenderer>() : null;
                if (renderer)
                {
                    renderer.material = isUnknown
                        ? (isWet ? form.unknownMat : form.unknownDefaultMat)
                        : (!isWet ? form.defaukltMat : isPremium ? form.premiumMat : form.colorMat);
                }
            }
        }

        public static void ApplyRemove(int id)
        {
            if (!byId.TryGetValue(id, out Entry entry))
            {
                return;
            }
            Unregister(id);
            if (entry.Form && entry.Form.gameObject.activeSelf)
            {
                entry.Form.GetComponent<PooledObject>().Pool.Return(entry.Form.gameObject);
            }
        }

        /// <summary>The other copy saw one of this copy's bubbles reach its drain: pay it out here, once.</summary>
        public static void ApplyCollect(int id)
        {
            if (byId.TryGetValue(id, out Entry entry) && entry.Form && entry.Form.gameObject.activeSelf)
            {
                paidForPartner++;
                entry.Form.CollectByDrainer();
            }
        }

        public static void ApplyMoves(BinaryReader reader)
        {
            int count = reader.ReadInt32();
            float now = Time.time;
            for (int i = 0; i < count; i++)
            {
                int id = reader.ReadInt32();
                var position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                var velocity = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                bool isResting = reader.ReadBoolean();
                if (!byId.TryGetValue(id, out Entry entry) || !entry.Form || !entry.Body || entry.Form.isFusing || entry.Body.isKinematic)
                {
                    continue;
                }
                bool followsRemote = now < entry.RemoteUntil;
                if (IsMoving(entry.Body) && !followsRemote)
                {
                    continue; // Something on this screen is moving it too (a fan, this player's squeegee); leave it to that.
                }
                if (isResting)
                {
                    if ((entry.Form.transform.position - position).sqrMagnitude > 0.15f * 0.15f)
                    {
                        entry.Body.position = position;
                        entry.Form.transform.position = position;
                        entry.Body.linearVelocity = Vector3.zero;
                    }
                    entry.RemoteUntil = 0f;
                    continue;
                }
                entry.Body.position = position;
                entry.Form.transform.position = position;
                entry.Body.WakeUp();
                entry.Body.linearVelocity = velocity;
                entry.RemoteUntil = now + 0.4f;
                entry.WasMoving = false;
            }
        }

        // ---- The full state, for a copy that just arrived in the workshop ----

        public static void WriteAll(BinaryWriter w)
        {
            var live = new List<KeyValuePair<int, Entry>>();
            foreach (KeyValuePair<int, Entry> pair in byId)
            {
                if (pair.Value.Form && pair.Value.Form.gameObject.activeInHierarchy)
                {
                    live.Add(pair);
                }
            }
            w.Write(live.Count);
            foreach (KeyValuePair<int, Entry> pair in live)
            {
                WriteBubble(w, pair.Key, pair.Value.Form);
            }
        }

        public static void ReadAll(BinaryReader reader)
        {
            foreach (int id in new List<int>(byId.Keys))
            {
                ApplyRemove(id);
            }
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                ReadBubble(reader, isNew: true);
            }
        }

        // ---- Test aid ----

        /// <summary>Player 1 makes bubbles the way a stroke does and wets some; player 2 sends some of them down its drain.</summary>
        public static void BotStep(int step)
        {
            global::Player player = Session.Sys.Player;
            if (Plugin.Config.IsHost)
            {
                Vector3 spot = player.transform.position + player.transform.forward * 3f + Vector3.up * 0.5f
                    + new Vector3(UnityEngine.Random.Range(-1f, 1f), 0f, UnityEngine.Random.Range(-1f, 1f));
                Form form = player.FormPool.Rent(spot, Quaternion.identity).GetComponent<Form>();
                form.isUnknown = false;
                form.SetCoinType(step % 3 == 0 ? 10 : 1);
                if (step % 2 == 0)
                {
                    form.OKSqueegee();
                }
                return;
            }
            if (step % 4 == 0)
            {
                foreach (KeyValuePair<int, Entry> pair in byId)
                {
                    if (!IsMine(pair.Key) && pair.Value.Form && pair.Value.Form.isWet)
                    {
                        Plugin.Log($"Test aid: bubble {pair.Key} goes down this copy's drain.");
                        pair.Value.Form.CollectByDrainer();
                        break;
                    }
                }
            }
        }
    }
}
