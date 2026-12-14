using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Weeds and trash. Each has an id that is the same in both copies and a health that only goes down,
    /// so each copy sends the health of what it worked on and the other keeps the lower of the two.
    /// </summary>
    public static class WorldSync
    {
        private const float SendInterval = 0.1f;

        private static readonly AccessTools.FieldRef<CuttableGrass, float> GrassHp = AccessTools.FieldRefAccess<CuttableGrass, float>("hp");
        private static readonly AccessTools.FieldRef<CuttableGrass, bool> GrassDone = AccessTools.FieldRefAccess<CuttableGrass, bool>("isCompleted");
        private static readonly AccessTools.FieldRef<CuttableGrass, GameObject> GrassTall = AccessTools.FieldRefAccess<CuttableGrass, GameObject>("grassTall");
        private static readonly AccessTools.FieldRef<CuttableGrass, Collider> GrassCollider = AccessTools.FieldRefAccess<CuttableGrass, Collider>("grassCollider");
        private static readonly AccessTools.FieldRef<CuttableGrass, string> GrassBurst = AccessTools.FieldRefAccess<CuttableGrass, string>("grassExplosionParticle");

        private static readonly AccessTools.FieldRef<VacuumableTrash, float> TrashHp = AccessTools.FieldRefAccess<VacuumableTrash, float>("hp");
        private static readonly AccessTools.FieldRef<VacuumableTrash, bool> TrashDone = AccessTools.FieldRefAccess<VacuumableTrash, bool>("isCompleted");
        private static readonly AccessTools.FieldRef<VacuumableTrash, bool> TrashLoaded = AccessTools.FieldRefAccess<VacuumableTrash, bool>("isLoaded");
        private static readonly AccessTools.FieldRef<VacuumableTrash, bool> TrashLeaving = AccessTools.FieldRefAccess<VacuumableTrash, bool>("beingSucked");
        private static readonly AccessTools.FieldRef<VacuumableTrash, BoxCollider> TrashCollider = AccessTools.FieldRefAccess<VacuumableTrash, BoxCollider>("boxCollider");
        private static readonly AccessTools.FieldRef<VacuumableTrash, VacuumableTrashSaveData> TrashSave = AccessTools.FieldRefAccess<VacuumableTrash, VacuumableTrashSaveData>("saveData");

        private static readonly Dictionary<string, CuttableGrass> grass = new Dictionary<string, CuttableGrass>();
        private static readonly Dictionary<string, VacuumableTrash> trash = new Dictionary<string, VacuumableTrash>();
        private static readonly HashSet<CuttableGrass> changedGrass = new HashSet<CuttableGrass>();
        private static readonly HashSet<VacuumableTrash> changedTrash = new HashSet<VacuumableTrash>();
        private static float nextSendAt;

        public static void Reset()
        {
            grass.Clear();
            trash.Clear();
            changedGrass.Clear();
            changedTrash.Clear();
        }

        /// <summary>Called once the level has loaded: finds everything that can be cut or vacuumed.</summary>
        public static void Build()
        {
            Reset();
            foreach (CuttableGrass item in UnityEngine.Object.FindObjectsByType<CuttableGrass>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!string.IsNullOrEmpty(item.UniqueID))
                {
                    grass[item.UniqueID] = item;
                }
            }
            foreach (VacuumableTrash item in UnityEngine.Object.FindObjectsByType<VacuumableTrash>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!string.IsNullOrEmpty(item.UniqueID))
                {
                    trash[item.UniqueID] = item;
                }
            }
        }

        public static string GetSummary()
        {
            int cut = 0;
            foreach (CuttableGrass item in grass.Values)
            {
                if (item && GrassDone(item))
                {
                    cut++;
                }
            }
            int gone = 0;
            foreach (VacuumableTrash item in trash.Values)
            {
                if (item && TrashIsGone(item))
                {
                    gone++;
                }
            }
            return $"weeds {cut}/{grass.Count}, trash {gone}/{trash.Count}";
        }

        public static void Update()
        {
            if (Time.unscaledTime < nextSendAt || (changedGrass.Count == 0 && changedTrash.Count == 0))
            {
                return;
            }
            nextSendAt = Time.unscaledTime + SendInterval;
            foreach (CuttableGrass item in changedGrass)
            {
                if (item)
                {
                    string id = item.UniqueID;
                    float hp = GrassDone(item) ? 0f : GrassHp(item);
                    Session.Send(Session.MsgGrass, w =>
                    {
                        w.Write(id);
                        w.Write(hp);
                    });
                }
            }
            changedGrass.Clear();
            foreach (VacuumableTrash item in changedTrash)
            {
                if (item)
                {
                    string id = item.UniqueID;
                    float hp = TrashIsGone(item) ? 0f : TrashHp(item);
                    Session.Send(Session.MsgTrash, w =>
                    {
                        w.Write(id);
                        w.Write(hp);
                    });
                }
            }
            changedTrash.Clear();
        }

        private static bool TrashIsGone(VacuumableTrash item) => TrashDone(item) || TrashLeaving(item);

        public static void ApplyGrass(string id, float hp)
        {
            if (!grass.TryGetValue(id, out CuttableGrass item) || !item || GrassDone(item))
            {
                return;
            }
            if (hp > 0f)
            {
                if (hp < GrassHp(item))
                {
                    GrassHp(item) = hp;
                }
                return;
            }
            // The same end state the game's own cutting reaches, without counting it towards this player's statistics.
            GrassHp(item) = 0f;
            GrassDone(item) = true;
            GameObject tall = GrassTall(item);
            if (tall)
            {
                tall.SetActive(false);
            }
            Collider collider = GrassCollider(item);
            if (collider)
            {
                collider.enabled = false;
            }
            try
            {
                if (ParticleManager.instance)
                {
                    ParticleManager.instance.PlayParticle(GrassBurst(item), item.transform.position);
                }
            }
            catch (Exception ex)
            {
                Plugin.LogProblem("weed burst", ex);
            }
        }

        public static void ApplyTrash(string id, float hp)
        {
            if (!trash.TryGetValue(id, out VacuumableTrash item) || !item || TrashIsGone(item))
            {
                return;
            }
            if (hp > 0f)
            {
                if (hp < TrashHp(item))
                {
                    TrashHp(item) = hp;
                }
                return;
            }
            TrashHp(item) = 0f;
            TrashDone(item) = true;
            BoxCollider collider = TrashCollider(item);
            if (collider)
            {
                collider.enabled = false;
            }
            VacuumableTrashSaveData save = TrashSave(item);
            if (save != null && TrashLoaded(item))
            {
                save.IsCompleted = true;
                item.Save();
            }
            item.gameObject.SetActive(false);
        }

        /// <summary>Everything that is no longer untouched, for a player who just arrived in the level.</summary>
        public static void WriteAll(BinaryWriter writer)
        {
            var grassRows = new List<KeyValuePair<string, float>>();
            foreach (KeyValuePair<string, CuttableGrass> pair in grass)
            {
                CuttableGrass item = pair.Value;
                if (!item)
                {
                    continue;
                }
                if (GrassDone(item))
                {
                    grassRows.Add(new KeyValuePair<string, float>(pair.Key, 0f));
                }
                else if (GrassHp(item) < item.MaxHP)
                {
                    grassRows.Add(new KeyValuePair<string, float>(pair.Key, GrassHp(item)));
                }
            }
            var trashRows = new List<KeyValuePair<string, float>>();
            foreach (KeyValuePair<string, VacuumableTrash> pair in trash)
            {
                VacuumableTrash item = pair.Value;
                if (!item)
                {
                    continue;
                }
                if (TrashIsGone(item))
                {
                    trashRows.Add(new KeyValuePair<string, float>(pair.Key, 0f));
                }
                else if (TrashHp(item) > 0f && TrashHp(item) < item.MaxHP)
                {
                    trashRows.Add(new KeyValuePair<string, float>(pair.Key, TrashHp(item)));
                }
            }
            writer.Write(grassRows.Count);
            foreach (KeyValuePair<string, float> row in grassRows)
            {
                writer.Write(row.Key);
                writer.Write(row.Value);
            }
            writer.Write(trashRows.Count);
            foreach (KeyValuePair<string, float> row in trashRows)
            {
                writer.Write(row.Key);
                writer.Write(row.Value);
            }
        }

        public static void ReadAll(BinaryReader reader)
        {
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                ApplyGrass(reader.ReadString(), reader.ReadSingle());
            }
            count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                ApplyTrash(reader.ReadString(), reader.ReadSingle());
            }
        }

        [HarmonyPatch(typeof(CuttableGrass), nameof(CuttableGrass.Cut))]
        private static class CutPatch
        {
            private static void Postfix(CuttableGrass __instance)
            {
                if (Session.IsLevelLinked)
                {
                    changedGrass.Add(__instance);
                }
            }
        }

        [HarmonyPatch(typeof(VacuumableTrash), nameof(VacuumableTrash.Suck))]
        private static class SuckPatch
        {
            private static void Postfix(VacuumableTrash __instance)
            {
                if (Session.IsLevelLinked)
                {
                    changedTrash.Add(__instance);
                }
            }
        }
    }
}
