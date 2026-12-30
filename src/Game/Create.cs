using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Factories;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using Tinker.Engine;

namespace Tinker.Game;

/// <summary>
/// Call values (see <see cref="ValueDef.Make"/>): the patched code calls these in place of the game's call. Creation:
/// bought units make that many more of the same kind, and a status lowered to 0 isn't added. Auto-plays, channels,
/// evokes and passives happen once more per unit; picks to upgrade are asked for again; a random Exhaust bought down
/// to 0 doesn't happen.
/// </summary>
public static class Create
{
	/// <summary>Extra times bought (value after − 1; −1 when a "1" was bought down to 0).</summary>
	private static int Extra(object self, string key) => (int)Math.Round(Store.Const(1m, self, key)) - 1;

	private static ValueDef Value(object self, string key) =>
		self is AbstractModel m ? Catalog.ValuesOf(m).FirstOrDefault(v => v.Key == key) : null;

	/// <summary>In place of CardCmd.AutoPlay: the card is played again, or for a random pick, another card is picked the same way.</summary>
	public static async Task Play(
		PlayerChoiceContext choiceContext,
		CardModel card,
		Creature target,
		AutoPlayType type,
		bool skipXCapture,
		bool skipCardPileVisuals,
		object self,
		string key
	)
	{
		await CardCmd.AutoPlay(choiceContext, card, target, type, skipXCapture, skipCardPileVisuals);
		int extra = Extra(self, key);
		ValueDef v = extra > 0 ? Value(self, key) : null;
		for (int i = 0; i < extra && card != null; i++)
		{
			if (v?.Make == "autoplay:pick")
			{
				Player owner = card.Owner;
				Func<CardModel, bool> filter = v.FilterMethod == null ? _ => true : Filter(self, v) ?? (_ => true);
				List<CardModel> options = ((PileType)v.Pile).GetPile(owner).Cards.Where(filter).ToList();
				if (options.Count == 0)
				{
					break;
				}
				await CardCmd.AutoPlay(
					choiceContext,
					owner.RunState.Rng.CombatCardSelection.NextItem(options),
					target,
					type,
					skipXCapture,
					skipCardPileVisuals
				);
			}
			else
			{
				if (card.Pile == null)
				{
					break;
				}
				await CardCmd.AutoPlay(choiceContext, card, target, type, skipXCapture, skipCardPileVisuals);
			}
		}
	}

	/// <summary>The call once, and once more per extra unit bought.</summary>
	private static async Task Again(object self, string key, Func<Task> call)
	{
		for (int i = Math.Max(0, Extra(self, key)); i >= 0; i--)
		{
			await call();
		}
	}

	/// <summary>In place of OrbCmd.Channel&lt;T&gt;: more of the same orb.</summary>
	public static Task Channel<T>(PlayerChoiceContext choiceContext, Player player, object self, string key)
		where T : OrbModel => Again(self, key, () => OrbCmd.Channel<T>(choiceContext, player));

	/// <summary>In place of OrbCmd.EvokeNext when it leaves the orb in place: evoke it again.</summary>
	public static Task Evoke(PlayerChoiceContext choiceContext, Player player, bool dequeue, object self, string key) =>
		Again(self, key, () => OrbCmd.EvokeNext(choiceContext, player, dequeue));

	/// <summary>In place of OrbCmd.Passive: trigger it again.</summary>
	public static Task Passive(
		PlayerChoiceContext choiceContext,
		OrbModel orb,
		Creature target,
		bool countAffectedByHooks,
		object self,
		string key
	) => Again(self, key, () => OrbCmd.Passive(choiceContext, orb, target, countAffectedByHooks));

	/// <summary>In place of CardSelectCmd.FromHandForUpgrade: each pick but the last is upgraded here; the card upgrades the last.</summary>
	public static async Task<CardModel> UpgradePick(
		PlayerChoiceContext context,
		Player player,
		AbstractModel source,
		object self,
		string key
	)
	{
		CardModel picked = await CardSelectCmd.FromHandForUpgrade(context, player, source);
		for (int i = Extra(self, key); i > 0 && picked != null; i--)
		{
			CardCmd.Upgrade(picked);
			picked = await CardSelectCmd.FromHandForUpgrade(context, player, source);
		}
		return picked;
	}

	/// <summary>The cards picked for each item's running code that it hasn't used yet (<see cref="PickBlock"/>).</summary>
	private static readonly ConditionalWeakTable<object, Queue<CardModel>> Picked =
		new ConditionalWeakTable<object, Queue<CardModel>>();

	/// <summary>In place of FirstOrDefault on the cards picked: the first, keeping the rest for <see cref="NextPick"/>.</summary>
	public static CardModel FirstPick(IEnumerable<CardModel> cards, object self)
	{
		Queue<CardModel> rest = new Queue<CardModel>(cards);
		CardModel first = rest.Count > 0 ? rest.Dequeue() : null;
		if (self != null)
		{
			Picked.AddOrUpdate(self, rest);
		}
		return first;
	}

	/// <summary>The next card picked, or null: one that left the fight or the deck meanwhile is passed over.</summary>
	public static CardModel NextPick(object self)
	{
		if (self != null && Picked.TryGetValue(self, out Queue<CardModel> rest))
		{
			while (rest.Count > 0)
			{
				CardModel next = rest.Dequeue();
				if (next?.Pile != null)
				{
					return next;
				}
			}
		}
		return null;
	}

	/// <summary>In place of a random CardCmd.Exhaust: none when bought down to 0.</summary>
	public static Task<CardPileAddResult?> Exhaust(
		PlayerChoiceContext choiceContext,
		CardModel card,
		bool causedByEthereal,
		bool skipVisuals,
		object self,
		string key
	) =>
		Extra(self, key) < 0
			? Task.FromResult<CardPileAddResult?>(null)
			: CardCmd.Exhaust(choiceContext, card, causedByEthereal, skipVisuals);

