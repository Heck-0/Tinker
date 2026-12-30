using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BaseLib.Abstracts;
using BaseLib.Config;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Gold;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Runs;
using Tinker.Engine;

namespace Tinker.Game;

/// <summary>What a player can buy on an item, at what price, and buying it (one synced game action for every purchase).</summary>
public static class Shop
{
	/// <summary>The game's enchantments the Workshop sells, by class name.</summary>
	public static IEnumerable<EnchantmentModel> AllEnchantments => ModelDb.DebugEnchantments;

	public static int Rate => Settings.Host?.Rate ?? Settings.GoldRate;

	private static bool EnchantmentsOn => Settings.Host?.Enchantments ?? Settings.EnchantmentsEnabled;

	/// <summary>The enchantments this card can take now (none if it has one), most expensive first, then by name.</summary>
	public static List<(EnchantmentModel Model, ShopEnchantment Offer)> EnchantmentsFor(CardModel card)
	{
		if (card?.Enchantment != null || !EnchantmentsOn)
		{
			return new List<(EnchantmentModel, ShopEnchantment)>();
		}
		return AllEnchantments
			.GroupBy(e => e.GetType().Name)
			.Select(g => g.First())
			.Where(e =>
				Catalog.Balance.Enchantments.TryGetValue(e.GetType().Name, out ShopEnchantment o)
				&& o.Price > 0
				&& CanEnchant(e, card)
			)
			.Select(e => (e, Catalog.Balance.Enchantments[e.GetType().Name]))
			.OrderByDescending(x => x.Item2.Price)
			.ThenBy(x => x.e.Title.GetFormattedText(), StringComparer.CurrentCulture)
			.ToList();
	}

	private static bool CanEnchant(EnchantmentModel e, CardModel card)
	{
		try
		{
			return e.CanEnchant(card);
		}
		catch (Exception)
		{
			return false;
		}
	}

	/// <summary>The attack's hit count (damage upgrades are priced per hit).</summary>
	private static int Hits(AbstractModel model)
	{
		if (model is not CardModel card)
		{
			return 1;
		}
		bool hasHits =
			card.DynamicVars.TryGetValue("HitCount", out var hits) || card.DynamicVars.TryGetValue("Repeat", out hits);
		return hasHits ? Math.Max(1, hits.IntValue) : 1;
	}

	public static int PriceOf(
		AbstractModel model,
		ValueDef v,
		int units,
		IReadOnlyDictionary<string, int> owned = null
	) => Price.Of(v, units, Catalog.ValuesOf(model), owned ?? Store.Of(model), Hits(model), Catalog.Balance, Rate);

	/// <summary>The price of values sold together: each one's.</summary>
	public static int PriceOf(AbstractModel model, List<ValueDef> group, int units)
	{
		long price = group.Sum(v => (long)PriceOf(model, v, units));
		return price >= int.MaxValue ? int.MaxValue : (int)price;
	}

	/// <summary>How many more units every one of them has room for.</summary>
	public static int Room(AbstractModel model, List<ValueDef> group, int direction = 1) =>
		group.Min(v => Store.Room(model, v, direction));

	/// <summary>Between the keys of values bought together, in a purchase.</summary>
	private const char And = '&';

	public static void Request(Player player, AbstractModel item, List<ValueDef> group, int units) =>
		Request(player, item, string.Join(And, group.Select(v => v.Key)), units);

	/// <summary>The item a purchase names: a deck card, an owned relic, or the enchantment on a deck card.</summary>
	private static AbstractModel Find(Player player, string target, int index) =>
		target switch
		{
			"card" or "enchant" => index >= 0 && index < player.Deck.Cards.Count ? player.Deck.Cards[index] : null,
			"cardenchant" => index >= 0 && index < player.Deck.Cards.Count
				? player.Deck.Cards[index].Enchantment
				: null,
			"relic" => index >= 0 && index < player.Relics.Count ? player.Relics[index] : null,
			_ => null,
		};

