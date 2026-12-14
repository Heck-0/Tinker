using System;
using System.Collections.Generic;
using System.Linq;

namespace Tinker.Engine;

/// <summary>One upgradable value of an item.</summary>
public sealed class ValueDef
{
	/// <summary>Saved key: a var's name, "c:Method:n" for a constant, "xhits", or "m:n" for a multiplier row.</summary>
	public string Key = "";
	public int Sign;
	/// <summary>The value before any upgrade.</summary>
	public decimal Base;
	/// <summary>How much one unit moves the value (1, or 0.1 / 0.01 for fractions).</summary>
	public decimal Step = 1m;
	public string Kind = "generic";
	/// <summary>For a constant: every place in the code it's written (the same number with the same meaning moves together).</summary>
	public List<Site> Sites = new List<Site>();
	/// <summary>A display-only var that moves with this constant, and how (1: X, 100: X / 100, -100: 1 + X / 100).</summary>
	public string PairedVar;
	public int PairMode;
	/// <summary>For a multiplier row: the class whose code makes the call, the call ("CreatureCmd.GainBlock"), its argument, and which such call (1st, 2nd...).</summary>
	public MultiplierRow Row;
	/// <summary>What the number feeds, for labels: a power class, "draw", "block"...</summary>
	public string Feeds = "";
	public string Why = "";
	/// <summary>The value after <paramref name="units"/> bought; each unit moves it one step the good way.</summary>
	public decimal After(int units) => Base + units * Step * Sign;
}

/// <summary>A multiplier the game doesn't have (multipliers.jsonc): multiply argument Arg of the Nth Call in class In's code, for Item; Phrase is the text it rewrites.</summary>
public sealed record MultiplierRow(string Item, string In, string Call, string Arg, int Nth, string Phrase);

/// <summary>A constant's place: the class that holds it (the item or a power), the method body, and its index among that body's constants.</summary>
public readonly record struct Site(string Code, string Method, string Owner, int Index);

/// <summary>Finds an item's values: named values, hard-coded constants, X hits, and display-only vars paired with a constant.</summary>
public static class Values
{
	/// <summary>Effect calls whose argument, by parameter name, is a number the player sees. Value: what it feeds.</summary>
	private static readonly Dictionary<string, string> Feeds = new Dictionary<string, string>
	{
		["amount"] = "amount", ["count"] = "count", ["damagePerHit"] = "damage", ["hitCount"] = "hits",
		["selectCount"] = "choose", ["maxCount"] = "choose", ["minCount"] = "choose"
	};

	/// <summary>Methods that are never play logic: constructors, the value list, the game's own upgrade, visuals.</summary>
	private static bool Skipped(MethodCode m) => m.Owner is ".ctor" or ".cctor" or "OnUpgrade" or "get_CanonicalVars" or "get_ExtraHoverTips"
		|| m.Owner.Contains("Vfx") || m.Owner.Contains("Anim") || m.Owner.Contains("Sfx") || m.Owner.StartsWith("get_Portrait", StringComparison.Ordinal);

