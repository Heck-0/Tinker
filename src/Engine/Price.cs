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

	public Curve For(string kind) => Kinds.TryGetValue(kind, out Curve c) ? c : Kinds.TryGetValue("generic", out c) ? c : new Curve(1.05, 1.1, 3);

	/// <summary>Reads balance.jsonc text; <paramref name="over"/> (the copy next to the DLL) replaces any entry it has.</summary>
	public static Balance Parse(string text, Balance over = null)
	{
		Balance b = over ?? new Balance();
		JsonNode root = JsonNode.Parse(text, null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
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
/// strain = what the item's other upgraded values would cost alone, summed, × strainFactor. A purchase pays total
/// after − total before, so buying +4 at once costs the same as +1 four times.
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
		bool fraction = v.Step < 1;
		return fraction ? ((double)Math.Abs((v.Base - 1) * 100), (double)v.Step * 100) : ((double)Math.Abs(v.Base), (double)v.Step);
	}

	public static double Risk(Curve c, double amount, double baseValue) => c.Weight * Math.Pow(amount / Math.Max(Math.Abs(baseValue), c.Floor), c.CurveExp);

	private static double RiskOf(ValueDef v, int units, int hits, Balance b)
	{
		(double baseValue, double unit) = Scale(v);
		return units <= 0 ? 0 : Risk(b.For(v.Kind), units * unit * Math.Max(1, v.Kind == "damage" ? hits : 1), baseValue);
	}

	/// <summary>Total gold for an exponent; int.MaxValue when it overflows.</summary>
	public static int Gold(double exponent, int rate)
	{
		double gold = rate * Math.Exp(exponent);
		return gold < int.MaxValue ? Math.Max(1, (int)Math.Round(gold, MidpointRounding.AwayFromZero)) : int.MaxValue;
	}

	/// <summary>
	/// The price of buying <paramref name="buy"/> more units of <paramref name="value"/>, given every value's units
	/// already bought on the item (<paramref name="owned"/>) and the attack's hit count.
	/// </summary>
	public static int Of(ValueDef value, int buy, IReadOnlyList<ValueDef> all, IReadOnlyDictionary<string, int> owned, int hits, Balance b, int rate)
	{
		int have = owned.TryGetValue(value.Key, out int h) ? h : 0;
		double strain = all.Where(o => o.Key != value.Key && owned.ContainsKey(o.Key)).Sum(o => RiskOf(o, owned[o.Key], hits, b)) * b.StrainFactor;
		int after = Gold(RiskOf(value, have + buy, hits, b) + strain, rate);
		int before = have == 0 ? 0 : Gold(RiskOf(value, have, hits, b) + strain, rate);
		return after == int.MaxValue ? int.MaxValue : Math.Max(1, after - before);
	}
}
