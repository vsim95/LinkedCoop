using System.Collections.Generic;
using BambooRonin;
using BambooRonin.Bamboo;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Test aid (--coop-bot): this copy cuts a nearby stalk twice a second and earns a coin now and then,
    /// so the link can be checked without a second person at the controls.
    /// </summary>
    public static class Bot
    {
        private static readonly List<StalkHandle> Nearby = new List<StalkHandle>();
        private static float nextCutTime;
        private static int cuts;

        public static void Update(GameContext context)
        {
            if (Time.unscaledTime < nextCutTime || !context.Player || !context.BambooFieldManager)
            {
                return;
            }
            nextCutTime = Time.unscaledTime + 0.5f;
            BambooFieldManager fieldManager = context.BambooFieldManager;
            Vector3 center = context.Player.transform.position;
            fieldManager.QueryCircle(center, 12f, Nearby);
            if (Nearby.Count == 0)
            {
                return;
            }
            StalkHandle handle = Nearby[0];
            Vector3 position = fieldManager.Field.GetStalk(handle).Position;
            if (fieldManager.TryCutStalk(handle, new Plane(Vector3.up, position + Vector3.up * 0.6f)))
            {
                cuts++;
                if (cuts % 4 == 0)
                {
                    context.ProgressionManager.AddCurrency(1);
                }
            }
        }
    }
}