	public static List<ValueDef> Discover(ItemCode item, Func<string, int> powerType, Func<string, ItemCode> powerCode, bool xCost, IReadOnlyDictionary<string, string> exceptions = null, IEnumerable<MultiplierRow> multipliers = null, IReadOnlyDictionary<string, int> directions = null)
	{
		List<ValueDef> values = new List<ValueDef>();
		List<Read> reads = Rules.Reads(item).ToList();
		HashSet<string> readVars = new HashSet<string>(reads.Where(r => r.Method.Name != "OnUpgrade").Select(r => r.Var));
		foreach (VarInfo v in item.Vars)
		{
			Verdict verdict = Rules.Decide(item, v, powerType);
			if (directions != null && directions.TryGetValue(item.Name + "." + v.Name, out int forced))
			{
				verdict = new Verdict(forced, "directions table");
			}
			if (verdict.Sign != 0)
			{
				values.Add(new ValueDef { Key = v.Name, Sign = verdict.Sign, Base = v.Base, Step = StepOf(v.Base), Why = verdict.Why, Feeds = v.Power ?? v.Class });
			}
		}
		bool AmountMatters(string power) => powerCode(power)?.Methods.Any(m => !m.Name.StartsWith("get_", StringComparison.Ordinal) && m.Body.Any(x => x.IsCall && x.Method == "get_Amount")) == true;
		List<ValueDef> constants = Constants(item, item.Name, powerType, AmountMatters).ToList();
		foreach (string power in item.Methods.SelectMany(m => m.Body).Where(x => x.IsCall && Rules.IsApplyPower(x) && x.GenericArgs.Length == 1).Select(x => x.GenericArgs[0]).Distinct())
		{
			ItemCode code = powerCode(power);
			if (code != null && code.Modded == item.Modded)
			{
				constants.AddRange(Constants(code, power, powerType, AmountMatters));
			}
		}
		// The same number with the same meaning in one class (a display and its logic) is one value.
		constants = constants.GroupBy(c => (c.Sites[0].Code, c.Base, c.Feeds, c.Sign)).Select(g =>
		{
			ValueDef first = g.First();
			first.Sites = g.SelectMany(c => c.Sites).ToList();
			return first;
		}).ToList();
		// A display-only var (never read) and the constant(s) it shows (c = X, X / 100 or 1 + X / 100) move together.
		// Its name says which way is better; the others stay out.
		foreach (VarInfo v in item.Vars.Where(v => !readVars.Contains(v.Name) && v.Base != 0 && values.All(x => x.Key != v.Name)))
		{
			int sign = Rules.NameSign(v.Name);
			foreach (int mode in new[] { 1, 100, -100 })
			{
				decimal want = mode == 1 ? v.Base : mode == 100 ? v.Base / 100 : 1 + v.Base / 100;
				// A named value the code reads (DamageMultiplier 1.2) that this one shows (DamageBonusPercent 20): it follows.
				if (mode != 1 && values.FirstOrDefault(x => x.Base == want && x.PairedVar == null) is ValueDef shown)
				{
					shown.PairedVar = v.Name;
					shown.PairMode = mode;
					shown.Step = 0.01m;
					break;
				}
				// Constants that feed an effect pair alone; otherwise only a distinctive number, written at most 3 times.
				List<Site> sites = constants.Where(c => c.Base == want && c.Sites[0].Code == item.Name).SelectMany(c => c.Sites).ToList();
				if (sites.Count == 0 && want is not (-1m or 0m or 1m or 2m))
				{
					sites = AllConstants(item).Where(c => c.Value == want).Select(c => c.Site).ToList();
					sites = sites.Count <= 3 ? sites : new List<Site>();
				}
				if (sign != 0 && sites.Count > 0)
				{
					constants.RemoveAll(c => c.Sites.Any(sites.Contains));
					constants.Add(new ValueDef { Key = v.Name, Sign = sign, Base = want, Step = mode == 1 ? StepOf(v.Base) : 0.01m, PairedVar = v.Name, PairMode = mode,
						Sites = sites, Feeds = v.Name, Why = "shown by " + v.Name });
					break;
				}
			}
		}
		values.AddRange(constants);
		if (xCost && item.Methods.Any(m => XFeedsHits(m.Body)))
		{
			values.Add(new ValueDef { Key = "xhits", Sign = 1, Base = 0, Kind = "repeat", Feeds = "hits", Why = "X hits" });
		}
		foreach (MultiplierRow row in (multipliers ?? Enumerable.Empty<MultiplierRow>()).Where(r => r.Item == item.Name))
		{
			values.Add(new ValueDef { Key = "m:" + row.Call + "#" + row.Nth, Sign = 1, Base = 1, Step = 0.25m, Kind = "multiplier", Row = row, Feeds = row.Call, Why = "multiplier table" });
		}
		Kinds.Assign(item, values, powerCode, exceptions);
		return values;
	}

