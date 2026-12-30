using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BaseLib.Patches.Saves;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using Tinker.Engine;

namespace Tinker.Game;

/// <summary>
/// What's been bought on each card, relic and enchantment: units per value, saved as one BaseLib string per item
/// ("key:units,key:units"). Named values are written into the item's DynamicVars; constants are read through
/// <see cref="Const"/> by the patched code.
/// </summary>
public static class Store
{
	private static readonly ConditionalWeakTable<AbstractModel, Dictionary<string, int>> Units =
		new ConditionalWeakTable<AbstractModel, Dictionary<string, int>>();

	/// <summary>The card that last applied each power: its upgrades decide the power's constants.</summary>
	private static readonly ConditionalWeakTable<PowerModel, CardModel> Sources =
		new ConditionalWeakTable<PowerModel, CardModel>();

	public const string SaveKey = "tinker";

	/// <summary>The key of a card's energy cost value (each unit lowers the cost by 1, down to 0).</summary>
	public const string CostKey = "cost";

	public static IReadOnlyDictionary<string, int> Of(AbstractModel model) =>
		Units.TryGetValue(model, out Dictionary<string, int> u) ? u : new Dictionary<string, int>();

	/// <summary>The key of a card's star cost value (each unit lowers it by 1, down to 0, like the energy cost).</summary>
	public const string StarCostKey = "stars";

	/// <summary>The energy or star cost value.</summary>
	public static bool IsCost(string key) => key is CostKey or StarCostKey;

	/// <summary>The card's energy cost before this turn's or this combat's changes; null for an X cost.</summary>
	public static int? CostOf(CardModel card) =>
		card == null || card.EnergyCost.CostsX ? null : card.EnergyCost.GetWithModifiers(CostModifiers.None);

	/// <summary>The card's star cost before this turn's or this combat's changes; null for an X cost or none.</summary>
	public static int? StarCostOf(CardModel card) =>
		card == null || card.HasStarCostX || card.BaseStarCost < 0 ? null : card.BaseStarCost;

	/// <summary>The card's energy (<see cref="CostKey"/>) or star (<see cref="StarCostKey"/>) cost.</summary>
	public static int? CostOf(CardModel card, string key) => key == StarCostKey ? StarCostOf(card) : CostOf(card);

	private static void SetCost(CardModel card, string key, int cost)
	{
		if (key == StarCostKey)
		{
			SetStarCost(card, Math.Max(0, cost));
		}
		else
		{
			card.EnergyCost.SetCustomBaseCost(Math.Max(0, cost));
		}
	}

	private static readonly Action<CardModel, int> SetStarCost = AccessTools.MethodDelegate<Action<CardModel, int>>(
		AccessTools.PropertySetter(typeof(CardModel), nameof(CardModel.BaseStarCost))
	);

	/// <summary>
	/// How many more units the item can take of <paramref name="v"/>, the usual way or (<paramref name="direction"/> -1,
	/// two-way values only) the other way: the energy cost stops at 0, any other value at its limits.
	/// </summary>
	public static int Room(AbstractModel model, ValueDef v, int direction = 1)
	{
		if (IsCost(v.Key))
		{
			// The cost goes down one unit at a time, to 0.
			return direction > 0 && CostOf(model as CardModel, v.Key) is int cost ? Math.Max(0, cost) : 0;
		}
		int have = Of(model).TryGetValue(v.Key, out int units) ? units : 0;
		return v.Room(have, direction);
	}

	/// <summary>The card as it is now runs the code the value is in (True Grit's random Exhaust is gone once upgraded).</summary>
	public static bool InUse(AbstractModel model, ValueDef v) =>
		v.Form == Form.Both || (v.Form == Form.Upgraded) == ((model as CardModel)?.IsUpgraded ?? false);

	/// <summary>Which item a DynamicVarSet belongs to, for items with upgrades (an empty set can't say).</summary>
	private static readonly ConditionalWeakTable<DynamicVarSet, AbstractModel> VarSets =
		new ConditionalWeakTable<DynamicVarSet, AbstractModel>();

	public static AbstractModel OwnerOf(DynamicVarSet vars) =>
		VarSets.TryGetValue(vars, out AbstractModel model) ? model : null;

