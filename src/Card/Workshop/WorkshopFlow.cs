using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BaseLib.Abstracts;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.Entities.Gold;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using Tinker.Relic;

namespace Tinker.Card;

/// <summary>
/// The Workshop, opened by clicking Tinkerer's Dial at any time during a run: buy card and relic upgrades, and the
/// game's shop enchantments for cards (<see cref="ShopEnchantments"/>), with gold until you leave. Nothing is
/// random: what you pick is what you get.
///
/// Outside combat the buyer's game applies each purchase, then sends it to the other players
/// (<see cref="WorkshopMessage"/>), whose games apply the same purchase and gold loss. Nobody has to wait for the
/// Workshop to close.
///
/// In combat a purchase is a synced game action instead (<see cref="WorkshopBuyCmd"/>), so every game applies it
/// between the same two actions, and a card upgrade also reaches the card's copies in the fight. The Workshop
/// waits for the action before it reopens; during the enemy turn that is the start of the next player turn.
/// </summary>
internal static class WorkshopFlow
{
    public const int OpCard = 1;

    public const int OpRelic = 2;

    public const int OpEnchant = 3;

    private static bool _busy;

    /// <summary>Why the Workshop can't open right now ("" = busy, ignore the click), or null if it can.</summary>
    public static string BlockedReason(Player player)
    {
        if (player?.RunState == null || NRun.Instance == null)
        {
            return Lang.T("Only during a run.");
        }
        if (_busy || WorkshopScreen.Current != null)
        {
            return "";
        }
        return null;
    }

