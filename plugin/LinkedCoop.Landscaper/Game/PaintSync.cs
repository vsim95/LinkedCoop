using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using HarmonyLib;
using PaintCore;
using PaintIn3D;
using UnityEngine;
using UnityEngine.Rendering;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Pressure washing and lawn mowing. The game keeps the progress of every washable surface and every lawn
    /// as a picture (a mask) that only ever gets darker where work was done. A copy that changed a mask sends a
    /// small version of it a few times a second, and the other copy keeps the darker of the two at every point.
    /// The other copy's version is then that small one, so a mask bigger than <see cref="MaxSendSize"/> loses some sharpness there.
    /// That way it does not matter which tool, nozzle or upgrade either player used.
    /// </summary>
    public static class PaintSync
    {
        private const float SendInterval = 0.3f;
        private const int MaxSendSize = 512;
        private const int MaxStartsPerFrame = 2;
        private const float RetrySeconds = 15f;

        private class Entry
        {
            public string Id;
            public byte Slot;
            public CwPaintableMeshTexture Texture;
            public PaintableSurface Surface;
            public PaintableGrass Lawn;
            public bool IsChanged;
            /// <summary>Differs from a fresh level, so a player who arrives later needs it.</summary>
            public bool IsTouched;
            public bool IsBusy;
            public bool IsMerging;
            public float LastSentAt;

            public bool IsFinished => Surface ? Surface.isPainted : Lawn && Lawn.isPainted;
        }

        private class Incoming
        {
            public string Key;
            public int Width;
            public int Height;
            public byte[] Pixels;
            public int Generation;
            public float GiveUpAt;
        }

        private static readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
        private static readonly List<Entry> entryList = new List<Entry>();
        private static readonly Dictionary<string, PaintableSurface> surfaces = new Dictionary<string, PaintableSurface>();
        private static readonly Dictionary<string, PaintableGrass> lawns = new Dictionary<string, PaintableGrass>();
        private static readonly HashSet<string> knownFinished = new HashSet<string>();
        private static readonly ConcurrentQueue<Incoming> decoded = new ConcurrentQueue<Incoming>();
        private static readonly List<Incoming> waiting = new List<Incoming>();
        private static int generation;
        private static int nextEntry;
        private static float nextFinishedCheckAt;
        private static readonly Dictionary<string, int> logCounts = new Dictionary<string, int>();
        private static int activations;
        private static int dropped;
        private static int masksSent;
        private static int masksApplied;

        private static string Key(string id, int slot) => id + ":" + slot;

        /// <summary>The first two of each kind per mask are written to the log, enough to see what flows without flooding it.</summary>
        private static bool ShouldLog(string what)
        {
            lock (logCounts)
            {
                logCounts.TryGetValue(what, out int count);
                logCounts[what] = count + 1;
                return count < 2;
            }
        }

        private static string Describe(string key)
        {
            return entries.TryGetValue(key, out Entry entry) ? (entry.Lawn ? "lawn " : "surface '" + entry.Surface.name + "' ") + key : key;
        }

        public static void Reset()
        {
            generation++;
            entries.Clear();
            entryList.Clear();
            surfaces.Clear();
            lawns.Clear();
            knownFinished.Clear();
            waiting.Clear();
            lock (logCounts)
            {
                logCounts.Clear();
            }
            nextEntry = 0;
        }

        /// <summary>Called once the level has loaded: finds every mask and listens for changes to it.</summary>
        public static void Build()
        {
            Reset();
            foreach (PaintableSurface surface in UnityEngine.Object.FindObjectsByType<PaintableSurface>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                string id = surface.UniqueID;
                if (string.IsNullOrEmpty(id) || surface.paintableSurfaceUnits == null)
                {
                    continue;
                }
                surfaces[id] = surface;
                for (int i = 0; i < surface.paintableSurfaceUnits.Count; i++)
                {
                    PaintableSurfaceUnit unit = surface.paintableSurfaceUnits[i];
                    Add(id, i * 2, unit.DirtMeshTexture, surface, null);
                    Add(id, i * 2 + 1, unit.DeepStainsMeshTexture, surface, null);
                }
            }
            foreach (PaintableGrass lawn in UnityEngine.Object.FindObjectsByType<PaintableGrass>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                string id = lawn.UniqueID;
                var units = Traverse.Create(lawn).Field("paintableGrassUnits").GetValue<List<PaintableGrassUnit>>();
                if (string.IsNullOrEmpty(id) || units == null)
                {
                    continue;
                }
                lawns[id] = lawn;
                for (int i = 0; i < units.Count; i++)
                {
                    Add(id, i, units[i].GrassMeshTexture, null, lawn);
                }
            }
            Plugin.Log($"Found {surfaces.Count} washable surface(s) and {lawns.Count} lawn(s), {entryList.Count} mask(s).");
        }

        private static void Add(string id, int slot, CwPaintableMeshTexture texture, PaintableSurface surface, PaintableGrass lawn)
        {
            if (!texture)
            {
                return;
            }
            var entry = new Entry { Id = id, Slot = (byte)slot, Texture = texture, Surface = surface, Lawn = lawn };
            entries[Key(id, slot)] = entry;
            entryList.Add(entry);
            texture.OnModified += preview =>
            {
                if (!preview)
                {
                    entry.IsChanged = true;
                    entry.IsTouched = true;
                }
            };
        }

        public static string GetSummary()
        {
            int done = 0;
            foreach (PaintableSurface surface in surfaces.Values)
            {
                if (surface && surface.isPainted)
                {
                    done++;
                }
            }
            int mown = 0;
            foreach (PaintableGrass lawn in lawns.Values)
            {
                if (lawn && lawn.isPainted)
                {
                    mown++;
                }
            }
            return $"washed {done}/{surfaces.Count}, lawns {mown}/{lawns.Count}, masks sent {masksSent} taken {masksApplied} woken {activations} dropped {dropped}";
        }

        /// <summary>Marks everything that is not as a fresh level has it, so it goes out to a player who just arrived.</summary>
        public static void SendEverything()
        {
            int count = 0;
            foreach (Entry entry in entryList)
            {
                if (!entry.IsTouched)
                {
                    object owner = entry.Surface ? (object)entry.Surface : entry.Lawn;
                    entry.IsTouched = owner != null && Traverse.Create(owner).Field("loadedMaskDataFromDisk").GetValue<bool>();
                }
                if (entry.IsTouched && !entry.IsFinished)
                {
                    entry.IsChanged = true;
                    entry.LastSentAt = 0f;
                    count++;
                }
            }
            Plugin.Log($"Sending {count} mask(s) with work already done on them.");
        }

        public static void Update(bool canSend)
        {
            ApplyDecoded();
            if (!canSend || entryList.Count == 0)
            {
                return;
            }
            float now = Time.unscaledTime;
            int started = 0;
            for (int i = 0; i < entryList.Count && started < MaxStartsPerFrame; i++)
            {
                nextEntry = (nextEntry + 1) % entryList.Count;
                Entry entry = entryList[nextEntry];
                if (!entry.IsChanged || entry.IsBusy || now - entry.LastSentAt < SendInterval)
                {
                    continue;
                }
                entry.IsChanged = false;
                if (!entry.Texture || entry.IsFinished)
                {
                    continue; // A finished surface is sent as "finished", which is all the other copy needs.
                }
                try
                {
                    if (StartSend(entry))
                    {
                        entry.LastSentAt = now;
                        started++;
                    }
                }
                catch (Exception ex)
                {
                    entry.IsBusy = false;
                    Plugin.LogProblem("mask send", ex);
                }
            }
            if (now >= nextFinishedCheckAt)
            {
                nextFinishedCheckAt = now + 0.5f;
                SendNewlyFinished();
            }
        }

        private static bool StartSend(Entry entry)
        {
            RenderTexture current = entry.Texture.Current;
            if (!current)
            {
                return false;
            }
            float scale = Mathf.Min(1f, MaxSendSize / (float)Mathf.Max(current.width, current.height));
            int width = Mathf.Max(1, Mathf.RoundToInt(current.width * scale));
            int height = Mathf.Max(1, Mathf.RoundToInt(current.height * scale));
            // Same colour handling as the mask itself, so the numbers that are read back are the numbers stored in it.
            RenderTexture small = RenderTexture.GetTemporary(width, height, 0, current.format, current.sRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
            small.filterMode = FilterMode.Bilinear;
            Graphics.Blit(current, small);
            int sentGeneration = generation;
            string id = entry.Id;
            byte slot = entry.Slot;
            entry.IsBusy = true;
            AsyncGPUReadback.Request(small, 0, TextureFormat.RGBA32, request =>
            {
                RenderTexture.ReleaseTemporary(small);
                entry.IsBusy = false;
                if (request.hasError || sentGeneration != generation)
                {
                    return;
                }
                byte[] pixels = request.GetData<byte>().ToArray();
                if (ShouldLog("out " + Key(id, slot)))
                {
                    int dark = 0;
                    for (int i = 0; i < pixels.Length; i += 4)
                    {
                        if (pixels[i] < 15)
                        {
                            dark++;
                        }
                    }
                    Plugin.Log($"Mask {Describe(Key(id, slot))} sent at {width}x{height}: {dark} of {pixels.Length / 4} point(s) done.");
                }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        byte[] packed = Pack(pixels);
                        Session.Send(Session.MsgMask, w =>
                        {
                            w.Write(id);
                            w.Write(slot);
                            w.Write(width);
                            w.Write(height);
                            w.Write(packed.Length);
                            w.Write(packed);
                        });
                        Interlocked.Increment(ref masksSent);
                    }
                    catch (Exception ex)
                    {
                        Plugin.LogProblem("mask pack", ex);
                    }
                });
            });
            return true;
        }

        /// <summary>A mask arrived. Unpacking happens off the game's thread; it is applied in <see cref="Update"/>.</summary>
        public static void Receive(BinaryReader reader)
        {
            string key = Key(reader.ReadString(), reader.ReadByte());
            int width = reader.ReadInt32();
            int height = reader.ReadInt32();
            byte[] packed = reader.ReadBytes(reader.ReadInt32());
            if (width <= 0 || height <= 0 || width > 4096 || height > 4096)
            {
                return;
            }
            int receivedGeneration = generation;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    byte[] pixels = Unpack(packed, width * height * 4);
                    decoded.Enqueue(new Incoming { Key = key, Width = width, Height = height, Pixels = pixels, Generation = receivedGeneration });
                }
                catch (Exception ex)
                {
                    Plugin.LogProblem("mask unpack", ex);
                }
            });
        }

        private static void ApplyDecoded()
        {
            float now = Time.unscaledTime;
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                Incoming item = waiting[i];
                if (item.Generation == generation && now > item.GiveUpAt)
                {
                    dropped++;
                    if (ShouldLog("dropped"))
                    {
                        Plugin.Log($"PROBLEM: mask {Describe(item.Key)} could not be put in place here and was given up on.");
                    }
                    waiting.RemoveAt(i);
                }
                else if (item.Generation != generation || TryApply(item))
                {
                    waiting.RemoveAt(i);
                }
            }
            while (decoded.TryDequeue(out Incoming item))
            {
                if (item.Generation != generation)
                {
                    continue;
                }
                if (!TryApply(item))
                {
                    // The level is still setting its masks up: try again for a while.
                    item.GiveUpAt = now + RetrySeconds;
                    waiting.Add(item);
                }
            }
        }

        /// <summary>False when the mask is not ready to take it yet.</summary>
        private static bool TryApply(Incoming item)
        {
            if (!entries.TryGetValue(item.Key, out Entry entry) || !entry.Texture)
            {
                return true; // Not something this copy has.
            }
            if (entry.IsFinished)
            {
                return true;
            }
            if (!IsLoaded(entry) || entry.IsMerging)
            {
                return false;
            }
            RenderTexture current = entry.Texture.Current;
            if (!current)
            {
                // The game only sets a surface's masks up for painting once someone sprays it. The other player did,
                // in their copy; here that has to be asked for.
                CwModel model = entry.Texture.GetComponentInParent<CwModel>();
                if (model && !model.IsActivated)
                {
                    model.Activate();
                    activations++;
                }
                current = entry.Texture.Current;
                if (!current)
                {
                    return false;
                }
            }
            try
            {
                StartMerge(entry, item, current);
            }
            catch (Exception ex)
            {
                entry.IsMerging = false;
                Plugin.LogProblem("mask apply", ex);
            }
            return true;
        }

        /// <summary>
        /// Reads this copy's own mask at the size of the one that arrived, keeps the darker of the two at every point,
        /// and puts the result back the way the game itself puts a saved mask back.
        /// </summary>
        private static void StartMerge(Entry entry, Incoming item, RenderTexture current)
        {
            RenderTexture small = RenderTexture.GetTemporary(item.Width, item.Height, 0, current.format, current.sRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
            small.filterMode = FilterMode.Bilinear;
            Graphics.Blit(current, small);
            bool isLinear = !current.sRGB;
            string size = $"{current.width}x{current.height} {current.format}{(current.sRGB ? " sRGB" : string.Empty)}";
            entry.IsMerging = true;
            AsyncGPUReadback.Request(small, 0, TextureFormat.RGBA32, request =>
            {
                RenderTexture.ReleaseTemporary(small);
                entry.IsMerging = false;
                try
                {
                    if (request.hasError || item.Generation != generation || !entry.Texture || entry.IsFinished)
                    {
                        return;
                    }
                    byte[] mine = request.GetData<byte>().ToArray();
                    byte[] theirs = item.Pixels;
                    if (mine.Length != theirs.Length)
                    {
                        return;
                    }
                    int changed = 0;
                    for (int i = 0; i < mine.Length; i++)
                    {
                        if (theirs[i] < mine[i])
                        {
                            // A few steps of difference is only the shrinking of the picture, not work done.
                            if (mine[i] - theirs[i] > 3 && (i & 3) != 3)
                            {
                                changed++;
                            }
                            mine[i] = theirs[i];
                        }
                    }
                    if (ShouldLog("in " + item.Key))
                    {
                        Plugin.Log($"Mask {Describe(item.Key)} ({size}) arrived at {item.Width}x{item.Height}: {changed} value(s) darker than here.");
                    }
                    if (changed == 0)
                    {
                        return;
                    }
                    var texture = new Texture2D(item.Width, item.Height, TextureFormat.RGBA32, mipChain: false, linear: isLinear)
                    {
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp
                    };
                    texture.LoadRawTextureData(mine);
                    texture.Apply(updateMipmaps: false);
                    entry.Texture.Clear(texture, Color.white);
                    UnityEngine.Object.Destroy(texture);
                    entry.IsTouched = true;
                    masksApplied++;
                    if (entry.Surface)
                    {
                        entry.Surface.RequestProgressCheck(true);
                    }
                    else if (entry.Lawn)
                    {
                        entry.Lawn.RequestProgressCheck(true);
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogProblem("mask merge", ex);
                }
            });
        }

        private static bool IsLoaded(Entry entry)
        {
            object owner = entry.Surface ? (object)entry.Surface : entry.Lawn;
            return owner != null && Traverse.Create(owner).Field("isLoaded").GetValue<bool>();
        }

        // ---- Finished surfaces and lawns ----

        private static void SendNewlyFinished()
        {
            foreach (KeyValuePair<string, PaintableSurface> pair in surfaces)
            {
                if (pair.Value && pair.Value.isPainted && knownFinished.Add(pair.Key))
                {
                    string id = pair.Key;
                    Session.Send(Session.MsgSurfaceDone, w => w.Write(id));
                }
            }
            foreach (KeyValuePair<string, PaintableGrass> pair in lawns)
            {
                if (pair.Value && pair.Value.isPainted && knownFinished.Add(pair.Key))
                {
                    string id = pair.Key;
                    Session.Send(Session.MsgSurfaceDone, w => w.Write(id));
                }
            }
        }

        public static void WriteFinished(BinaryWriter writer)
        {
            var ids = new List<string>();
            foreach (KeyValuePair<string, PaintableSurface> pair in surfaces)
            {
                if (pair.Value && pair.Value.isPainted)
                {
                    ids.Add(pair.Key);
                }
            }
            foreach (KeyValuePair<string, PaintableGrass> pair in lawns)
            {
                if (pair.Value && pair.Value.isPainted)
                {
                    ids.Add(pair.Key);
                }
            }
            writer.Write(ids.Count);
            foreach (string id in ids)
            {
                writer.Write(id);
                knownFinished.Add(id);
            }
        }

        public static void ReadFinished(BinaryReader reader, MonoBehaviour runner)
        {
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                ApplyFinished(reader.ReadString(), runner);
            }
        }

        public static void ApplyFinished(string id, MonoBehaviour runner)
        {
            knownFinished.Add(id);
            runner.StartCoroutine(FinishWhenLoaded(id, generation));
        }

        /// <summary>Uses the game's own "this one is done" step, without the shine and sound, once the surface has loaded.</summary>
        private static IEnumerator FinishWhenLoaded(string id, int startedGeneration)
        {
            float giveUpAt = Time.unscaledTime + RetrySeconds;
            while (startedGeneration == generation && Time.unscaledTime < giveUpAt)
            {
                object owner = null;
                if (surfaces.TryGetValue(id, out PaintableSurface surface) && surface)
                {
                    owner = surface;
                }
                else if (lawns.TryGetValue(id, out PaintableGrass lawn) && lawn)
                {
                    owner = lawn;
                }
                if (owner == null)
                {
                    yield break;
                }
                Traverse access = Traverse.Create(owner);
                if (access.Field("isPainted").GetValue<bool>())
                {
                    yield break;
                }
                if (access.Field("isLoaded").GetValue<bool>() && access.Field("overrideMasksLoaded").GetValue<bool>())
                {
                    try
                    {
                        object masks = access.Field("validPaintableMeshTextures").GetValue();
                        string method = owner is PaintableSurface ? "CompletePaintingSurface" : "CompleteGrassSurface";
                        AccessTools.Method(owner.GetType(), method).Invoke(owner, new[] { masks, false });
                    }
                    catch (Exception ex)
                    {
                        Plugin.LogProblem("finish surface", ex);
                    }
                    yield break;
                }
                yield return null;
            }
        }

        // ---- Packing: runs of equal pixels, which is most of a mask ----

        private static byte[] Pack(byte[] pixels)
        {
            using var stream = new MemoryStream(pixels.Length / 8 + 16);
            using var writer = new BinaryWriter(stream);
            int count = pixels.Length / 4;
            int i = 0;
            while (i < count)
            {
                uint value = BitConverter.ToUInt32(pixels, i * 4);
                int run = 1;
                while (run < ushort.MaxValue && i + run < count && BitConverter.ToUInt32(pixels, (i + run) * 4) == value)
                {
                    run++;
                }
                writer.Write((ushort)run);
                writer.Write(value);
                i += run;
            }
            writer.Flush();
            return stream.ToArray();
        }

        private static byte[] Unpack(byte[] packed, int length)
        {
            byte[] pixels = new byte[length];
            int position = 0;
            for (int i = 0; i + 6 <= packed.Length; i += 6)
            {
                int run = BitConverter.ToUInt16(packed, i);
                for (int n = 0; n < run && position + 4 <= length; n++)
                {
                    pixels[position++] = packed[i + 2];
                    pixels[position++] = packed[i + 3];
                    pixels[position++] = packed[i + 4];
                    pixels[position++] = packed[i + 5];
                }
            }
            return pixels;
        }
    }
}
