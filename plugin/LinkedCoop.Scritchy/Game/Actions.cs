using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// The things a player does: buying, opening, putting away, cashing out and trashing. Each player has their own open
    /// ticket; the other copy only takes it off the table meanwhile and then gets the result (money, experience, ticket
    /// gone). Tickets that appeared because of an action travel with its message.
    /// </summary>
    public static class Actions
    {
        private static int depth;
        private static double moneyBefore;
        private static int boughtCount;
        private static int activeNumber;
        /// <summary>What the ticket that is being cashed out or trashed paid, and which ticket that is.</summary>
        private static double paid;
        private static string payingId;
        private static readonly List<TableItem> placed = new List<TableItem>();

        /// <summary>An action that threw never reached its end; don't let it swallow everything after it.</summary>
        public static void ResetFrame() => depth = 0;

        private static bool IsWatching => Session.IsLive || Session.IsRemote;

        private static void Begin()
        {
            if (depth++ > 0 || !IsWatching)
            {
                return;
            }
            if (!Session.IsRemote)
            {
                placed.Clear();
            }
            boughtCount = 0;
            moneyBefore = Session.Me.Wallet.Money;
            activeNumber = Table.Number(Session.Me.CurrentActiveTableItem);
            paid = 0;
            payingId = Session.Me.CurrentActiveTableItem?.Data.id;
        }

        /// <summary>True when this was the outermost action and the other copy should hear about it.</summary>
        private static bool End()
        {
            depth = Math.Max(0, depth - 1);
            return depth == 0 && Session.IsLive && !Session.IsRemote;
        }

        private static void Send(byte type, Action<BinaryWriter> write)
        {
            var created = new List<TableItem>(placed);
            placed.Clear();
            foreach (TableItem item in created)
            {
                Table.Add(item);
            }
            Session.Send(type, w =>
            {
                write(w);
                Table.WriteItems(w, created);
            });
        }

        public static void ItemPlaced(TableItem item)
        {
            if (item == null || !IsWatching)
            {
                return;
            }
            if (depth > 0 || Session.IsRemote)
            {
                placed.Add(item);
                return;
            }
            Table.Add(item);
            Session.Send(Session.MsgItemAdd, w => Table.WriteItems(w, new List<TableItem> { item }));
        }

        public static void ItemRemoved(TableItem item)
        {
            placed.RemoveAll(p => p.Pointer == item.Pointer);
            int number = Table.Number(item);
            Table.Forget(item);
            if (number != 0 && depth == 0 && Session.IsLive && !Session.IsRemote)
            {
                Session.Send(Session.MsgItemRemove, w => w.Write(number));
            }
        }

        public static void ItemMoved(TableItem item)
        {
            int number = Table.Number(item);
            if (number != 0 && Session.IsLive && !Session.IsRemote)
            {
                Vector3 position = item.transform.position;
                Session.Send(Session.MsgItemMove, w => { w.Write(number); w.Write(position.x); w.Write(position.y); });
            }
        }

        /// <summary>Tells the other copy which ticket is open here, so it can't be used there as well.</summary>
        public static void SendOpenTicket()
        {
            int number = Table.Number(Session.Me.CurrentActiveTableItem);
            if (number != 0)
            {
                Plugin.Log($"Opened {number} '{Session.Me.CurrentActiveTableItem.Data.id}'.");
                Session.Send(Session.MsgOpen, w => w.Write(number));
            }
        }

        public static void Receive(byte type, BinaryReader r)
        {
            Player me = Session.Me;
            placed.Clear();
            switch (type)
            {
                case Session.MsgItemAdd:
                    Table.Match(Table.ReadItems(r), new List<TableItem>(), null);
                    placed.Clear();
                    return;
                case Session.MsgItemRemove:
                    TableItem removed = Table.Find(r.ReadInt32());
                    if (removed != null)
                    {
                        Table.Remove(removed);
                    }
                    return;
                case Session.MsgItemMove:
                    TableItem moved = Table.Find(r.ReadInt32());
                    if (moved != null)
                    {
                        moved.transform.position = new Vector3(r.ReadSingle(), r.ReadSingle(), moved.transform.position.z);
                    }
                    return;
                case Session.MsgOpen:
                    ReceiveOpen(me, r.ReadInt32());
                    return;
                case Session.MsgHide:
                    int hidden = r.ReadInt32();
                    ItemData data = ItemData.Read(r);
                    Table.SetPartnerTicket(0);
                    TableItem back = Table.Find(hidden);
                    if (back != null && Table.Number(me.CurrentActiveTableItem) != hidden)
                    {
                        // With what is on it, so it is still the same ticket if this player opens it next.
                        data.ApplyTo(back);
                    }
                    return;
                case Session.MsgUse:
                    ReceiveUse(me, r.ReadInt32());
                    break;
                case Session.MsgCashOut:
                case Session.MsgTrashTicket:
                    ReceiveResult(me, type == Session.MsgTrashTicket, r);
                    break;
                case Session.MsgTrashItem:
                    TableItem trashed = Table.Find(r.ReadInt32());
                    bool isAutoTrash = r.ReadBoolean();
                    if (trashed != null)
                    {
                        me.Table.DropInTrash(trashed, isAutoTrash);
                    }
                    break;
                case Session.MsgBuy:
                    if (!ReceiveBuy(me, r))
                    {
                        return;
                    }
                    break;
                default:
                    Plugin.Log("Unknown message " + type);
                    return;
            }
            var here = new List<TableItem>(placed);
            Table.Match(Table.ReadItems(r), here, null);
            placed.Clear();
        }

        private static void ReceiveOpen(Player me, int number)
        {
            if (number != 0 && Table.Number(me.CurrentActiveTableItem) == number)
            {
                // Both opened the same ticket at the same moment: it is player 1's.
                Plugin.Log($"Both players opened {number}; player 1 keeps it.");
                if (Session.IsHost)
                {
                    Session.IsRemote = false;
                    SendOpenTicket();
                    Session.IsRemote = true;
                    return;
                }
                me.HideTicket();
            }
            Table.SetPartnerTicket(number);
        }

        /// <summary>A catalog or lucky bag: used up by opening it.</summary>
        private static void ReceiveUse(Player me, int number)
        {
            TableItem item = Table.Find(number);
            if (item == null)
            {
                return;
            }
            // Not through OpenTicket: that would disturb the ticket this player may have open.
            string id = item.Data.id;
            bool isUsed;
            if (LuckyBags.IsBag(id))
            {
                isUsed = LuckyBags.TryOpen(item);
            }
            else
            {
                SingletonMonoBehaviour<ProgressionManager>.Current.OnCustomTableItemOpened(id, false, out isUsed);
            }
            Plugin.Log($"The other player used '{id}'.");
            if (isUsed)
            {
                me.Table.Remove(item);
            }
        }

        /// <summary>The other player cashed out or trashed their ticket: the same money and experience, without opening it.</summary>
        private static void ReceiveResult(Player me, bool isTrashed, BinaryReader r)
        {
            int number = r.ReadInt32();
            string id = r.ReadString();
            double amount = r.ReadDouble();
            bool isAuto = r.ReadBoolean();
            bool isJackpot = r.ReadBoolean();
            TableItem item = Table.Find(number);
            Table.SetPartnerTicket(0);
            if (item == null)
            {
                Plugin.Log($"Ticket {number} is already gone.");
                return;
            }
            TicketData data = SingletonMonoBehaviour<StaticData>.Current.GetTicketData(id);
            if (amount != 0)
            {
                me.Wallet.AddMoney(amount, id);
            }
            if (!isTrashed)
            {
                SingletonMonoBehaviour<TicketProgressionManager>.Current.AddXPToTicket(data, false, isAuto);
                var jackpots = SaveData.Current.layerOne.jackpotsGotten;
                if (isJackpot && !jackpots.Contains(id))
                {
                    jackpots.Add(id);
                    var panels = SingletonMonoBehaviour<TicketShop>.Current.shopPanelDict;
                    if (panels.ContainsKey(id))
                    {
                        panels[id].UpdateJackpotIcon();
                    }
                }
            }
            Table.Remove(item);
            Plugin.Log($"RESULT {number} {id} {(isTrashed ? "trashed" : "cashed")} {amount} {Session.Progress()}");
            if (Session.IsHost && me.CurrentActiveTableItem == null)
            {
                me.CashOut.CheckDefeat();
            }
        }

        private static bool ReceiveBuy(Player me, BinaryReader r)
        {
            bool isUpgrade = r.ReadBoolean();
            string id = r.ReadString();
            int count = r.ReadInt32();
            double spent = r.ReadDouble();
            var panels = isUpgrade
                ? SingletonMonoBehaviour<UpgradeShop>.Current.shopPanelDict
                : SingletonMonoBehaviour<TicketShop>.Current.shopPanelDict;
            if (!panels.ContainsKey(id))
            {
                Plugin.Log($"'{id}' is not in this shop.");
                return false;
            }
            ShopPanel panel = panels[id];
            if (Session.IsHost && ((spent > 0 && spent > me.Wallet.Money) || (isUpgrade && panel.AllBought)))
            {
                // Both players spent the same money, or bought the last one, at the same moment: player 1 was first.
                // Player 2's ticket and money go back with the next table and money messages; an upgrade needs a reload.
                Plugin.Log($"REFUSED {count} x '{id}' for {spent}: there is {me.Wallet.Money}.");
                if (isUpgrade)
                {
                    Session.NeedsSnapshot = true;
                }
                return false;
            }
            me.Wallet.ForceSubtract(spent);
            panel.Buy(count);
            return true;
        }

        [HarmonyPatch(typeof(ShopPanel), nameof(ShopPanel.TryBuy))]
        private static class TryBuyPatch
        {
            private static void Prefix() => Begin();

            private static void Postfix(ShopPanel __instance, bool __result)
            {
                if (!End() || !__result || boughtCount == 0)
                {
                    return;
                }
                string id = __instance.Data.id;
                bool isUpgrade = SingletonMonoBehaviour<UpgradeShop>.Current.shopPanelDict.ContainsKey(id);
                double spent = moneyBefore - Session.Me.Wallet.Money;
                int count = boughtCount;
                Plugin.Log($"Bought {count} x '{id}' for {spent}.");
                Send(Session.MsgBuy, w =>
                {
                    w.Write(isUpgrade);
                    w.Write(id);
                    w.Write(count);
                    w.Write(spent);
                });
            }
        }

        [HarmonyPatch(typeof(TicketShop), nameof(TicketShop.OnItemBought))]
        private static class TicketBoughtPatch
        {
            private static void Prefix() => boughtCount++;
        }

        [HarmonyPatch(typeof(UpgradeShop), nameof(UpgradeShop.OnItemBought))]
        private static class UpgradeBoughtPatch
        {
            private static void Prefix() => boughtCount++;
        }

        [HarmonyPatch(typeof(PlayerWallet), nameof(PlayerWallet.AddMoney))]
        private static class AddMoneyPatch
        {
            private static void Prefix(double _amount, string source)
            {
                // Only what the ticket itself pays. Rewards that follow from it come by themselves in the other copy.
                if (depth > 0 && payingId != null && source == payingId)
                {
                    paid += _amount;
                }
            }
        }

        [HarmonyPatch(typeof(Player), nameof(Player.OpenTicket))]
        private static class OpenTicketPatch
        {
            private static bool Prefix(TableItem _tableItem, out int __state)
            {
                Begin();
                __state = IsWatching ? Table.Number(_tableItem) : 0;
                if (__state != 0 && __state == Table.PartnerTicket)
                {
                    __state = 0;
                    return false;
                }
                if (__state != 0 && !Session.IsHost && Ticket.IsEndingTicket(_tableItem.Data.id))
                {
                    Plugin.Log("Only player 1 can open the ticket that ends the run.");
                    __state = 0;
                    return false;
                }
                return true;
            }

            private static void Postfix(TableItem _tableItem, int __state)
            {
                if (!End() || __state == 0)
                {
                    return;
                }
                Player me = Session.Me;
                if (me.CurrentActiveTableItem != null && me.CurrentActiveTableItem.Pointer == _tableItem.Pointer)
                {
                    SendOpenTicket();
                }
                else if (!Table.Contains(_tableItem))
                {
                    Send(Session.MsgUse, w => w.Write(__state));
                }
            }
        }

        [HarmonyPatch(typeof(Player), nameof(Player.HideTicket))]
        private static class HideTicketPatch
        {
            private static void Prefix(out ItemData __state)
            {
                Begin();
                Player me = Session.Me;
                __state = depth == 1 && Session.IsLive && !Session.IsRemote && activeNumber != 0
                    ? ItemData.FromOpen(me.CurrentActiveTableItem, me.Scratching.CurrentTicket)
                    : null;
            }

            private static void Postfix(ItemData __state)
            {
                int number = activeNumber;
                if (End() && __state != null && Session.Me.CurrentActiveTableItem == null)
                {
                    Session.Send(Session.MsgHide, w => { w.Write(number); __state.Write(w); });
                }
            }
        }

        private class Leaving
        {
            public int Number;
            public string Id;
            public bool IsAuto;
            public bool IsJackpot;

            public static Leaving From(Ticket ticket)
            {
                if (!IsWatching || Session.IsRemote)
                {
                    return null;
                }
                Ticket current = Session.Me.Scratching.CurrentTicket;
                int number = Table.Number(Session.Me.CurrentActiveTableItem);
                return number == 0 || current == null || current.Pointer != ticket.Pointer
                    ? null
                    : new Leaving { Number = number, Id = ticket.Data.id, IsAuto = ticket.AutoScratched, IsJackpot = ticket.IsJackpot };
            }

            public void Send(byte type)
            {
                double amount = paid;
                Plugin.Log($"RESULT {Number} {Id} {(type == Session.MsgTrashTicket ? "trashed" : "cashed")} {amount} {Session.Progress()}");
                Actions.Send(type, w =>
                {
                    w.Write(Number);
                    w.Write(Id);
                    w.Write(amount);
                    w.Write(IsAuto);
                    w.Write(IsJackpot);
                });
                // The game may have opened the next ready-scratched ticket by itself.
                SendOpenTicket();
            }
        }

        [HarmonyPatch(typeof(PlayerCashOut), nameof(PlayerCashOut.CashOutTicket))]
        private static class CashOutPatch
        {
            private static void Prefix(Ticket ticket, out Leaving __state)
            {
                Begin();
                __state = Leaving.From(ticket);
            }

            private static void Postfix(Leaving __state)
            {
                if (End() && __state != null && Table.Find(__state.Number) == null)
                {
                    __state.Send(Session.MsgCashOut);
                }
            }
        }

        [HarmonyPatch(typeof(TrashCan), nameof(TrashCan.TrashTicket))]
        private static class TrashTicketPatch
        {
            private static void Prefix(Ticket __0, out Leaving __state)
            {
                Begin();
                __state = Leaving.From(__0);
            }

            private static void Postfix(Leaving __state)
            {
                if (End() && __state != null && Table.Find(__state.Number) == null)
                {
                    __state.Send(Session.MsgTrashTicket);
                }
            }
        }

        [HarmonyPatch(typeof(PlayerTable), nameof(PlayerTable.DropInTrash))]
        private static class DropInTrashPatch
        {
            private static void Prefix(TableItem tableItem, out int __state)
            {
                Begin();
                __state = IsWatching ? Table.Number(tableItem) : 0;
            }

            private static void Postfix(bool autoTrashed, int __state)
            {
                if (End() && __state != 0)
                {
                    Send(Session.MsgTrashItem, w => { w.Write(__state); w.Write(autoTrashed); });
                }
            }
        }

        /// <summary>Only player 1 ends a run; player 2 then gets the new one.</summary>
        [HarmonyPatch(typeof(PrestigeManager), nameof(PrestigeManager.EndRun))]
        private static class EndRunPatch
        {
            private static bool Prefix()
            {
                if (Session.IsHost)
                {
                    return true;
                }
                Plugin.Log("The run ends in player 1's game.");
                return false;
            }
        }

        /// <summary>Helpers that work by themselves would do everything twice, so they only run in player 1's copy.</summary>
        [HarmonyPatch(typeof(SubscriptionBot), nameof(SubscriptionBot.Update))]
        private static class SubscriptionBotPatch
        {
            private static bool Prefix() => Session.IsHost;
        }

        [HarmonyPatch(typeof(ScratchBot), nameof(ScratchBot.Update))]
        private static class ScratchBotPatch
        {
            private static bool Prefix() => Session.IsHost;
        }

        [HarmonyPatch(typeof(Mundo), nameof(Mundo.Update))]
        private static class MundoPatch
        {
            private static bool Prefix() => Session.IsHost;
        }
    }
}