	private static (ValueDef Value, int Units) Bought(object self, string key)
	{
		AbstractModel model = self as AbstractModel;
		if (model == null || !Store.Of(model).TryGetValue(key, out int units) || units == 0)
		{
			return (null, 0);
		}
		return (Catalog.ValuesOf(model).FirstOrDefault(v => v.Key == key), units);
	}

	/// <summary>In place of CardPileCmd.AddGeneratedCardToCombat.</summary>
	public static async Task<CardPileAddResult> Card(
		CardModel card,
		PileType newPileType,
		Player creator,
		CardPilePosition position,
		object self,
		string key
	)
	{
		(ValueDef v, int units) = Bought(self, key);
		if (v != null && v.Make == "status")
		{
			// Lowered to 0: the status is never added (it was only created, so take it out of the fight again).
			try
			{
				card.RemoveFromState();
			}
			catch (Exception ex)
			{
				Log.Warn($"Could not drop the skipped {card.Id.Entry}: {ex.GetBaseException().Message}");
			}
			return new CardPileAddResult { success = false, cardAdded = card };
		}
		CardPileAddResult result = await CardPileCmd.AddGeneratedCardToCombat(card, newPileType, creator, position);
		if (v == null || units <= 0)
		{
			return result;
		}
		foreach (CardModel extra in Extras(card, creator, v, units, self))
		{
			await CardPileCmd.AddGeneratedCardToCombat(extra, newPileType, creator, position);
		}
		return result;
	}

	/// <summary>
	/// More of what was made: copies, or random cards from the same pool that pass the card's own filter (any card when
	/// it has none; of the same type if its filter can't be called), set up like the first.
	/// </summary>
	private static List<CardModel> Extras(CardModel made, Player creator, ValueDef v, int units, object self)
	{
		string make = v.Make;
		if (make == "copy")
		{
			return Enumerable.Range(0, units).Select(_ => made.CreateClone()).ToList();
		}
		Player owner = made.Owner ?? creator;
		Func<CardModel, bool> filter =
			v.FilterMethod == null ? _ => true : Filter(self, v) ?? (c => c.Type == made.Type);
		IEnumerable<CardModel> pool = made
			.Pool.GetUnlockedCards(owner.UnlockState, owner.RunState.CardMultiplayerConstraint)
			.Where(c => c.Id != made.Id && filter(c));
		List<CardModel> extras = CardFactory
			.GetDistinctForCombat(owner, pool, units, owner.RunState.Rng.CombatCardGeneration)
			.ToList();
		foreach (CardModel c in extras)
		{
			if (made.IsUpgraded && c.IsUpgradable)
			{
				CardCmd.Upgrade(c);
			}
			if (make == "random:turn")
			{
				c.SetToFreeThisTurn();
			}
			else if (make == "random:combat")
			{
				c.SetToFreeThisCombat();
			}
		}
		return extras;
	}

	private static readonly Dictionary<(Type, string, string), Func<CardModel, bool>> Filters =
		new Dictionary<(Type, string, string), Func<CardModel, bool>>();

	/// <summary>
	/// The card's own filter (a lambda in a compiler-made "&lt;&gt;c" class, which captures nothing), or null if it isn't
	/// one: then extras are of the same type.
	/// </summary>
	private static Func<CardModel, bool> Filter(object self, ValueDef v)
	{
		if (self == null || v.FilterMethod == null)
		{
			return null;
		}
		(Type, string, string) key = (self.GetType(), v.FilterClass, v.FilterMethod);
		if (!Filters.TryGetValue(key, out Func<CardModel, bool> filter))
		{
			const BindingFlags any =
				BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
			Type holder = null;
			for (Type t = self.GetType(); t != null && holder == null; t = t.BaseType)
			{
				holder = t.GetNestedType(v.FilterClass, BindingFlags.NonPublic | BindingFlags.Public);
			}
			MethodInfo m = holder?.GetMethod(v.FilterMethod, any, null, new[] { typeof(CardModel) }, null);
			object instance = holder?.GetField("<>9", any)?.GetValue(null);
			if (m != null && m.ReturnType == typeof(bool) && (m.IsStatic || instance != null))
			{
				filter = c =>
				{
					try
					{
						return (bool)m.Invoke(m.IsStatic ? null : instance, new object[] { c });
					}
					catch (Exception)
					{
						return false;
					}
				};
			}
			else
			{
				Log.Warn(
					$"{self.GetType().Name}: its card filter {v.FilterClass}.{v.FilterMethod} can't be used; extras are of the same type."
				);
			}
			Filters[key] = filter;
		}
		return filter;
	}

	/// <summary>In place of PotionCmd.TryToProcure(potion, player, slotIndex): more random potions, while there's room.</summary>
	public static async Task<PotionProcureResult> Potion(
		PotionModel potion,
		Player player,
		int slotIndex,
		object self,
		string key
	)
	{
		PotionProcureResult first = await PotionCmd.TryToProcure(potion, player, slotIndex);
		(ValueDef v, int units) = Bought(self, key);
		if (!first.success || v == null || units <= 0)
		{
			return first;
		}
		for (int i = 0; i < units; i++)
		{
			PotionModel extra =
				v.Make == "potion:out"
					? PotionFactory.CreateRandomPotionOutOfCombat(player, player.PlayerRng.NonCombatGeneration)
					: PotionFactory.CreateRandomPotionInCombat(player, player.RunState.Rng.CombatPotionGeneration);
			if (!(await PotionCmd.TryToProcure(extra.ToMutable(), player)).success)
			{
				break;
			}
		}
		return first;
	}
}