	private static void Track(AbstractModel model)
	{
		if (Catalog.DynamicVarsOf(model) is DynamicVarSet vars)
		{
			VarSets.AddOrUpdate(vars, model);
		}
	}

	private static void Set(AbstractModel model, string key, int units)
	{
		Track(model);
		Dictionary<string, int> u = Units.GetValue(model, _ => new Dictionary<string, int>());
		if (units != 0)
		{
			u[key] = units;
		}
		else
		{
			u.Remove(key);
		}
	}

	public static void Register()
	{
		Action<string, PacketWriter> write = (s, w) => w.WriteString(s);
		Func<PacketReader, string> read = r => r.ReadString();
		bool ok =
			ExtendedSaveTypes.RegisterSavedValue<CardModel, string>(SaveKey, Save, Load, write, read)
			& ExtendedSaveTypes.RegisterSavedValue<RelicModel, string>(SaveKey, Save, Load, write, read)
			& ExtendedSaveTypes.RegisterSavedValue<EnchantmentModel, string>(SaveKey, Save, Load, write, read);
		if (!ok)
		{
			Log.Warn("BaseLib could not register every save; some upgrades won't be saved.");
		}
	}

	/// <summary>Saved as "key:units"; a two-way value bought the other way has negative units.</summary>
	private static string Save(AbstractModel model) =>
		Units.TryGetValue(model, out Dictionary<string, int> u) && u.Count > 0
			? string.Join(",", u.Select(p => p.Key + ":" + p.Value))
			: null;