	/// <summary>Asks for a purchase: the game runs it on every player's game at the same point (held until your turn in combat).</summary>
	public static void Request(Player player, AbstractModel item, string key, int units)
	{
		CardModel card = item as CardModel ?? player.Deck.Cards.FirstOrDefault(c => c.Enchantment == item);
		(string target, int index) =
			item is RelicModel r ? ("relic", player.Relics.ToList().IndexOf(r))
			: item is EnchantmentModel ? ("cardenchant", player.Deck.Cards.ToList().IndexOf(card))
			: key.StartsWith("+") ? ("enchant", player.Deck.Cards.ToList().IndexOf(card))
			: ("card", player.Deck.Cards.ToList().IndexOf(card));
		if (index < 0)
		{
			Log.Warn("Workshop: that item isn't yours any more; nothing bought.");
			return;
		}
		RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(
			new ConsoleCmdGameAction(
				player,
				$"{BuyCmd.Name} {target} {index} {key} {units}",
				CombatManager.Instance.IsInProgress
			)
		);
	}

	/// <summary>Runs a purchase on this game. Another player's purchase was checked by their game, so it goes through even if this game counts less gold.</summary>
	private static async Task Apply(Player player, string target, int index, string key, int units)
	{
		AbstractModel item = Find(player, target, index);
		bool remote = !LocalContext.IsMe(player);
		if (item == null || units == 0)
		{
			Log.Warn($"Workshop purchase {target} #{index} {key}: item not found; ignored.");
			return;
		}
		// Values sold together come with all their keys, so every game changes the same ones whatever its language.
		List<ValueDef> group = key.Split(And)
			.Select(k => Catalog.ValuesOf(item).FirstOrDefault(v => v.Key == k && Store.InUse(item, v)))
			.ToList();
		bool isValue = group.All(v => v != null);
		if (isValue && Math.Abs(units) > Room(item, group, Math.Sign(units)))
		{
			Log.Warn(
				$"Workshop purchase {item.Id.Entry} {key} {units:+0;-0}: goes past the limit ({Room(item, group, Math.Sign(units))} left); ignored."
			);
			return;
		}
		if (units < 0 && !(isValue && group.All(v => v.TwoWay)))
		{
			Log.Warn(
				$"Workshop purchase {item.Id.Entry} {key} {units}: only a two-way value can be bought the other way; ignored."
			);
			return;
		}
		(EnchantmentModel Model, ShopEnchantment Offer) offer =
			target == "enchant"
				? EnchantmentsFor((CardModel)item).FirstOrDefault(e => "+" + e.Model.GetType().Name == key)
				: default;
		int price =
			isValue ? PriceOf(item, group, units)
			: offer.Model != null ? offer.Offer.Price
			: -1;
		if (price < 0 || price == int.MaxValue || (!remote && player.Gold < price))
		{
			Log.Warn($"Workshop purchase {item.Id.Entry} {key}: can't buy (price {price}, gold {player.Gold}).");
			return;
		}
		await PlayerCmd.LoseGold(Math.Min(price, player.Gold), player, GoldLossType.Spent);
		// In combat, the fight's copies of a deck card change too.
		IEnumerable<CardModel> copies =
			item is CardModel deck && CombatManager.Instance.IsInProgress && player.PlayerCombatState != null
				? player.PlayerCombatState.AllCards.Where(c => c != deck && c.DeckVersion == deck && c.Id == deck.Id)
				: Enumerable.Empty<CardModel>();
		foreach (CardModel c in copies.Prepend(item as CardModel).Where(c => c != null).ToList())
		{
			if (offer.Model != null && c.Enchantment == null)
			{
				CardCmd.Enchant(offer.Model.ToMutable(), c, offer.Offer.Amount);
			}
		}
		if (isValue)
		{
			IEnumerable<AbstractModel> sameItem =
				item is EnchantmentModel ? copies.Select(x => (AbstractModel)x.Enchantment) : copies;
			foreach (AbstractModel c in sameItem.Where(c => c != null).Prepend(item).ToList())
			{
				group.ForEach(v => Store.Add(c, v, units));
			}
		}
		CardModel bought =
			item is EnchantmentModel ? player.Deck.Cards.FirstOrDefault(c => c.Enchantment == item) : item as CardModel;
		Redraw(copies.Prepend(bought).Where(c => c != null).ToHashSet());
		Log.Info($"Workshop: {item.Id.Entry} {key} {units:+0;-0} for {price} gold.");
		Changed?.Invoke();
		Effects.Bought(player, item);
		Bought?.Invoke(player, item);
	}

