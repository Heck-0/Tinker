using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tinker.Engine;

/// <summary>A price kind's curve: weight, curve (how steeply it climbs) and floor (smallest base value it's measured against).</summary>
public readonly record struct Curve(double Weight, double CurveExp, double Floor);

/// <summary>An enchantment the Workshop sells: price in gold and the amount it comes with.</summary>
public readonly record struct ShopEnchantment(int Price, int Amount);

/// <summary>balance.jsonc: price kinds, strain, enchantments, and the measured kind exceptions.</summary>
public sealed class Balance
{
	public double StrainFactor = 0.8;
	public Dictionary<string, Curve> Kinds = new Dictionary<string, Curve>();
	public Dictionary<string, ShopEnchantment> Enchantments = new Dictionary<string, ShopEnchantment>();
	public Dictionary<string, string> Exceptions = new Dictionary<string, string>();

	public Curve For(string kind) =>
		Kinds.TryGetValue(kind, out Curve c) ? c
		: Kinds.TryGetValue("generic", out c) ? c
		: new Curve(1.05, 1.1, 3);

	/// <summary>Reads balance.jsonc text; <paramref name="over"/> (the copy next to the DLL) replaces any entry it has.</summary>
	public static Balance Parse(string text, Balance over = null)
	{
		Balance b = over ?? new Balance();
		JsonNode root = JsonNode.Parse(
			text,
			null,
			new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }
		);
		if (root?["strainFactor"] is JsonNode s)
		{
			b.StrainFactor = (double)s;
		}
		foreach (var (name, k) in (root?["kinds"] as JsonObject) ?? new JsonObject())
		{
			b.Kinds[name] = new Curve((double)k["weight"], (double)k["curve"], (double)k["floor"]);
		}
		foreach (var (name, e) in (root?["enchantments"] as JsonObject) ?? new JsonObject())
		{
			b.Enchantments[name] = new ShopEnchantment((int)e["price"], (int)e["amount"]);
		}
		foreach (var (name, e) in (root?["exceptions"] as JsonObject) ?? new JsonObject())
		{
			b.Exceptions[name] = (string)e;
		}
		return b;
	}
}

/// <summary>
/// The Workshop price. A value's total = rate × e^(weight × ratio^curve + strain), ratio = units × hits / max(|base|, floor),
/// strain = what the item's other upgraded values would cost alone, summed, × strainFactor. Each unit costs the total's
/// rise for it, but never less than the unit before it: the first unit pays the whole total from nothing (about the
/// rate), so without that floor every later unit would only pay the curve's small rise (+1 damage on a 27-damage
/// card: 78 gold, then 2 each). Buying +4 at once costs the same as +1 four times.
/// </summary>
public static class Price
{
	/// <summary>The value's size and one unit's size on one scale: percentage points for fractions, display units for a paired value.</summary>
	public static (double Base, double Unit) Scale(ValueDef v)
	{
		if (v.PairMode == -100 || v.PairMode == 100)
		{
			return ((double)Math.Abs(v.PairMode == -100 ? (v.Base - 1) * 100 : v.Base * 100), 1);
		}
		// Measured from the value with no effect: the directions table's, else 1 for a fraction (a multiplier), else 0.
		bool fraction = v.Step < 1;
		decimal size = Math.Abs(v.Base - (v.Neutral ?? (fraction ? 1m : 0m)));
		return fraction ? ((double)size * 100, (double)v.Step * 100) : ((double)size, (double)v.Step);
	}

	public static double Risk(Curve c, double amount, double baseValue) =>
		c.Weight * Math.Pow(amount / Math.Max(Math.Abs(baseValue), c.Floor), c.CurveExp);

	private static double RiskOf(ValueDef v, int units, int hits, Balance b)
	{
		(double baseValue, double unit) = Scale(v);
		// A two-way value bought the other way (units below 0) is priced by its size the same way.
		units = Math.Abs(units);
		return units == 0
			? 0
			: Risk(b.For(v.Kind), units * unit * Math.Max(1, v.Kind == "damage" ? hits : 1), baseValue);
	}

	/// <summary>Total gold for an exponent; int.MaxValue when it overflows.</summary>
	public static int Gold(double exponent, int rate)
	{
		double gold = rate * Math.Exp(exponent);
		return gold < int.MaxValue ? Math.Max(1, (int)Math.Round(gold, MidpointRounding.AwayFromZero)) : int.MaxValue;
	}

	/// <summary>
	/// The price of buying <paramref name="buy"/> more units of <paramref name="value"/>, given every value's units
	/// already bought on the item (<paramref name="owned"/>) and the attack's hit count. A two-way value's
	/// <paramref name="buy"/> can be below 0 (the other way): going back toward 0 costs the minimum (1 gold, no
	/// refund), and past 0 it's priced from 0.
	/// </summary>
	public static int Of(
		ValueDef value,
		int buy,
		IReadOnlyList<ValueDef> all,
		IReadOnlyDictionary<string, int> owned,
		int hits,
		Balance b,
		int rate
	)
	{
		int have = owned.TryGetValue(value.Key, out int h) ? h : 0;
		int to = have + buy;
		int from = Math.Sign(to) == Math.Sign(have) ? have : 0;
		if (Math.Abs(to) <= Math.Abs(from))
		{
			return 1;
		}
		double strain =
			all.Where(o => o.Key != value.Key && owned.ContainsKey(o.Key)).Sum(o => RiskOf(o, owned[o.Key], hits, b))
			* b.StrainFactor;
		int Total(int units) => units == 0 ? 0 : Gold(RiskOf(value, units, hits, b) + strain, rate);
		// Unit k costs Total(k) − Total(k − 1), at least what unit k − 1 cost: from the first unit on, that floor is Total(1).
		int first = Total(1);
		if (first == int.MaxValue)
		{
			return int.MaxValue;
		}
		long price = 0;
		int floor = first,
			before = first;
		for (int k = 2; k <= Math.Abs(from); k++)
		{
			int total = Total(k);
			if (total == int.MaxValue)
			{
				return int.MaxValue;
			}
			floor = Math.Max(floor, total - before);
			before = total;
		}
		for (int k = Math.Abs(from) + 1; k <= Math.Abs(to); k++)
		{
			int total = Total(k);
			if (total == int.MaxValue)
			{
				return int.MaxValue;
			}
			int unit = k == 1 ? first : Math.Max(floor, total - before);
			floor = unit;
			before = total;
			price += unit;
			if (price >= int.MaxValue)
			{
				return int.MaxValue;
			}
		}
		return Math.Max(1, (int)price);
	}
}