	/// <summary>Every constant in the item's play code, with its site.</summary>
	public static IEnumerable<(Site Site, decimal Value)> AllConstants(ItemCode item)
	{
		foreach (MethodCode m in item.Methods.Where(m => !Skipped(m)))
		{
			int index = 0;
			for (int i = 0; i < m.Body.Count; i++)
			{
				if (Il.ConstValue(m.Body, i) is decimal d && !(i + 1 < m.Body.Count && Il.ConstValue(m.Body, i + 1) != null && Il.ConstStart(m.Body, i + 1) <= i))
				{
					yield return (new Site(item.Name, m.Name, m.Owner, index++), d);
				}
			}
		}
	}

	public static decimal StepOf(decimal v) => v == Math.Truncate(v) ? 1m : v * 10 == Math.Truncate(v * 10) ? 0.1m : 0.01m;

	/// <summary>Hard-coded numbers in an item's (or power's) code that feed something the player sees.</summary>
	public static IEnumerable<ValueDef> Constants(ItemCode item, string owner, Func<string, int> powerType, Func<string, bool> amountMatters)
	{
		foreach (MethodCode m in item.Methods.Where(m => !Skipped(m)))
		{
			List<Instr> b = m.Body;
			int index = 0;
			for (int i = 0; i < b.Count; i++)
			{
				decimal? value = Il.ConstValue(b, i);
				if (value == null || (i + 1 < b.Count && Il.ConstValue(b, i + 1) != null && Il.ConstStart(b, i + 1) <= i))
				{
					continue;
				}
				int at = index++;
				if (value.Value == 0 || Math.Abs(value.Value) > 99)
				{
					continue;
				}
				(int sign, string feeds, string kind) = Meaning(item, b, i, value.Value, powerType, amountMatters);
				if (sign != 0)
				{
					yield return new ValueDef { Key = "c:" + owner + "." + m.Owner + (m.Name == m.Owner || m.Name == "MoveNext" ? "" : "/" + m.Name) + ":" + at, Sign = sign, Base = value.Value, Step = StepOf(value.Value),
						Kind = kind, Sites = { new Site(owner, m.Name, m.Owner, at) }, Feeds = feeds, Why = "constant (" + feeds + ")" };
				}
			}
		}
	}