	/// <summary>
	/// The game redraws a card only after its own changes (upgrade, keyword, cost): redraw every card node showing the
	/// bought card or the fight's copies of it, in the hand, the deck screen and the pile screens.
	/// </summary>
	private static void Redraw(HashSet<CardModel> cards)
	{
		if (cards.Count == 0 || (Godot.Engine.GetMainLoop() as Godot.SceneTree)?.Root is not Godot.Node root)
		{
			return;
		}
		Stack<Godot.Node> nodes = new Stack<Godot.Node>();
		nodes.Push(root);
		while (nodes.Count > 0)
		{
			Godot.Node node = nodes.Pop();
			if (node is NCard { Model: CardModel model } card && cards.Contains(model))
			{
				card.UpdateVisuals(model.Pile?.Type ?? PileType.None, CardPreviewMode.Normal);
			}
			foreach (Godot.Node child in node.GetChildren())
			{
				nodes.Push(child);
			}
		}
	}

	/// <summary>Raised after any purchase is applied, so open screens refresh.</summary>
	public static event Action Changed;

	/// <summary>Raised after <see cref="Changed"/> with the buyer and the card, relic or enchantment bought on (for the Workshop's sparks).</summary>
	public static event Action<Player, AbstractModel> Bought;

	/// <summary>The synced action: networked console commands run as game actions in order on every player's game.</summary>
	public sealed class BuyCmd : AbstractConsoleCmd
	{
		public const string Name = "tinker-buy";
		public override string CmdName => Name;
		public override string Args => "<card|relic|cardenchant|enchant> <index:int> <key> <units:int>";
		public override string Description => "Tinker: applies a Workshop purchase.";

		// Networked (or co-op games apply it at different times and desync), not debug-only (or the run is marked as using debug tools).
		public override bool IsNetworked => true;
		public override bool DebugOnly => false;

		public override CmdResult Process(Player issuingPlayer, string[] args)
		{
			if (
				issuingPlayer == null
				|| args.Length != 4
				|| !int.TryParse(args[1], out int index)
				|| !int.TryParse(args[3], out int units)
			)
			{
				return new CmdResult(success: false, "Usage: " + Name + " " + Args);
			}
			return new CmdResult(Apply(issuingPlayer, args[0], index, args[2], units), success: true);
		}
	}
}

/// <summary>The settings menu (BaseLib, saved as Tinker.cfg). In co-op the host's settings and balance are used by everyone.</summary>
public sealed class Settings : SimpleModConfig
{
	[ConfigSection("Settings")]
	[ConfigSlider(5.0, 100.0, 5.0)]
	public static int GoldRate { get; set; } = 25;

	public static bool EnchantmentsEnabled { get; set; } = true;

	/// <summary>The host's settings in a co-op run, or null.</summary>
	public static HostMessage Host;

	/// <summary>The host's gold rate, enchantment switch and balance file, sent to everyone when a run starts and on request.</summary>
	public sealed class HostMessage : ICustomMessage, IPacketSerializable
	{
		public int Rate;
		public bool Enchantments;
		public string Balance = "";
		public bool Request;
		public bool ShouldBroadcast => true;

		public void Serialize(PacketWriter w)
		{
			w.WriteBool(Request);
			w.WriteInt(Rate);
			w.WriteBool(Enchantments);
			w.WriteString(Balance);
		}

		public void Deserialize(PacketReader r)
		{
			Request = r.ReadBool();
			Rate = r.ReadInt();
			Enchantments = r.ReadBool();
			Balance = r.ReadString();
		}

		public void HandleMessage(ulong senderId)
		{
			if (Request && IsHost)
			{
				Send();
			}
			else if (!Request && !IsHost)
			{
				Host = this;
				Catalog.Balance = Engine.Balance.Parse(Balance, Engine.Balance.Parse(Entry.DefaultBalance));
				Log.Info($"Using the host's settings (gold per upgrade {Rate}).");
			}
		}
	}

	private static bool IsHost => RunManager.Instance?.NetService?.Type == NetGameType.Host;

	private static void Send() =>
		CustomMessageWrapper.Send(
			new HostMessage
			{
				Rate = GoldRate,
				Enchantments = EnchantmentsEnabled,
				Balance = Entry.OverrideBalance ?? "{}",
			}
		);

	[HarmonyPatch(typeof(RunManager), "InitializeShared")]
	private static class StartPatch
	{
		private static void Postfix(RunManager __instance)
		{
			Host = null;
			Catalog.Balance = Entry.LocalBalance();
			NetGameType type = __instance.NetService?.Type ?? NetGameType.None;
			if (type == NetGameType.Host)
			{
				Send();
			}
			else if (type == NetGameType.Client)
			{
				CustomMessageWrapper.Send(new HostMessage { Request = true });
			}
		}
	}
}
