using LinkedCoop.Core;
using UnityEngine;

namespace LinkedCoop.Game
{
    /// <summary>
    /// Test aid (--coop-bot): both copies play by themselves at the same time, each on their own tickets. Now and then
    /// one is put away and opened again, trashed, or an upgrade bought.
    /// </summary>
    public static class Bot
    {
        /// <summary>Other test (--coop-bot-race): both buy at the same moment with money for only one of them.</summary>
        private static readonly bool isRace = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "--coop-bot-race") >= 0;
        private static long lastRaceStep;
        /// <summary>Other test (--coop-bot-pad): player 1 only buys, opens and cashes out; player 2's made-up controller scratches.</summary>
        private static readonly bool isPadTest = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "--coop-bot-pad") >= 0;

        private static float nextStepAt;
        private static float nextLogAt;
        private static float sweep;
        private static bool hasPressedPlay;
        private static int lastTickets = -1;
        private static int hiddenAt = -1;
        private static bool hasTrashed;
        private static float turnSince;
        private static float menuSince = -1f;

        public static void UpdateMenu(CoopConfig config)
        {
            if (menuSince < 0f)
            {
                menuSince = Time.unscaledTime;
            }
            if (!config.IsHost || hasPressedPlay || Time.unscaledTime - menuSince < 5f)
            {
                return;
            }
            MainMenuManager menu = SingletonMonoBehaviour<MainMenuManager>.Current;
            if (menu != null)
            {
                hasPressedPlay = true;
                menu.Play();
            }
        }

        public static void Update(CoopConfig config)
        {
            float now = Time.unscaledTime;
            if (now >= nextLogAt)
            {
                nextLogAt = now + 2f;
                Plugin.Log($"STATE {Session.Describe()}, live {Session.IsLive}");
            }
            if (!Session.IsLive)
            {
                return;
            }
            Player me = Session.Me;
            if (isRace)
            {
                Race(me, config);
                return;
            }
            // Every cashed ticket gives experience, so this counts them the same way in both copies.
            int tickets = 0;
            foreach (var entry in SaveData.Current.layerOne.ticketProgressionDict)
            {
                tickets += entry.Value.xp + entry.Value.level * 100;
            }
            if (tickets != lastTickets)
            {
                lastTickets = tickets;
                turnSince = now;
            }
            const bool isMyTurn = true;
            Ticket ticket = me.Scratching.CurrentTicket;
            if (ticket != null)
            {
                // In the controller test player 2's ticket is scratched by the controller.
                bool isBusy = isPadTest && !config.IsHost ? IsUnfinished(ticket) : Scratch(me, ticket, config);
                if (isMyTurn && tickets % 5 == 3 && hiddenAt != tickets && now - turnSince > 2.5f)
                {
                    hiddenAt = tickets;
                    nextStepAt = now + 1f;
                    Plugin.Log("Bot: putting the ticket away.");
                    me.HideTicket();
                    return;
                }
                if (isMyTurn && !hasTrashed && tickets % 7 == 5 + config.Player % 2)
                {
                    hasTrashed = true;
                    nextStepAt = now + 1f;
                    Plugin.Log("Bot: trashing the ticket.");
                    Object.FindObjectOfType<TrashCan>()?.TrashTicket(ticket);
                    return;
                }
                if (!isBusy && isMyTurn && ticket.CanCashOut && now >= nextStepAt)
                {
                    nextStepAt = now + 1f;
                    me.CashOut.CashOutTicket(ticket, false, true);
                }
                return;
            }
            PartnerCursor.BotPosition = new Vector2(Mathf.Cos(now + config.Player * 3f) * 2f, Mathf.Sin(now) * 2f);
            if (!isMyTurn || now < nextStepAt)
            {
                return;
            }
            nextStepAt = now + 1f;
            foreach (TableItem item in me.Table.Items)
            {
                if (!item.IsMoving && Table.Number(item) != Table.PartnerTicket)
                {
                    me.OpenTicket(item, true);
                    return;
                }
            }
            if (me.Table.Items.Count > 3)
            {
                return;
            }
            // Now and then an upgrade, otherwise a ticket.
            if (tickets % 4 == 1)
            {
                foreach (var entry in SingletonMonoBehaviour<UpgradeShop>.Current.shopPanelDict)
                {
                    ShopPanel panel = entry.Value;
                    if (!panel.IsLocked && !panel.AllBought && panel.CurrentPrice < me.Wallet.Money * 0.4 && panel.TryBuy(1))
                    {
                        break;
                    }
                }
            }
ShopPanel best = null;
            foreach (var entry in SingletonMonoBehaviour<TicketShop>.Current.shopPanelDict)
            {
                ShopPanel panel = entry.Value;
                if (!panel.IsLocked && panel.CurrentPrice <= me.Wallet.Money * 0.5 && (best == null || panel.CurrentPrice > best.CurrentPrice))
                {
                    best = panel;
                }
            }
            if (best != null && !best.TryBuy(1))
            {
                Plugin.Log($"Bot: could not buy '{best.Data.id}' for {best.CurrentPrice}.");
            }
        }

        private static void Race(Player me, CoopConfig config)
        {
            // Both copies run on this PC, so the clock tells them when to go.
            long step = System.DateTime.UtcNow.Ticks / (System.TimeSpan.TicksPerSecond * 4);
            if (step == lastRaceStep)
            {
                return;
            }
            lastRaceStep = step;
            bool isUpgrade = step / 2 % 3 == 2;
            ShopPanel panel = isUpgrade
                ? SingletonMonoBehaviour<UpgradeShop>.Current.shopPanelDict["Scratch Luck"]
                : SingletonMonoBehaviour<TicketShop>.Current.shopPanelDict["Mini Scratch"];
            if (step % 2 == 0)
            {
                if (config.IsHost)
                {
                    // What these two really cost; the price on the panel can be another one.
                    me.Wallet.SetMoney(isUpgrade ? 300 : 150);
                }
                return;
            }
            Plugin.Log($"RACE {(isUpgrade ? "upgrade" : "ticket")} with {me.Wallet.Money}: bought {panel.TryBuy(1)}.");
        }

        private static bool IsUnfinished(Ticket ticket)
        {
            foreach (SymbolSlot slot in ticket.ScratchableSlots)
            {
                if (!slot.IsScratched && !slot.Blocked)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool Scratch(Player me, Ticket ticket, CoopConfig config)
        {
            var slots = ticket.ScratchableSlots;
            for (int n = 0; n < slots.Count; n++)
            {
                SymbolSlot slot = slots[config.IsHost ? n : slots.Count - 1 - n];
                if (slot.IsScratched || slot.Blocked || slot.coating == null)
                {
                    continue;
                }
                sweep += Time.unscaledDeltaTime * 1.2f;
                Vector3 size = slot.coating.sprite.bounds.size;
                var local = new Vector3((Mathf.PingPong(sweep * 6f, 1f) - 0.5f) * size.x, (Mathf.Repeat(sweep * 0.6f, 1f) - 0.5f) * size.y, 0f);
                Vector3 world = slot.transform.TransformPoint(local);
                PartnerCursor.BotPosition = world;
                me.Scratching.CurrentScratchWorldPos = world;
                slot.HandleScratching();
                return true;
            }
            return false;
        }
    }
}
