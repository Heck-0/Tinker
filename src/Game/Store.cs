using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BaseLib.Patches.Saves;
using HarmonyLib;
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
	private static readonly ConditionalWeakTable<AbstractModel, Dictionary<string, int>> Units = new ConditionalWeakTable<AbstractModel, Dictionary<string, int>>();
	/// <summary>The card that last applied each power: its upgrades decide the power's constants.</summary>
	private static readonly ConditionalWeakTable<PowerModel, CardModel> Sources = new ConditionalWeakTable<PowerModel, CardModel>();

	public const string SaveKey = "tinker";

	public static IReadOnlyDictionary<string, int> Of(AbstractModel model) => Units.TryGetValue(model, out Dictionary<string, int> u) ? u : new Dictionary<string, int>();

	public static void Register()
	{
		Action<string, PacketWriter> write = (s, w) => w.WriteString(s);
		Func<PacketReader, string> read = r => r.ReadString();
		bool ok = ExtendedSaveTypes.RegisterSavedValue<CardModel, string>(SaveKey, Save, Load, write, read)
			& ExtendedSaveTypes.RegisterSavedValue<RelicModel, string>(SaveKey, Save, Load, write, read)
			& ExtendedSaveTypes.RegisterSavedValue<EnchantmentModel, string>(SaveKey, Save, Load, write, read);
		if (!ok)
		{
			Log.Warn("BaseLib could not register every save; some upgrades won't be saved.");
		}
	}

	private static string Save(AbstractModel model) => Units.TryGetValue(model, out Dictionary<string, int> u) && u.Count > 0 ? string.Join(",", u.Select(p => p.Key + ":" + p.Value)) : null;

	/// <summary>Restores what was bought; anything the engine no longer offers is dropped.</summary>
	private static void Load(AbstractModel model, string saved)
	{
		Units.Remove(model);
		Dictionary<string, ValueDef> values = Catalog.ValuesOf(model).ToDictionary(v => v.Key);
		foreach (string part in (saved ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
		{
			int colon = part.LastIndexOf(':');
			if (colon > 0 && int.TryParse(part.Substring(colon + 1), out int units) && units > 0 && values.TryGetValue(part.Substring(0, colon), out ValueDef v))
			{
				Add(model, v, units);
			}
		}
	}

	/// <summary>Adds bought units to a value and writes the change into the item.</summary>
	public static void Add(AbstractModel model, ValueDef v, int units)
	{
		Dictionary<string, int> u = Units.GetValue(model, _ => new Dictionary<string, int>());
		u[v.Key] = (u.TryGetValue(v.Key, out int had) ? had : 0) + units;
		Write(model, v, units);
	}

	/// <summary>Moves a named value (and the display value that shows it) by <paramref name="units"/>.</summary>
	private static void Write(AbstractModel model, ValueDef v, int units)
	{
		DynamicVarSet vars = (model as CardModel)?.DynamicVars ?? (model as RelicModel)?.DynamicVars ?? (model as EnchantmentModel)?.DynamicVars;
		if (vars == null)
		{
			return;
		}
		decimal delta = units * v.Step * v.Sign;
		if (vars.TryGetValue(v.Key, out DynamicVar own) && v.Sites.Count == 0 && v.Key != "xhits")
		{
			own.BaseValue += delta;
		}
		if (v.PairedVar != null && v.PairedVar != v.Key && vars.TryGetValue(v.PairedVar, out DynamicVar shown))
		{
			shown.BaseValue += v.PairMode == 1 ? delta : delta * 100;
		}
		else if (v.PairedVar == v.Key && v.Sites.Count > 0 && vars.TryGetValue(v.Key, out DynamicVar display))
		{
			display.BaseValue += v.PairMode == 1 ? delta : delta * 100;
		}
		vars.RecalculateForUpgradeOrEnchant();
	}

	/// <summary>Writes every bought value into the item again (after the game rebuilt its values, e.g. a downgrade).</summary>
	public static void Rewrite(AbstractModel model)
	{
		foreach (ValueDef v in Catalog.ValuesOf(model).Where(v => Of(model).ContainsKey(v.Key)))
		{
			Write(model, v, Of(model)[v.Key]);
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
		return v == null ? original : v.After(units);
	}

	public static int ConstI(int original, object self, string key) => (int)Math.Round(Const(original, self, key));
	public static float ConstF(float original, object self, string key) => (float)Const((decimal)original, self, key);
	public static double ConstD(double original, object self, string key) => (double)Const((decimal)original, self, key);

	/// <summary>A multiplier row's argument times the bought multiplier (×1 + 0.25 per unit).</summary>
	public static decimal Mul(decimal amount, object self, string key) => amount * Const(1m, self, key);

	/// <summary>Extra hits bought on an X-cost attack, added where X sets the hit count.</summary>
	public static int XHits(int hits, object self) => hits + (self is CardModel c && Of(c).TryGetValue("xhits", out int u) ? u : 0);

	[HarmonyPatch(typeof(AbstractModel), nameof(AbstractModel.MutableClone))]
	private static class ClonePatch
	{
		private static void Postfix(AbstractModel __instance, AbstractModel __result)
		{
			if (Units.TryGetValue(__instance, out Dictionary<string, int> u))
			{
				Units.AddOrUpdate(__result, new Dictionary<string, int>(u));
			}
		}
	}

	[HarmonyPatch(typeof(CardModel), nameof(CardModel.DowngradeInternal))]
	private static class DowngradePatch
	{
		private static void Postfix(CardModel __instance) => Rewrite(__instance);
	}

	/// <summary>Remembers which card applied each power.</summary>
	[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Hooks.Hook), nameof(MegaCrit.Sts2.Core.Hooks.Hook.BeforePowerAmountChanged))]
	private static class SourcePatch
	{
		private static void Prefix(PowerModel power, CardModel cardSource)
		{
			if (power != null && cardSource != null)
			{
				Sources.AddOrUpdate(power, cardSource);
			}
		}
	}
}
