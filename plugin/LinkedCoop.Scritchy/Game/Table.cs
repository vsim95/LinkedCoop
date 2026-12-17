using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>The tickets lying on the table. Each gets a number that means the same ticket in both copies.</summary>
    public static class Table
    {
        private static readonly Dictionary<int, TableItem> itemsByNumber = new Dictionary<int, TableItem>();
        private static readonly Dictionary<IntPtr, int> numbers = new Dictionary<IntPtr, int>();
        private static int nextNumber;

        /// <summary>The ticket the other player has open, 0 = none. It is off the table here until they are done with it.</summary>
        public static int PartnerTicket { get; private set; }

        public static void SetPartnerTicket(int number)
        {
            // The same thing the game does with the ticket its own player has open.
            TableItem before = Find(PartnerTicket);
            if (before != null && PartnerTicket != number && PartnerTicket != Number(Session.Me?.CurrentActiveTableItem))
            {
                before.gameObject.SetActive(true);
            }
            PartnerTicket = number;
            Find(number)?.gameObject.SetActive(false);
        }

        private static Il2CppSystem.Collections.Generic.List<TableItem> Items => Session.Me.Table.Items;

        public static void Reset()
        {
            SetPartnerTicket(0);
            itemsByNumber.Clear();
            numbers.Clear();
            // Player 1 hands out even numbers, player 2 odd ones, so the two never pick the same.
            nextNumber = Session.IsHost ? 2 : 1;
        }

        public static int Number(TableItem item) => item != null && numbers.TryGetValue(item.Pointer, out int number) ? number : 0;

        public static TableItem Find(int number) => itemsByNumber.TryGetValue(number, out TableItem item) && item != null ? item : null;

        public static bool Contains(TableItem item)
        {
            foreach (TableItem other in Items)
            {
                if (other.Pointer == item.Pointer)
                {
                    return true;
                }
            }
            return false;
        }

        public static void Add(TableItem item, int number = 0)
        {
            if (number == 0)
            {
                number = nextNumber;
                nextNumber += 2;
            }
            itemsByNumber[number] = item;
            numbers[item.Pointer] = number;
        }

        public static void Forget(TableItem item)
        {
            if (numbers.Remove(item.Pointer, out int number))
            {
                itemsByNumber.Remove(number);
            }
        }

        public static void NumberAll()
        {
            Reset();
            foreach (TableItem item in Items)
            {
                Add(item);
            }
        }

        public static string Describe() => $"{Items.Count} on the table";

        public static void WriteAll(BinaryWriter w)
        {
            var known = new List<TableItem>();
            foreach (TableItem item in Items)
            {
                if (Number(item) != 0)
                {
                    known.Add(item);
                }
            }
            WriteItems(w, known);
        }

        public static void WriteItems(BinaryWriter w, List<TableItem> items)
        {
            w.Write(items.Count);
            foreach (TableItem item in items)
            {
                w.Write(Number(item));
                ItemData.From(item).Write(w);
            }
        }

        public static List<(int Number, ItemData Data)> ReadItems(BinaryReader r)
        {
            var list = new List<(int, ItemData)>();
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                list.Add((r.ReadInt32(), ItemData.Read(r)));
            }
            return list;
        }

        /// <summary>Player 2: make this table the same as player 1's.</summary>
        public static void TakeOver(BinaryReader r)
        {
            List<(int Number, ItemData Data)> wanted = ReadItems(r);
            var wantedNumbers = new HashSet<int>(wanted.Select(x => x.Number));
            var spare = new List<TableItem>();
            foreach (TableItem item in Items)
            {
                if (!wantedNumbers.Contains(Number(item)))
                {
                    spare.Add(item);
                }
            }
            Match(wanted.Where(x => Find(x.Number) == null).ToList(), spare, Session.IsLive ? "table check" : null);
        }

        /// <summary>
        /// Pairs tickets that appeared here with the ones the other copy says appeared there, makes the missing ones
        /// and takes away the extra ones (a lucky bag can give something else here than it did there).
        /// </summary>
        public static void Match(List<(int Number, ItemData Data)> wanted, List<TableItem> here, string reportAs)
        {
            int added = 0;
            foreach ((int number, ItemData data) in wanted)
            {
                TableItem match = here.FirstOrDefault(i => i.Data.id == data.Id && i.VariantSeed == data.VariantSeed)
                    ?? here.FirstOrDefault(i => i.Data.id == data.Id);
                if (match != null)
                {
                    here.Remove(match);
                    Forget(match);
                    data.ApplyTo(match);
                }
                else
                {
                    match = data.Spawn();
                    added++;
                    if (match == null)
                    {
                        Plugin.Log($"Could not put '{data.Id}' on the table.");
                        continue;
                    }
                }
                Add(match, number);
            }
            foreach (TableItem extra in here)
            {
                Remove(extra);
            }
            if (reportAs != null && (added > 0 || here.Count > 0))
            {
                Plugin.Log($"REPAIRED after {reportAs}: {added} added, {here.Count} removed.");
            }
        }

        public static void Remove(TableItem item)
        {
            Player me = Session.Me;
            if (me.CurrentActiveTableItem != null && me.CurrentActiveTableItem.Pointer == item.Pointer)
            {
                me.HideTicket();
            }
            me.Table.Remove(item);
        }

        /// <summary>Every way a ticket gets onto the table ends here.</summary>
        [HarmonyPatch(typeof(ItemSpawner), nameof(ItemSpawner.Place))]
        private static class PlacePatch
        {
            private static void Postfix(TableItem item) => Actions.ItemPlaced(item);
        }

        [HarmonyPatch(typeof(PlayerTable), nameof(PlayerTable.Remove))]
        private static class RemovePatch
        {
            private static void Prefix(TableItem tableItem)
            {
                if (tableItem != null)
                {
                    Actions.ItemRemoved(tableItem);
                }
            }
        }

        [HarmonyPatch(typeof(TableItem), nameof(TableItem.StopHolding))]
        private static class StopHoldingPatch
        {
            private static void Postfix(TableItem __instance) => Actions.ItemMoved(__instance);
        }
    }

    /// <summary>What the game itself saves about a ticket on the table.</summary>
    public class ItemData
    {
        public string Id;
        public string[] Symbols;
        public int[] BlockedSlots;
        public int VariantSeed;
        public float X;
        public float Y;
        public bool OnStickyMat;
        public bool AutoScratched;
        public bool TriggeredSuperJackpot;
        public bool PrintError;
        public bool SoulTaken;
        /// <summary>The game had already put the symbols with the ticket on the table, not only on the open one.</summary>
        public bool IsCached;

        /// <summary>
        /// The open ticket with what is on it. The game normally decides that when a ticket is opened and only keeps it on
        /// the open ticket itself, so it is borrowed from there and the table ticket is left as it was.
        /// </summary>
        public static ItemData FromOpen(TableItem item, Ticket ticket)
        {
            ItemData data = From(item);
            data.IsCached = data.Symbols.Length > 0;
            if (data.IsCached || ticket == null)
            {
                return data;
            }
            if (item.CachedSymbols == null)
            {
                item.CachedSymbols = new Il2CppSystem.Collections.Generic.List<SymbolData>();
            }
            item.CacheSymbols(ticket);
            ItemData onTicket = From(item);
            ClearCache(item);
            data.Symbols = onTicket.Symbols;
            data.BlockedSlots = onTicket.BlockedSlots;
            data.VariantSeed = onTicket.VariantSeed;
            return data;
        }

        private static void ClearCache(TableItem item)
        {
            item.CachedSymbols = new Il2CppSystem.Collections.Generic.List<SymbolData>();
            item.CachedBlockedSlots = new Il2CppSystem.Collections.Generic.List<int>();
            item.VariantSeed = 0;
        }

        /// <summary>Puts these symbols on the ticket that is open here.</summary>
        public void ApplyToOpen(TableItem item, Ticket ticket)
        {
            ApplyTo(item);
            var symbols = item.CachedSymbols;
            if (!IsCached)
            {
                ClearCache(item);
            }
            if (symbols.Count > 0)
            {
                ticket.GenerateCustom(symbols, VariantSeed);
            }
        }

        public bool IsSameTicket(ItemData other) =>
            VariantSeed == other.VariantSeed && string.Join(",", Symbols) == string.Join(",", other.Symbols);

        public static ItemData From(TableItem item)
        {
            TableItem.Save save = item.GenerateSave();
            var data = new ItemData
            {
                Id = save.id,
                Symbols = new string[save.cachedSymbols?.Count ?? 0],
                BlockedSlots = new int[save.cachedBlockedSlots?.Count ?? 0],
                VariantSeed = save.variantSeed,
                X = save.posX,
                Y = save.posY,
                OnStickyMat = save.onStickyMat,
                AutoScratched = save.autoScratched,
                TriggeredSuperJackpot = save.triggeredSuperJackpot,
                PrintError = save.printError,
                SoulTaken = save.soulTaken
            };
            for (int i = 0; i < data.Symbols.Length; i++)
            {
                data.Symbols[i] = save.cachedSymbols[i];
            }
            for (int i = 0; i < data.BlockedSlots.Length; i++)
            {
                data.BlockedSlots[i] = save.cachedBlockedSlots[i];
            }
            return data;
        }

        public TableItem.Save ToSave()
        {
            var symbols = new Il2CppSystem.Collections.Generic.List<string>();
            foreach (string symbol in Symbols)
            {
                symbols.Add(symbol);
            }
            var blocked = new Il2CppSystem.Collections.Generic.List<int>();
            foreach (int slot in BlockedSlots)
            {
                blocked.Add(slot);
            }
            return new TableItem.Save
            {
                id = Id,
                cachedSymbols = symbols,
                cachedBlockedSlots = blocked,
                variantSeed = VariantSeed,
                posX = X,
                posY = Y,
                onStickyMat = OnStickyMat,
                autoScratched = AutoScratched,
                triggeredSuperJackpot = TriggeredSuperJackpot,
                printError = PrintError,
                soulTaken = SoulTaken
            };
        }

        public void ApplyTo(TableItem item) => item.LoadSave(ToSave());

        public TableItem Spawn() => SingletonMonoBehaviour<ItemSpawner>.Current.SpawnTableItem(ToSave());

        public void Write(BinaryWriter w)
        {
            w.Write(Id);
            w.Write((byte)Symbols.Length);
            foreach (string symbol in Symbols)
            {
                w.Write(symbol ?? string.Empty);
            }
            w.Write((byte)BlockedSlots.Length);
            foreach (int slot in BlockedSlots)
            {
                w.Write(slot);
            }
            w.Write(VariantSeed);
            w.Write(X);
            w.Write(Y);
            w.Write(OnStickyMat);
            w.Write(AutoScratched);
            w.Write(TriggeredSuperJackpot);
            w.Write(PrintError);
            w.Write(SoulTaken);
            w.Write(IsCached);
        }

        public static ItemData Read(BinaryReader r)
        {
            var data = new ItemData { Id = r.ReadString(), Symbols = new string[r.ReadByte()] };
            for (int i = 0; i < data.Symbols.Length; i++)
            {
                data.Symbols[i] = r.ReadString();
            }
            data.BlockedSlots = new int[r.ReadByte()];
            for (int i = 0; i < data.BlockedSlots.Length; i++)
            {
                data.BlockedSlots[i] = r.ReadInt32();
            }
            data.VariantSeed = r.ReadInt32();
            data.X = r.ReadSingle();
            data.Y = r.ReadSingle();
            data.OnStickyMat = r.ReadBoolean();
            data.AutoScratched = r.ReadBoolean();
            data.TriggeredSuperJackpot = r.ReadBoolean();
            data.PrintError = r.ReadBoolean();
            data.SoulTaken = r.ReadBoolean();
            data.IsCached = r.ReadBoolean();
            return data;
        }
    }
}