	/// <summary>What the constant ending at <paramref name="at"/> does: (sign, what it feeds, price kind), sign 0 if nothing the player sees.</summary>
	private static (int, string, string) Meaning(ItemCode item, List<Instr> b, int at, decimal value, Func<string, int> powerType, Func<string, bool> amountMatters)
	{
		int use = Il.Consumer(b, at);
		if (use < 0)
		{
			return (0, "", "");
		}
		Instr x = b[use];
		// A loop bound around an effect: how many times it repeats (Tesla Coil's "twice").
		if (Il.CompareOps.Contains(x.Op) && x.Target is int back && back <= use && value >= 2)
		{
			return b.Skip(back).Take(use - back).Any(IsEffect) ? (1, "repeat", "repeat") : (0, "", "");
		}
		// A count compared against a threshold (Juggling's "third Attack"): fewer is better.
		if ((Il.CompareOps.Contains(x.Op) || (x.IsCall && x.Type == "Decimal" && Il.CompareMethods.Contains(x.Method))) && value >= 2 && value == Math.Truncate(value))
		{
			int pops = x.IsCall ? 2 : x.Pops;
			bool counted = Enumerable.Range(0, pops).Select(k => Il.OperandSpan(b, use, k, pops)).Where(s => s.Start >= 0 && !(s.Start <= at && at <= s.End))
				.Any(s => Enumerable.Range(s.Start, s.End - s.Start + 1).Any(k => IsCount(b[k])));
			return counted ? (-1, "threshold", "threshold") : (0, "", "");
		}
		if (!x.IsCall || x.Method == null)
		{
			return (0, "", "");
		}
		int arg = Enumerable.Range(0, x.ParamTypes.Length).FirstOrDefault(a => Il.ArgSpan(b, use, a) is var s && s.Start <= Il.ConstStart(b, at) && at <= s.End && s.Start >= 0, -1);
		if (arg < 0 || arg >= x.ParamNames.Length || !Feeds.TryGetValue(x.ParamNames[arg], out string feeds))
		{
			return (0, "", "");
		}
		bool isCmd = x.Type != null && (x.Type.EndsWith("Cmd", StringComparison.Ordinal) || x.Type.Contains("PowerCmd") || x.Type == "AttackCommand" || x.Type == "CardSelectorPrefs");
		if (!isCmd)
		{
			return (0, "", "");
		}
		if (Rules.IsApplyPower(x) && x.GenericArgs.Length == 1)
		{
			int type = powerType(x.GenericArgs[0]);
			string target = Rules.ApplyTarget(b, use);
			return (type == 0 || target == "?" || !amountMatters(x.GenericArgs[0])) ? (0, "", "") : ((type == 1) == (target == "self") ? 1 : -1, x.GenericArgs[0], "power");
		}
		if (x.Method.StartsWith("Lose", StringComparison.Ordinal))
		{
			return (-1, x.Method.Substring(4).ToLowerInvariant(), "drawback");
		}
		if (x.Type == "CreatureCmd" && x.Method == "Damage")
		{
			(int s, int e) target = Il.ArgSpan(b, use, 1);
			bool self = target.s >= 0 && Enumerable.Range(target.s, target.e - target.s + 1).Any(k => b[k].IsCall && b[k].Method == "get_Owner");
			return self ? (-1, "self damage", "drawback") : (1, "damage", "damage");
		}
		if (x.Type == "CardSelectorPrefs")
		{
			int next = Enumerable.Range(use + 1, Math.Max(0, Math.Min(b.Count, use + 40) - use - 1)).FirstOrDefault(k => b[k].IsCall && b[k].Type == "CardSelectCmd", -1);
			bool discard = next >= 0 && b[next].Method.Contains("Discard");
			return discard ? (-1, "discard", "drawback") : (1, "choose", "selection");
		}
		string kindOf = x.Method switch
		{
			"Draw" => "draw", "GainBlock" => "block", "Attack" => "damage", "WithHitCount" => "repeat", "GainEnergy" => "energy",
			"AutoPlayFromDrawPile" => "repeat", _ => "generic"
		};
		return (1, kindOf == "generic" ? x.Method : kindOf, kindOf);
	}

	private static readonly string[] CountWords = { "Count", "Played", "Times", "Turn", "Number", "Seen", "Sum", "Total", "Counter" };

	/// <summary>Pushes a count: Count / Sum / a turn number, or a field or property named like one.</summary>
	private static bool IsCount(Instr x) => (x.Method ?? (x.Op is "ldfld" or "ldsfld" ? x.Str : null)) is string n && CountWords.Any(w => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

	private static bool IsEffect(Instr x) => x.IsCall && x.Type != null && (x.Type.EndsWith("Cmd", StringComparison.Ordinal) || x.Type == "AttackCommand");

	/// <summary>X (ResolveEnergyXValue) flows into an attack's hit count.</summary>
	public static bool XFeedsHits(List<Instr> b)
	{
		for (int i = 0; i < b.Count; i++)
		{
			if (b[i].IsCall && b[i].Method == "WithHitCount")
			{
				(int s, int e) = Il.ArgSpan(b, i, 0);
				if (s >= 0 && Enumerable.Range(s, e - s + 1).Any(k => FromX(b, k)))
				{
					return true;
				}
			}
		}
		return false;
	}

	/// <summary>The instruction pushes X: the call itself, or a local (or field) last stored from it.</summary>
	public static bool FromX(List<Instr> b, int k)
	{
		Instr x = b[k];
		if (x.IsCall && x.Method == "ResolveEnergyXValue")
		{
			return true;
		}
		bool local = x.Op.StartsWith("ldloc", StringComparison.Ordinal), field = x.Op == "ldfld";
		for (int j = k - 1; (local || field) && j > 0; j--)
		{
			bool store = local ? (b[j].Op.StartsWith("stloc", StringComparison.Ordinal) && b[j].Local == x.Local) : (b[j].Op == "stfld" && b[j].Str == x.Str);
			if (store)
			{
				return b[j - 1].IsCall && b[j - 1].Method == "ResolveEnergyXValue";
			}
		}
		return false;
	}
}