    /// <summary>The local player's Workshop. Returns when they leave.</summary>
    public static async Task OpenAsync(Player player)
    {
        if (!LocalContext.IsMe(player) || BlockedReason(player) != null)
        {
            return;
        }
        _busy = true;
        try
        {
            Tinker.Common.Rules.GameRules.DumpIfRequested();
            CardModel lastCard = null;
            RelicModel lastRelic = null;
            while (true)
            {
                WorkshopScreen screen = WorkshopScreen.Open(player, player.Gold, lastCard, lastRelic);
                WorkshopChoice choice;
                try
                {
                    choice = await screen.ChooseAsync();
                }
                finally
                {
                    screen.Close();
                }
                if (choice == null)
                {
                    return;
                }
                WorkshopPurchase purchase = ToPurchase(player, choice);
                if (purchase == null)
                {
                    continue;
                }
                lastCard = choice.Card;
                lastRelic = choice.Relic;
                if (CombatManager.Instance.IsInProgress)
                {
                    await EnqueueInCombat(player, purchase);
                    continue;
                }
                await Apply(player, purchase, remote: false);
                if (player.RunState.Players.Count > 1)
                {
                    CustomMessageWrapper.Send(WorkshopMessage.For(player, purchase));
                }
            }
        }
        catch (Exception ex)
        {
            ModEntry.Error("Workshop error: " + ex);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>The local player's in-combat purchase that hasn't run yet; set when its action runs.</summary>
    private static TaskCompletionSource<bool> _queued;

    /// <summary>
    /// Enqueues an in-combat purchase as a synced action (<see cref="WorkshopBuyCmd"/>) and waits until it has run,
    /// so the Workshop reopens with the gold and card state after it. Stops waiting if the combat ends first
    /// (the game drops combat actions that haven't run; nothing is bought).
    /// </summary>
    private static async Task EnqueueInCombat(Player player, WorkshopPurchase purchase)
    {
        string command = purchase.ToCommand();
        if (command == null)
        {
            ModEntry.Error($"Workshop purchase with id '{purchase.Id}' can't be sent as a command; nothing bought.");
            return;
        }
        TaskCompletionSource<bool> queued = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queued = queued;
        try
        {
            RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new ConsoleCmdGameAction(player, command, inCombat: true));
            while (!queued.Task.IsCompleted && CombatManager.Instance.IsInProgress && NRun.Instance != null)
            {
                await Task.WhenAny(queued.Task, Task.Delay(100));
            }
        }
        finally
        {
            if (_queued == queued)
            {
                _queued = null;
            }
        }
    }

    /// <summary>A purchase run as a synced action (<see cref="WorkshopBuyCmd"/>), on every player's game.</summary>
    internal static async Task ApplyQueued(Player player, WorkshopPurchase purchase)
    {
        bool local = LocalContext.IsMe(player);
        try
        {
            await Apply(player, purchase, remote: !local);
        }
        finally
        {
            if (local)
            {
                _queued?.TrySetResult(true);
            }
        }
    }

    /// <summary>Another player's purchase, sent by their game.</summary>
    public static void ApplyRemote(ulong playerId, WorkshopPurchase purchase)
    {
        Player player = RunManager.Instance?.DebugOnlyGetState()?.Players.FirstOrDefault((Player p) => p.NetId == playerId);
        if (player == null || LocalContext.IsMe(player))
        {
            return;
        }
        TaskHelper.RunSafely(Apply(player, purchase, remote: true));
    }

    private static WorkshopPurchase ToPurchase(Player player, WorkshopChoice choice)
    {
        if (choice.Relic != null)
        {
            int copy = CopyIndex(player, choice.Relic);
            return (choice.RelicAttributeIndex < 0) ? null : new WorkshopPurchase(OpRelic, copy, choice.Relic.Id.Entry, choice.RelicAttributeIndex, choice.RelicUnits);
        }
        int deckIndex = player.Deck.Cards.ToList().IndexOf(choice.Card);
        if (deckIndex < 0)
        {
            return null;
        }
        if (choice.Enchantment != null)
        {
            return new WorkshopPurchase(OpEnchant, deckIndex, choice.Enchantment, 0, choice.EnchantmentAmount);
        }
        int attributeIndex = CardAttributes.SupportedFor(choice.Card).ToList().IndexOf(choice.Request.Attribute);
        return (attributeIndex < 0) ? null : new WorkshopPurchase(OpCard, deckIndex, "", attributeIndex, choice.Request.Units);
    }

    /// <summary>Applies a purchase; false if it couldn't be (logged).</summary>
    private static Task<bool> Apply(Player player, WorkshopPurchase purchase, bool remote)
    {
        return purchase.Op switch
        {
            OpCard => BuyCard(player, purchase, remote),
            OpRelic => BuyRelic(player, purchase, remote),
            OpEnchant => BuyEnchantment(player, purchase, remote),
            _ => Task.FromResult(false),
        };
    }

    /// <summary>Relics are sent by id and copy number, so a different relic order on another game can't pick the wrong one.</summary>
    private static int CopyIndex(Player player, RelicModel relic)
    {
        return player.Relics.Where((RelicModel r) => r.Id.Entry == relic.Id.Entry).ToList().IndexOf(relic);
    }

    private static RelicModel FindRelic(Player player, string id, int copy)
    {
        List<RelicModel> copies = player.Relics.Where((RelicModel r) => r.Id.Entry == id).ToList();
        return (copy >= 0 && copy < copies.Count) ? copies[copy] : null;
    }

    private static CardModel FindCard(Player player, int index)
    {
        IReadOnlyList<CardModel> cards = player.Deck.Cards;
        if (index < 0 || index >= cards.Count)
        {
            ModEntry.Error($"Workshop purchase for card {index} outside the deck ({cards.Count}); ignored.");
            return null;
        }
        return cards[index];
    }

    /// <summary>
    /// Takes the gold. Another player's purchase was already checked by their game, so it goes through even if
    /// this game counts less gold for them (it then takes what there is).
    /// </summary>
    private static async Task<bool> Pay(Player player, int price, bool remote, string what)
    {
        if (price < 0 || price == int.MaxValue || (!remote && player.Gold < price))
        {
            ModEntry.Error($"Workshop purchase without enough gold: {what} costs {price}, have {player.Gold}.");
            return false;
        }
        if (price > 0)
        {
            await PlayerCmd.LoseGold(Math.Min(price, player.Gold), player, GoldLossType.Spent);
        }
        return true;
    }

    private static void Bought(Player player, string what, int price)
    {
        ModEntry.Info($"Workshop, floor {player.RunState?.TotalFloor}: {what} for {price} gold.");
    }

    private static async Task<bool> BuyCard(Player player, WorkshopPurchase purchase, bool remote)
    {
        CardModel card = FindCard(player, purchase.Index);
        if (card == null || purchase.Units < 1)
        {
            return false;
        }
        List<string> attributes = CardAttributes.SupportedFor(card).ToList();
        if (purchase.Attribute < 0 || purchase.Attribute >= attributes.Count)
        {
            ModEntry.Error($"Workshop purchase with invalid attribute {purchase.Attribute} on {card.Id.Entry}; ignored.");
            return false;
        }
        string attribute = attributes[purchase.Attribute];
        int price = WorkshopOptions.CardPrice(card, attribute, purchase.Units);
        string what = $"{card.Id.Entry} {attribute} +{purchase.Units}";
        if (!await Pay(player, price, remote, what))
        {
            return false;
        }
        CardMachineState state = CardStateStore.GetOrCreate(card);
        CardAttributes.ApplyRaw(card, attribute, state.ApplySuccess(attribute, purchase.Units));
        CardStateStore.Set(card, state);
        foreach (CardModel copy in CombatCopies(player, card))
        {
            try
            {
                CardMachineState copyState = CardStateStore.GetOrCreate(copy);
                CardAttributes.ApplyRaw(copy, attribute, copyState.ApplySuccess(attribute, purchase.Units));
                CardStateStore.Set(copy, copyState);
            }
            catch (Exception ex)
            {
                ModEntry.Error($"Workshop: could not upgrade the combat copy of {card.Id.Entry} ({attribute}); it changes from the next combat. {ex.Message}");
            }
        }
        Bought(player, what, price);
        return true;
    }

    /// <summary>
    /// In combat, the cards in the fight that were copied from this deck card (hand, draw, discard, exhaust...),
    /// still the same card. Cards transformed into another card in the fight are left alone.
    /// </summary>
    private static List<CardModel> CombatCopies(Player player, CardModel deckCard)
    {
        if (!CombatManager.Instance.IsInProgress || player.PlayerCombatState == null)
        {
            return new List<CardModel>();
        }
        return player.PlayerCombatState.AllCards
            .Where((CardModel c) => c != deckCard && c.DeckVersion == deckCard && c.Id == deckCard.Id)
            .ToList();
    }

    private static async Task<bool> BuyRelic(Player player, WorkshopPurchase purchase, bool remote)
    {
        RelicModel relic = FindRelic(player, purchase.Id, purchase.Index);
        if (relic == null)
        {
            ModEntry.Error($"Workshop purchase for relic {purchase.Id} #{purchase.Index}, not found; ignored.");
            return false;
        }
        RelicAttribute[] attributes = Catalog.For(relic);
        if (purchase.Attribute < 0 || purchase.Attribute >= attributes.Length)
        {
            ModEntry.Error($"Workshop purchase with invalid attribute {purchase.Attribute} on {relic.Id.Entry}; ignored.");
            return false;
        }
        RelicAttribute attribute = attributes[purchase.Attribute];
        int units = purchase.Units;
        if (units < 1 || units > Catalog.MaxUnits(relic, attribute))
        {
            ModEntry.Error($"Workshop purchase with {units} units out of range on {relic.Id.Entry}; ignored.");
            return false;
        }
        int price = WorkshopOptions.RelicPrice(player, relic, attribute, units);
        string what = $"{relic.Id.Entry} {attribute.Key} +{units}";
        if (!await Pay(player, price, remote, what))
        {
            return false;
        }
        Store.Upgrade(relic, attribute, units);
        Bought(player, what, price);
        return true;
    }

    private static async Task<bool> BuyEnchantment(Player player, WorkshopPurchase purchase, bool remote)
    {
        CardModel card = FindCard(player, purchase.Index);
        if (card == null)
        {
            return false;
        }
        (EnchantmentModel Model, int Amount)? offer = ShopEnchantments.Find(purchase.Id);
        if (offer == null || offer.Value.Amount != purchase.Units || !ShopEnchantments.For(card).Any(((EnchantmentModel Model, int Amount) e) => e.Model.GetType().Name == purchase.Id))
        {
            ModEntry.Error($"Workshop purchase: {card.Id.Entry} can't take enchantment {purchase.Id} {purchase.Units}; ignored.");
            return false;
        }
        int price = ShopEnchantments.Price(offer.Value.Model);
        string what = $"{card.Id.Entry} enchantment {purchase.Id} {purchase.Units}";
        if (!await Pay(player, price, remote, what))
        {
            return false;
        }
        CardCmd.Enchant(offer.Value.Model.ToMutable(), card, offer.Value.Amount);
        foreach (CardModel copy in CombatCopies(player, card))
        {
            try
            {
                if (copy.Enchantment == null)
                {
                    CardCmd.Enchant(offer.Value.Model.ToMutable(), copy, offer.Value.Amount);
                }
            }
            catch (Exception ex)
            {
                ModEntry.Error($"Workshop: could not enchant the combat copy of {card.Id.Entry} ({purchase.Id}); it applies from the next combat. {ex.Message}");
            }
        }
        Bought(player, what, price);
        return true;
    }
}
