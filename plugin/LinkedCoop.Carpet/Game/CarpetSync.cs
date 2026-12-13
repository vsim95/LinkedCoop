using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using CarpetData = CarpetCleanPainter.CarpetData;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Shares the carpets: which ones are laid out, every cleaning stroke on them (the players' and the robots'),
    /// when one is finished and when it is rolled up.
    /// </summary>
    public static class CarpetSync
    {
        private class Entry
        {
            public Carpet Carpet;
            public Transform Transform;
            public int PrefabIndex;
        }

        private static readonly Dictionary<int, Entry> byId = new Dictionary<int, Entry>();
        private static readonly Dictionary<Transform, int> ids = new Dictionary<Transform, int>();
        private static int nextLocalId;
        private static int incomingId;
        private static int incomingPrefabIndex;
        private static int bandsSent;
        private static int bandsReceived;
        private static int botSteps;

        private static readonly FieldInfo currentField = AccessTools.Field(typeof(CarpetCleanPainter), "current");
        private static readonly FieldInfo rectKernelField = AccessTools.Field(typeof(CarpetCleanPainter), "rectKernel");
        private static readonly FieldInfo roundKernelField = AccessTools.Field(typeof(CarpetCleanPainter), "roundKernel");
        private static readonly FieldInfo removingField = AccessTools.Field(typeof(CarpetCleanPainter), "removingCarpets");
        private static readonly FieldInfo initializedField = AccessTools.Field(typeof(Carpet), "initialized");
        private static readonly MethodInfo forwardMethod = AccessTools.Method(typeof(CarpetCleanPainter), "GetBrushForwardOnCarpetPlane");
        private static readonly MethodInfo completeRoutineMethod = AccessTools.Method(typeof(CarpetCleanPainter), "CleanCompleteRoutine");
        private static readonly MethodInfo showCleanObjectMethod = AccessTools.Method(typeof(CarpetCleanPainter), "ShowCleanCarpetObject", new[] { typeof(CarpetData) });
        private static readonly MethodInfo applySizeMethod = AccessTools.Method(typeof(CarpetManager), "ApplyCarpetSize");

        private static readonly int ResultID = Shader.PropertyToID("Result");
        private static readonly int SourceID = Shader.PropertyToID("Source");
        private static readonly int HitUvID = Shader.PropertyToID("_HitUV");
        private static readonly int BrushForwardID = Shader.PropertyToID("_BrushForward");
        private static readonly int BrushSizeID = Shader.PropertyToID("_BrushSize");
        private static readonly int StrengthID = Shader.PropertyToID("_Strength");
        private static readonly int AspectID = Shader.PropertyToID("_Aspect");
        private static readonly int WidthID = Shader.PropertyToID("_Width");
        private static readonly int HeightID = Shader.PropertyToID("_Height");
        private static readonly int FeatherID = Shader.PropertyToID("_Feather");
        private static readonly int BandIndexID = Shader.PropertyToID("_BandIndex");
        private static readonly int BandCountID = Shader.PropertyToID("_BandCount");
        private static readonly int PerfectCleanThresholdID = Shader.PropertyToID("_PerfectCleanThreshold");

        private static CarpetCleanPainter Painter => Session.Sys.CarpetCleanPainter;
        private static CarpetManager Manager => Session.Sys.PCShop.CarpetManager;

        public static void Reset()
        {
            byId.Clear();
            ids.Clear();
        }

        public static string GetSummary()
        {
            string text = $"{byId.Count} carpet(s)";
            foreach (KeyValuePair<int, Entry> pair in byId)
            {
                if (pair.Value.Carpet)
                {
                    text += $" [{pair.Key}: {pair.Value.Carpet.GetCleanPercent():0.0}% clean{(pair.Value.Carpet.alreadyGotCP ? ", finished" : string.Empty)}]";
                }
            }
            return text + $", strokes sent {bandsSent / 10} / received {bandsReceived / 10}";
        }

        public static bool HasWarmUpCarpet()
        {
            foreach (CarpetData data in Painter.carpets)
            {
                if (data != null && data.spawnPointIndex < 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static CarpetData FindData(Transform carpet)
        {
            foreach (CarpetData data in Painter.carpets)
            {
                if (data != null && data.carpet == carpet)
                {
                    return data;
                }
            }
            return null;
        }

        private static GameObject[] GetPrefabs(bool isRound, bool isUnknown)
        {
            CarpetManager manager = Manager;
            if (isUnknown)
            {
                return isRound ? manager.unknownRoundCarpetPrefabs : manager.unknownSquareCarpetPrefabs;
            }
            return isRound ? manager.roundCarpetPrefabs : manager.squareCarpetPrefabs;
        }

        private static int FindPrefabIndex(Carpet carpet)
        {
            string name = carpet.gameObject.name.Replace("(Clone)", string.Empty).Trim();
            GameObject[] prefabs = GetPrefabs(carpet.isRoundCarpet, carpet.isUnknown);
            for (int i = 0; prefabs != null && i < prefabs.Length; i++)
            {
                if (prefabs[i] && prefabs[i].name == name)
                {
                    return i;
                }
            }
            return -1;
        }

        private static void Register(int id, Carpet carpet, int prefabIndex)
        {
            byId[id] = new Entry { Carpet = carpet, Transform = carpet.transform, PrefabIndex = prefabIndex };
            ids[carpet.transform] = id;
        }

        private static void Unregister(int id)
        {
            if (byId.TryGetValue(id, out Entry entry))
            {
                byId.Remove(id);
                ids.Remove(entry.Transform);
            }
        }

        // ---- A carpet is laid out ----

        [HarmonyPatch(typeof(Carpet), nameof(Carpet.InitCarpet))]
        private static class InitCarpetPatch
        {
            private static void Prefix(Carpet __instance, out bool __state)
            {
                __state = !(bool)initializedField.GetValue(__instance);
            }

            private static void Postfix(Carpet __instance, bool __state)
            {
                if (!__state || __instance.spawnPointIndex < 0 || Plugin.Config == null || !Plugin.Config.Enabled)
                {
                    return; // Already set up, or the game's own warm-up carpet.
                }
                try
                {
                    if (Session.IsApplyingRemote)
                    {
                        Register(incomingId, __instance, incomingPrefabIndex);
                        return;
                    }
                    int id = Plugin.Config.Player * 1_000_000 + ++nextLocalId;
                    int prefabIndex = FindPrefabIndex(__instance);
                    Register(id, __instance, prefabIndex);
                    if (prefabIndex < 0)
                    {
                        Plugin.Log($"Carpet '{__instance.gameObject.name}' is not in the shop's lists, so the other player won't see it.");
                        return;
                    }
                    if (Session.CanSend)
                    {
                        Session.Send(Session.MsgSpawn, w => WriteCarpet(w, id, byId[id], withMask: false));
                        Plugin.Log($"Laid out carpet {id} and told the other copy.");
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogProblem("carpet laid out", ex);
                }
            }
        }

        private static void WriteCarpet(BinaryWriter w, int id, Entry entry, bool withMask)
        {
            Carpet carpet = entry.Carpet;
            w.Write(id);
            w.Write(carpet.isRoundCarpet);
            w.Write(carpet.isUnknown);
            w.Write(entry.PrefabIndex);
            w.Write(carpet.mySize);
            w.Write(carpet.spawnPointIndex);
            w.Write(carpet.alreadyGotCP);
            byte[] mask = null;
            int width = 0;
            int height = 0;
            if (withMask)
            {
                CarpetData data = FindData(entry.Transform);
                if (data != null && data.cleanMaskRT)
                {
                    mask = ReadMask(data.cleanMaskRT, out width, out height);
                }
            }
            w.Write(width);
            w.Write(height);
            w.Write(mask?.Length ?? 0);
            if (mask != null)
            {
                w.Write(mask);
            }
        }

        public static void ApplySpawn(BinaryReader reader)
        {
            ReadCarpet(reader);
        }

        private static void ReadCarpet(BinaryReader reader)
        {
            int id = reader.ReadInt32();
            bool isRound = reader.ReadBoolean();
            bool isUnknown = reader.ReadBoolean();
            int prefabIndex = reader.ReadInt32();
            int size = reader.ReadInt32();
            int spawnIndex = reader.ReadInt32();
            bool isComplete = reader.ReadBoolean();
            int width = reader.ReadInt32();
            int height = reader.ReadInt32();
            int maskLength = reader.ReadInt32();
            byte[] mask = maskLength > 0 ? reader.ReadBytes(maskLength) : null;

            if (byId.ContainsKey(id))
            {
                return;
            }
            CarpetCleanPainter painter = Painter;
            CarpetManager manager = Manager;
            GameObject[] prefabs = GetPrefabs(isRound, isUnknown);
            if (prefabs == null || prefabIndex < 0 || prefabIndex >= prefabs.Length || !prefabs[prefabIndex])
            {
                Plugin.Log($"The other copy laid out a carpet this copy doesn't have (index {prefabIndex}); skipped.");
                return;
            }
            int point = FindFreePoint(painter, manager, spawnIndex);
            if (point < 0 || painter.GetFreeCarpetRT() == null)
            {
                Plugin.Log($"No room here for the other player's carpet {id}; skipped.");
                return;
            }

            // This copy may not have bought the second carpet spot yet; the partner's carpet is shown anyway.
            bool couldPlaceTwo = painter.canPlaceTwoCarpets;
            painter.canPlaceTwoCarpets = true;
            Carpet carpet;
            try
            {
                incomingId = id;
                incomingPrefabIndex = prefabIndex;
                Transform at = manager.spawnPoints[point];
                carpet = UnityEngine.Object.Instantiate(prefabs[prefabIndex], at.position, at.rotation).GetComponent<Carpet>();
                carpet.InitCarpet(size, point, isRound, isUnknown);
                applySizeMethod.Invoke(manager, new object[] { carpet, size, isRound });
            }
            finally
            {
                painter.canPlaceTwoCarpets = couldPlaceTwo;
            }
            painter.HideCleanCarpetObject(point);
            Session.Sys.WaterZoneUpdate();

            CarpetData data = FindData(carpet.transform);
            if (data != null && mask != null)
            {
                WriteMask(data, mask, width, height);
            }
            if (isComplete)
            {
                carpet.alreadyGotCP = true;
                carpet.canRemove = true;
            }
            Plugin.Log($"The other player's carpet {id} is laid out here (spot {point}).");
        }

        private static int FindFreePoint(CarpetCleanPainter painter, CarpetManager manager, int preferred)
        {
            int count = manager.spawnPoints?.Length ?? 0;
            bool[] taken = new bool[count];
            foreach (CarpetData data in painter.carpets)
            {
                if (data != null && data.spawnPointIndex >= 0 && data.spawnPointIndex < count)
                {
                    taken[data.spawnPointIndex] = true;
                }
            }
            if (preferred >= 0 && preferred < count && !taken[preferred])
            {
                return preferred;
            }
            for (int i = 0; i < count; i++)
            {
                if (!taken[i])
                {
                    return i;
                }
            }
            return -1;
        }

        // ---- Cleaning strokes ----

        /// <summary>Every stroke, whoever makes it, is painted onto the carpet as a series of bands; each band is passed along.</summary>
        [HarmonyPatch(typeof(CarpetCleanPainter), "PaintBand", new[] { typeof(Vector2), typeof(int), typeof(bool), typeof(Transform) })]
        private static class PaintBandPatch
        {
            private static void Prefix(CarpetCleanPainter __instance, Vector2 uvPoint, int bandIndex, bool ignoreFeather, Transform forwardSource)
            {
                if (!Session.CanSend || !__instance.enabled)
                {
                    return;
                }
                try
                {
                    var data = (CarpetData)currentField.GetValue(__instance);
                    if (data == null || !data.carpet || !ids.TryGetValue(data.carpet, out int id))
                    {
                        return;
                    }
                    var forward = (Vector2)forwardMethod.Invoke(__instance, new object[] { forwardSource });
                    int shape = __instance.brushShapeNum;
                    float width = __instance.brushWidth;
                    float length = __instance.brushLength;
                    float strength = __instance.strength;
                    float feather = ignoreFeather ? 0f : shape == 0 ? __instance.feather : __instance.feather * __instance.circleFeather;
                    bandsSent++;
                    Session.Send(Session.MsgBand, w =>
                    {
                        w.Write(id);
                        w.Write(uvPoint.x);
                        w.Write(uvPoint.y);
                        w.Write((byte)bandIndex);
                        w.Write((byte)shape);
                        w.Write(width);
                        w.Write(length);
                        w.Write(strength);
                        w.Write(forward.x);
                        w.Write(forward.y);
                        w.Write(feather);
                    });
                }
                catch (Exception ex)
                {
                    Plugin.LogProblem("stroke sent", ex);
                }
            }
        }

        public static void ApplyBand(BinaryReader reader)
        {
            int id = reader.ReadInt32();
            var uv = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            int bandIndex = reader.ReadByte();
            int shape = reader.ReadByte();
            float width = reader.ReadSingle();
            float length = reader.ReadSingle();
            float strength = reader.ReadSingle();
            var forward = new Vector2(reader.ReadSingle(), reader.ReadSingle());
            float feather = reader.ReadSingle();

            CarpetCleanPainter painter = Painter;
            if (!painter.enabled || !byId.TryGetValue(id, out Entry entry) || !entry.Transform)
            {
                return;
            }
            CarpetData data = FindData(entry.Transform);
            if (data == null || !data.cleanMaskRT || !data.tempRT)
            {
                return;
            }
            // The same steps the game takes for one band, with the other player's brush instead of this player's.
            ComputeShader shader = shape == 0 ? painter.paintMaskCS : painter.roundMaskCS;
            int kernel = (int)(shape == 0 ? rectKernelField : roundKernelField).GetValue(painter);
            float aspect = Mathf.Abs(data.localBounds.size.y) < 1E-06f ? 1f : data.localBounds.size.x / data.localBounds.size.y;
            Graphics.Blit(data.cleanMaskRT, data.tempRT);
            shader.SetTexture(kernel, ResultID, data.cleanMaskRT);
            shader.SetTexture(kernel, SourceID, data.tempRT);
            shader.SetVector(HitUvID, new Vector4(uv.x, uv.y, 0f, 0f));
            shader.SetVector(BrushForwardID, new Vector4(forward.x, forward.y, 0f, 0f));
            shader.SetVector(BrushSizeID, new Vector4(width, length, 0f, 0f));
            shader.SetFloat(StrengthID, strength);
            shader.SetFloat(AspectID, aspect);
            shader.SetFloat(FeatherID, feather);
            shader.SetInt(BandIndexID, bandIndex);
            shader.SetInt(BandCountID, painter.bandCount);
            shader.SetInt(WidthID, data.cleanMaskRT.width);
            shader.SetInt(HeightID, data.cleanMaskRT.height);
            shader.SetFloat(PerfectCleanThresholdID, painter.perfectCleanThreshold);
            shader.Dispatch(kernel, Mathf.CeilToInt(data.cleanMaskRT.width / 8f), Mathf.CeilToInt(data.cleanMaskRT.height / 8f), 1);
            data.cpuCopyDirty = true;
            bandsReceived++;
        }

        // ---- A carpet is finished ----

        [HarmonyPatch(typeof(Carpet), nameof(Carpet.GiveCleanCompleteCP))]
        private static class CompletePatch
        {
            private static void Prefix(Carpet __instance)
            {
                if (__instance.alreadyGotCP || Session.IsApplyingRemote || !Session.CanSend)
                {
                    return;
                }
                if (ids.TryGetValue(__instance.transform, out int id))
                {
                    Session.Send(Session.MsgComplete, w => w.Write(id));
                    Plugin.Log($"Carpet {id} is clean; told the other copy.");
                }
            }
        }

        public static void ApplyComplete(int id)
        {
            if (!byId.TryGetValue(id, out Entry entry) || !entry.Carpet)
            {
                return;
            }
            Carpet carpet = entry.Carpet;
            if (carpet.alreadyGotCP || carpet.canRemove || carpet.isCleanCompleteEffectPlaying)
            {
                return;
            }
            CarpetCleanPainter painter = Painter;
            CarpetData data = FindData(entry.Transform);
            if (data == null)
            {
                return;
            }
            // Both players get the reward points for a finished carpet, each with their own bonuses.
            carpet.GiveCleanCompleteCP();
            carpet.isCleanCompleteEffectPlaying = true;
            ((HashSet<Transform>)removingField.GetValue(painter)).Add(entry.Transform);
            painter.StartCoroutine((IEnumerator)completeRoutineMethod.Invoke(painter, new object[] { data }));
            Plugin.Log($"Carpet {id} was finished by the other player.");
        }

        // ---- A carpet is rolled up ----

        [HarmonyPatch(typeof(CarpetCleanPainter), nameof(CarpetCleanPainter.RemoveCarpet))]
        private static class RemovePatch
        {
            private static void Prefix(Transform carpetTransform)
            {
                if (!carpetTransform || !ids.TryGetValue(carpetTransform, out int id))
                {
                    return;
                }
                Unregister(id);
                if (!Session.IsApplyingRemote && Session.CanSend)
                {
                    Session.Send(Session.MsgRemove, w => w.Write(id));
                }
            }
        }

        [HarmonyPatch(typeof(CarpetCleanPainter), nameof(CarpetCleanPainter.DestroyAllCarpets))]
        private static class DestroyAllPatch
        {
            private static void Prefix()
            {
                foreach (int id in new List<int>(byId.Keys))
                {
                    Unregister(id);
                    if (!Session.IsApplyingRemote && Session.CanSend)
                    {
                        Session.Send(Session.MsgRemove, w => w.Write(id));
                    }
                }
            }
        }

        public static void ApplyRemove(int id, bool animate)
        {
            if (!byId.TryGetValue(id, out Entry entry))
            {
                return;
            }
            CarpetCleanPainter painter = Painter;
            if (!entry.Transform)
            {
                Unregister(id);
                return;
            }
            if (animate)
            {
                try
                {
                    CarpetData data = FindData(entry.Transform);
                    if (data != null)
                    {
                        showCleanObjectMethod.Invoke(painter, new object[] { data });
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogProblem("roll-up animation", ex);
                }
            }
            painter.RemoveCarpet(entry.Transform);
            Unregister(id);
        }

        // ---- The full state, for a copy that just arrived in the workshop ----

        public static void WriteAll(BinaryWriter w)
        {
            var live = new List<KeyValuePair<int, Entry>>();
            foreach (KeyValuePair<int, Entry> pair in byId)
            {
                if (pair.Value.Carpet && pair.Value.PrefabIndex >= 0)
                {
                    live.Add(pair);
                }
            }
            w.Write(live.Count);
            foreach (KeyValuePair<int, Entry> pair in live)
            {
                WriteCarpet(w, pair.Key, pair.Value, withMask: true);
            }
        }

        public static void ReadAll(BinaryReader reader)
        {
            foreach (int id in new List<int>(byId.Keys))
            {
                ApplyRemove(id, animate: false);
            }
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                ReadCarpet(reader);
            }
        }

        private static byte[] ReadMask(RenderTexture mask, out int width, out int height)
        {
            width = mask.width;
            height = mask.height;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: true);
            RenderTexture active = RenderTexture.active;
            RenderTexture.active = mask;
            texture.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
            texture.Apply(updateMipmaps: false);
            RenderTexture.active = active;
            Color32[] pixels = texture.GetPixels32();
            UnityEngine.Object.Destroy(texture);
            byte[] clean = new byte[pixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                clean[i] = pixels[i].r;
            }
            using var packed = new MemoryStream();
            using (var deflate = new DeflateStream(packed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            {
                deflate.Write(clean, 0, clean.Length);
            }
            return packed.ToArray();
        }

        private static void WriteMask(CarpetData data, byte[] packed, int width, int height)
        {
            if (width != data.cleanMaskRT.width || height != data.cleanMaskRT.height)
            {
                return;
            }
            byte[] clean = new byte[width * height];
            using (var deflate = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress))
            {
                int offset = 0;
                int read;
                while (offset < clean.Length && (read = deflate.Read(clean, offset, clean.Length - offset)) > 0)
                {
                    offset += read;
                }
            }
            var pixels = new Color32[clean.Length];
            for (int i = 0; i < clean.Length; i++)
            {
                pixels[i] = new Color32(clean[i], clean[i], clean[i], 255);
            }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: false, linear: true);
            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: false);
            Graphics.Blit(texture, data.cleanMaskRT);
            UnityEngine.Object.Destroy(texture);
            data.cpuCopyDirty = true;
        }

        // ---- Test aid ----

        /// <summary>Lays out a carpet when there is none, otherwise makes one stroke somewhere on it and earns a coin.</summary>
        public static void BotStep()
        {
            CarpetCleanPainter painter = Painter;
            if (painter.carpets.Count == 0)
            {
                if (Plugin.Config.IsHost)
                {
                    Manager.SpawnRandomCarpet(0, isRound: false, isUnknown: false);
                }
                return;
            }
            botSteps++;
            if (Plugin.Config.IsHost && botSteps == 24 && painter.carpets.Count > 1)
            {
                Plugin.Log("Test aid: marking the second carpet as finished.");
                painter.carpets[1].carpet.GetComponent<Carpet>().GiveCleanCompleteCP();
                return;
            }
            if (Plugin.Config.IsHost && botSteps == 34 && painter.carpets.Count > 1)
            {
                Plugin.Log("Test aid: rolling up the second carpet.");
                painter.RemoveCarpet(painter.carpets[1].carpet);
                return;
            }
            CarpetData data = painter.carpets[0];
            if (data == null || !data.carpet || !painter.SetCurrentCarpet(data.carpet))
            {
                return;
            }
            float side = Plugin.Config.IsHost ? 0.25f : 0.75f;
            painter.Paint(new Vector2(side + UnityEngine.Random.Range(-0.2f, 0.2f), UnityEngine.Random.Range(0.1f, 0.9f)), allowlink: false);
            Session.Sys.GetMoney(Plugin.Config.IsHost ? 3 : 5);
        }
    }
}
