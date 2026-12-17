using System;
using System.IO;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>A coloured dot where the other player's pointer is on the table.</summary>
    public static class PartnerCursor
    {
        private const float SendInterval = 1f / 20f;

        private static GameObject root;
        private static bool hasPosition;
        private static int onTicket;
        private static Vector2 target;
        private static float nextSendAt;

        /// <summary>Test aid: where the bot's coin is.</summary>
        internal static Vector2? BotPosition;

        public static Vector3 Position => root ? root.transform.position : Vector3.zero;

        public static void Reset()
        {
            root = null;
            hasPosition = false;
        }

        public static void Hide()
        {
            hasPosition = false;
            if (root)
            {
                root.SetActive(false);
            }
        }

        public static void Update()
        {
            Player me = Session.Me;
            if (Time.unscaledTime >= nextSendAt)
            {
                nextSendAt = Time.unscaledTime + SendInterval;
                Vector2 world = BotPosition ?? me.MouseWorldPos;
                int number = Table.Number(me.CurrentActiveTableItem);
                Vector2 position = world;
                Session.Send(Session.MsgCursor, w => { w.Write(number); w.Write(position.x); w.Write(position.y); });
            }
            if (!hasPosition)
            {
                return;
            }
            if (!root)
            {
                Create();
            }
            if (onTicket != 0 || me.CurrentActiveTableItem != null)
            {
                // It only means something on the table, and would lie on top of an open ticket.
                root.SetActive(false);
                return;
            }
            Vector3 goal = target;
            goal.z = 0f;
            if (!root.activeSelf)
            {
                root.SetActive(true);
                root.transform.position = goal;
            }
            root.transform.position = Vector3.Lerp(root.transform.position, goal, 1f - Mathf.Exp(-20f * Time.unscaledDeltaTime));
        }

        public static void Receive(BinaryReader r)
        {
            onTicket = r.ReadInt32();
            target = new Vector2(r.ReadSingle(), r.ReadSingle());
            hasPosition = true;
        }

        private static void Create()
        {
            const int size = 64;
            Color color = Session.IsHost ? new Color(0.25f, 0.55f, 0.95f) : new Color(0.9f, 0.3f, 0.25f);
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float distance = new Vector2(x - size / 2f + 0.5f, y - size / 2f + 0.5f).magnitude / (size / 2f);
                    Color pixel = distance > 0.78f ? Color.white : color;
                    pixel.a = Mathf.Clamp01((1f - distance) * 12f) * 0.85f;
                    texture.SetPixel(x, y, pixel);
                }
            }
            texture.Apply();
            root = new GameObject("[LinkedCoop] partner cursor");
            SpriteRenderer renderer = root.AddComponent<SpriteRenderer>();
            renderer.sprite = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 200f);
            var layers = SortingLayer.layers;
            renderer.sortingLayerID = layers[layers.Length - 1].id;
            renderer.sortingOrder = short.MaxValue;
            root.transform.position = target;
        }
    }
}