	/// <summary>Restores what was bought; anything the engine no longer offers is dropped.</summary>
	private static void Load(AbstractModel model, string saved)
	{
		Units.Remove(model);
		Dictionary<string, ValueDef> values = Catalog.ValuesOf(model).ToDictionary(v => v.Key);
		foreach (string part in (saved ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
		{
			int colon = part.LastIndexOf(':');
			if (
				colon > 0
				&& int.TryParse(part.Substring(colon + 1), out int units)
				&& units != 0
				&& values.TryGetValue(part.Substring(0, colon), out ValueDef v)
			)
			{
				Add(model, v, units);
			}
		}
	}

	/// <summary>Adds bought units to a value (below 0: a two-way value the other way) and writes the change into the item.</summary>
	public static void Add(AbstractModel model, ValueDef v, int units)
	{
		units = units > 0 ? Math.Min(units, Room(model, v)) : -Math.Min(-units, Room(model, v, -1));
		if (units == 0)
		{
			return;
		}
		Set(model, v.Key, (Of(model).TryGetValue(v.Key, out int had) ? had : 0) + units);
		Write(model, v, units);
	}

	/// <summary>Moves a named value (and the display value that shows it) by <paramref name="units"/>.</summary>
	private static void Write(AbstractModel model, ValueDef v, int units)
	{
		if (IsCost(v.Key))
		{
			if (model is CardModel card && CostOf(card, v.Key) is int cost)
			{
				SetCost(card, v.Key, cost - units);
			}
			return;
		}
		DynamicVarSet vars = Catalog.DynamicVarsOf(model);
		if (vars == null)
		{
			return;
		}
		decimal delta = units * v.Step * v.Sign;
		if (vars.TryGetValue(v.Key, out DynamicVar own) && v.Sites.Count == 0)
		{
			own.BaseValue += delta;
		}
		// The display var that shows it (for a constant, its own var may be that display).
		if (
			v.PairedVar != null
			&& (v.PairedVar != v.Key || v.Sites.Count > 0)
			&& vars.TryGetValue(v.PairedVar, out DynamicVar shown)
		)
		{
			shown.BaseValue += v.PairMode == 1 ? delta : delta * 100;
		}
		vars.RecalculateForUpgradeOrEnchant();
		if (v.Refresh)
		{
			Refresh(model, v);
		}
	}

	/// <summary>Runs the method that holds the constant again (directions table "refresh"): it rebuilds a value from it, e.g. a card's Block from its base.</summary>
	private static void Refresh(AbstractModel model, ValueDef v)
	{
		foreach (Site s in v.Sites)
		{
			if (
				Catalog.Bodies.TryGetValue((s.Code, s.Method, s.Owner), out MethodBase m)
				&& m is MethodInfo method
				&& !method.IsStatic
				&& method.GetParameters().Length == 0
				&& method.DeclaringType != null
				&& method.DeclaringType.IsInstanceOfType(model)
			)
			{
				try
				{
					method.Invoke(model, null);
				}
				catch (Exception ex)
				{
					Log.Warn(
						$"Could not refresh {model.GetType().Name}.{method.Name}: {ex.GetBaseException().Message}"
					);
				}
			}
		}
	}

	/// <summary>Writes every bought value into the item again (after the game rebuilt its values, e.g. a downgrade).</summary>
	public static void Rewrite(AbstractModel model)
	{
		foreach (ValueDef v in Catalog.ValuesOf(model).Where(v => Of(model).ContainsKey(v.Key)).ToList())
		{
			int units = Of(model)[v.Key];
			if (IsCost(v.Key))
			{
				// The rebuilt cost may be lower than the discount bought on it.
				units = Math.Min(units, Room(model, v));
				Set(model, v.Key, units);
			}
			Write(model, v, units);
		}
	}

	/// <summary>Called by patched code in place of a constant: the constant moved by the units bought on its item.</summary>
	public static decimal Const(decimal original, object self, string key)
	{
		AbstractModel model = self as AbstractModel;
		if (self is PowerModel power)
		{
			model = Sources.TryGetValue(power, out CardModel card) ? card : null;
		}
		if (model == null || !Of(model).TryGetValue(key, out int units))
		{
			return original;
		}
		ValueDef v = Catalog.ValuesOf(model).FirstOrDefault(x => x.Key == key);
		if (v == null)
		{
			return original;
		}
		// Each place keeps its distance from the value's size (Pen Nib checks 9 of 10: N-1 of N; Pael's Growth
		// previews 1 of Clone 4). Multiplier rows and call values pass 1 and have no places: they take the value.
		return v.Sites.Count > 0 ? original + v.After(units) - v.Base : v.After(units);
	}

	public static int ConstI(int original, object self, string key) => (int)Math.Round(Const(original, self, key));

	public static float ConstF(float original, object self, string key) => (float)Const((decimal)original, self, key);

	public static double ConstD(double original, object self, string key) =>
		(double)Const((decimal)original, self, key);

	/// <summary>A multiplier row's argument times the bought multiplier (×1 + 0.25 per unit); also self HP loss (×1 → ×0).</summary>
	public static decimal Mul(decimal amount, object self, string key) => amount * Const(1m, self, key);

	/// <summary>The same for an int; also a card's change to its own cost (a discount ×2, ×3..., a surcharge ×0).</summary>
	public static int MulI(int amount, object self, string key) => (int)Math.Round(amount * Const(1m, self, key));

	/// <summary>A count lowered by the units bought (Prepared's discard), not below 0.</summary>
	public static int LessI(int count, object self, string key) =>
		Math.Max(0, count - (int)Math.Round(1m - Const(1m, self, key)));

	/// <summary>A power the card applies for the first time takes the card's bought values for its own vars (a counter's start).</summary>
	private static void StartVars(PowerModel power, CardModel card)
	{
		foreach (
			ValueDef v in Catalog
				.ValuesOf(card)
				.Where(v =>
					v.PowerVar != null && v.PowerVar.StartsWith(power.GetType().Name + ".", StringComparison.Ordinal)
				)
		)
		{
			if (!Of(card).TryGetValue(v.Key, out int units) || units == 0)
			{
				continue;
			}
			try
			{
				power.DynamicVars[v.PowerVar.Substring(v.PowerVar.IndexOf('.') + 1)].BaseValue = v.After(units);
			}
			catch (Exception ex)
			{
				Log.Warn($"Could not set {v.PowerVar} from {card.Id.Entry}: {ex.GetBaseException().Message}");
			}
		}
		foreach (ValueDef v in Catalog.ValuesOf(card).Where(v => v.Sites.Count > 0))
		{
			if (Of(card).TryGetValue(v.Key, out int units) && units != 0)
			{
				StartCounter(power, card, v, v.After(units));
			}
		}
	}

	private static readonly AccessTools.FieldRef<PowerModel, object> InternalData = AccessTools.FieldRefAccess<
		PowerModel,
		object
	>("_internalData");

	/// <summary>
	/// What the patched code can't reach, because the power doesn't run it: a field its private data sets in its
	/// constructor (Automation's cardsLeft = 10), and the vars only its tooltip reads (the quantity's ShownVars:
	/// Automation's BaseCards, Orbit's Energy, Pale Blue Dot's CardPlay). Both take the card's bought value.
	/// </summary>
	private static void StartCounter(PowerModel power, CardModel card, ValueDef v, decimal after)
	{
		if (!v.Sites.Any(s => s.Code == power.GetType().Name))
		{
			return;
		}
		try
		{
			object data = InternalData(power);
			foreach (Site s in v.Sites.Where(s => s.Code == power.GetType().Name))
			{
				if (
					Catalog.Bodies.GetValueOrDefault((s.Code, s.Method, s.Owner)) is not ConstructorInfo ctor
					|| data == null
					|| ctor.DeclaringType != data.GetType()
				)
				{
					continue;
				}
				List<Instr> body = Catalog.Convert(ctor);
				List<int> ends = Enumerable.Range(0, body.Count).Where(i => Il.IsConstEnd(body, i)).ToList();
				if (s.Index < ends.Count && ends[s.Index] + 1 < body.Count && body[ends[s.Index] + 1].Op == "stfld")
				{
					// The place keeps its distance from the quantity's size, like the patched ones (Store.Const).
					decimal original = Il.ConstValue(body, ends[s.Index]) ?? v.Base;
					FieldInfo f = AccessTools.Field(data.GetType(), body[ends[s.Index] + 1].Str);
					f?.SetValue(data, System.Convert.ChangeType(original + after - v.Base, f.FieldType));
				}
			}
			foreach (string name in v.ShownVars)
			{
				if (power.DynamicVars.TryGetValue(name, out DynamicVar shown))
				{
					shown.BaseValue = after;
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"Could not start {power.GetType().Name} from {card.Id.Entry}: {ex.GetBaseException().Message}");
		}
	}

	[HarmonyPatch(typeof(AbstractModel), nameof(AbstractModel.MutableClone))]
	private static class ClonePatch
	{
		private static void Postfix(AbstractModel __instance, AbstractModel __result)
		{
			if (Units.TryGetValue(__instance, out Dictionary<string, int> u))
			{
				Units.AddOrUpdate(__result, new Dictionary<string, int>(u));
				Track(__result);
			}
		}
	}

	/// <summary>
	/// The game's own upgrade changes the cost from the unbought one: the discount comes off before it and goes back on
	/// after, no more than the new cost.
	/// </summary>
	[HarmonyPatch(typeof(CardModel), "UpgradeInternal")]
	private static class UpgradeCostPatch
	{
		private static readonly string[] Keys = { CostKey, StarCostKey };

		private static void Prefix(CardModel __instance, out int[] __state)
		{
			__state = Keys.Select(k => Of(__instance).TryGetValue(k, out int units) ? units : 0).ToArray();
			for (int i = 0; i < Keys.Length; i++)
			{
				if (__state[i] > 0 && CostOf(__instance, Keys[i]) is int cost)
				{
					SetCost(__instance, Keys[i], cost + __state[i]);
				}
			}
		}

		private static void Postfix(CardModel __instance, int[] __state)
		{
			for (int i = 0; i < Keys.Length; i++)
			{
				if (__state[i] > 0 && CostOf(__instance, Keys[i]) is int cost)
				{
					int units = Math.Min(__state[i], cost);
					Set(__instance, Keys[i], units);
					SetCost(__instance, Keys[i], cost - units);
				}
			}
		}
	}

	[HarmonyPatch(typeof(CardModel), nameof(CardModel.DowngradeInternal))]
	private static class DowngradePatch
	{
		private static void Postfix(CardModel __instance) => Rewrite(__instance);
	}

	/// <summary>Remembers which card applied each power.</summary>
	[HarmonyPatch(
		typeof(MegaCrit.Sts2.Core.Hooks.Hook),
		nameof(MegaCrit.Sts2.Core.Hooks.Hook.BeforePowerAmountChanged)
	)]
	private static class SourcePatch
	{
		private static void Prefix(PowerModel power, CardModel cardSource)
		{
			if (power != null && cardSource != null)
			{
				bool first = !Sources.TryGetValue(power, out _);
				Sources.AddOrUpdate(power, cardSource);
				if (first)
				{
					StartVars(power, cardSource);
				}
			}
		}
	}
}
