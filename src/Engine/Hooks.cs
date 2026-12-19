using System;
using System.Collections.Generic;
using System.Linq;

namespace Tinker.Engine;

/// <summary>
/// Values that work on a game call rather than a number: Tinker's patch reroutes or adjusts each matching call in the
/// item's code (see <see cref="ValueDef.Make"/>). All found from the code: which call, and what's around it.
/// </summary>
public static class Hooks
{
	/// <summary>The kinds of call value, by <see cref="ValueDef.Make"/>, in the order they're looked for.</summary>
	private static readonly string[] Makes = { "cost", "autoplay", "channel", "evoke", "passive", "selfDamage", "upgradePick", "skipExhaust", "lessDiscard" };

	private static readonly HashSet<string> CostAdds = new HashSet<string> { "AddThisTurn", "AddThisCombat", "AddUntilPlayed", "AddThisTurnOrUntilPlayed" };

	/// <summary>Whether the instruction at <paramref name="i"/> is a call the value with this Make works on.</summary>
	/// <param name="inPower">The code is a power's: self HP loss there may come from the power's own var (Crimson Mantle's).</param>
	public static bool Matches(List<Instr> b, int i, string make, bool inPower = false)
	{
		Instr x = b[i];
		if (!x.IsCall || x.Method == null)
		{
			return false;
		}
		switch (make.Split(':')[0])
		{
			case "copy" or "random" or "potion" or "status":
				return x.Type == "CardPileCmd" && x.Method == "AddGeneratedCardToCombat" || x.Type == "PotionCmd" && x.Method == "TryToProcure" && x.ParamTypes.Length == 3;
			case "cost":
				return x.Type == "CardEnergyCost" && CostAdds.Contains(x.Method) && OwnCost(b, i);
			case "autoplay":
				return x.Type == "CardCmd" && x.Method == "AutoPlay";
			case "channel":
				return x.Type == "OrbCmd" && x.Method == "Channel" && x.GenericArgs.Length == 1 && !InCountedLoop(b, i);
			case "evoke":
				// Dualcast's and Shatter's "evoke twice": the evokes that leave the orb in place.
				return x.Type == "OrbCmd" && x.Method == "EvokeNext" && Il.ArgSpan(b, i, 2) is var s && s.Start >= 0 && s.Start == s.End && Il.ConstValue(b, s.End) == 0;
			case "passive":
				return x.Type == "OrbCmd" && x.Method == "Passive";
			case "selfDamage":
				return x.Type == "CreatureCmd" && x.Method == "Damage" && x.ParamTypes.Length >= 3 && x.ParamTypes[1] == "Creature" && SelfTarget(b, i) && !ConstantArg(b, i, 2)
					&& (inPower || !ReadsVar(b, i, 2));
			case "upgradePick":
				return x.Type == "CardSelectCmd" && x.Method == "FromHandForUpgrade";
			case "skipExhaust":
				return x.Type == "CardCmd" && x.Method == "Exhaust" && b.Skip(Math.Max(0, i - 12)).Take(Math.Min(12, i)).Any(y => y.IsCall && y.Type == "Rng" && y.Method == "NextItem");
			case "lessDiscard":
				return x.Type == "CardSelectorPrefs" && x.Method == ".ctor" && SharedWithDraw(b, i);
		}
		return false;
	}

	/// <summary>The call's receiver is the card's own cost: this.EnergyCost (`this` possibly through a local copy).</summary>
	private static bool OwnCost(List<Instr> b, int i)
	{
		(int s, int e) = Il.OperandSpan(b, i, 0, b[i].ParamTypes.Length + 1);
		if (s < 0 || !Enumerable.Range(s, e - s + 1).Any(k => b[k].IsCall && b[k].Method == "get_EnergyCost"))
		{
			return false;
		}
		bool IsThis(int k) => b[k].Op == "ldarg.0" || b[k].Op == "ldfld" && b[k].Str == "<>4__this";
		if (IsThis(s) || s + 1 <= e && IsThis(s + 1))
		{
			return true;
		}
		// A local that the state machine filled from its captured `this`.
		int? local = LocalOf(b[s], "ldloc");
		return local != null && Enumerable.Range(1, b.Count - 1).Any(k => LocalOf(b[k], "stloc") == local && IsThis(k - 1));
	}

	private static int? LocalOf(Instr x, string op) => !x.Op.StartsWith(op, StringComparison.Ordinal) || x.Op.StartsWith(op + "a", StringComparison.Ordinal) ? null
		: x.Local ?? (x.Op.Length == op.Length + 2 && char.IsDigit(x.Op[^1]) ? x.Op[^1] - '0' : null);

	/// <summary>Inside a loop that counts up to a number (Tempest's X, Glacier's 2), not one over a list (Chill's enemies).</summary>
	private static bool InCountedLoop(List<Instr> b, int i) => Enumerable.Range(i + 1, b.Count - i - 1)
		.Any(k => b[k].Target is int back && back <= i && Il.CompareOps.Contains(b[k].Op) && !b.Skip(Math.Max(0, k - 4)).Take(4).Any(y => y.IsCall && y.Method == "MoveNext"));

	private static bool SelfTarget(List<Instr> b, int i)
	{
		(int s, int e) = Il.ArgSpan(b, i, 1);
		return s >= 0 && Enumerable.Range(s, e - s + 1).Any(k => b[k].IsCall && (b[k].Method == "get_Owner" || b[k].Type == "Player" && b[k].Method == "get_Creature"))
			&& !Enumerable.Range(s, e - s + 1).Any(k => b[k].IsCall && (b[k].Method ?? "").Contains("Target") || (b[k].Method ?? "").Contains("Enem"));
	}

	/// <summary>The argument reads one of the item's named values (Bloodletting's HpLoss is already a value).</summary>
	private static bool ReadsVar(List<Instr> b, int i, int arg) => Il.ArgSpan(b, i, arg) is var s && (s.Start < 0 || Enumerable.Range(s.Start, s.End - s.Start + 1).Any(k => b[k].IsCall && (b[k].Type == "DynamicVarSet" || b[k].Type == "DynamicVar" || b[k].Type.EndsWith("Var", StringComparison.Ordinal))));

	private static bool ConstantArg(List<Instr> b, int i, int arg) => Il.ArgSpan(b, i, arg) is var s && s.Start >= 0 && Il.ConstValue(b, s.End) != null && Il.ConstStart(b, s.End) == s.Start;

	/// <summary>Prepared's discard: a choice of cards to discard whose count is the same local the card draws by.</summary>
	private static bool SharedWithDraw(List<Instr> b, int i)
	{
		int next = Enumerable.Range(i + 1, Math.Max(0, Math.Min(b.Count, i + 40) - i - 1)).FirstOrDefault(k => b[k].IsCall && b[k].Type == "CardSelectCmd", -1);
		if (next < 0 || !b[next].Method.Contains("Discard") || b[i].ParamNames.Length < 2)
		{
			return false;
		}
		// The count is one loaded local or field (in a state machine, `this.<cardCount>`), and the draw reads the same one.
		(int s, int e) = Il.ArgSpan(b, i, 1);
		if (s < 0 || e - s > 1 || (e > s && b[s].Op != "ldarg.0") || !(b[e].Op == "ldfld" || b[e].Op.StartsWith("ldloc", StringComparison.Ordinal)))
		{
			return false;
		}
		Instr count = b[e];
		return Enumerable.Range(0, b.Count).Any(k => b[k].IsCall && b[k].Type == "CardPileCmd" && b[k].Method == "Draw"
			&& b.Skip(Math.Max(0, k - 8)).Take(Math.Min(8, k)).Any(y => y.Op == count.Op && y.Str == count.Str && y.Local == count.Local));
	}

	/// <summary>
	/// The item's call values. <paramref name="applied"/>: the code of the powers it applies (self HP loss lives there);
	/// <paramref name="counted"/>: methods whose loop count is already a value (Glacier's 2 Frost), left alone.
	/// </summary>
	public static IEnumerable<ValueDef> Find(ItemCode item, IEnumerable<ItemCode> applied, Func<MethodCode, bool> skipped, Func<string, string, bool> counted, Func<string, bool> orbCounted)
	{
		foreach (string make in Makes)
		{
			IEnumerable<ItemCode> codes = make == "selfDamage" ? new[] { item }.Concat(applied) : new[] { item };
			var hits = codes.SelectMany(c => c.Methods.Where(m => !skipped(m)).Select(m => (c, m, at: Enumerable.Range(0, m.Body.Count).Where(i => Matches(m.Body, i, make, c != item)).ToList())))
				.Where(h => h.at.Count > 0 && !(make == "channel" && (counted(h.m.Name, h.m.Owner) || h.at.Any(i => orbCounted(h.m.Body[i].GenericArgs[0]))))).ToList();
			if (hits.Count == 0)
			{
				continue;
			}
			int sign = 1;
			string realMake = make, feeds = make switch
			{
				"autoplay" => "autoPlays", "channel" => "orbs", "evoke" => "evokes", "passive" => "passives", "selfDamage" => "hpLoss",
				"upgradePick" => "upgrades", "skipExhaust" => "randomExhaust", "lessDiscard" => "discardLess", _ => make
			};
			string kind = make is "upgradePick" ? "selection" : "repeat";
			(string Class, string Method)? filter = null;
			int pile = 0;
			if (make == "cost")
			{
				// Every change the card makes to its own cost goes the same way: a discount gets bigger, a surcharge smaller.
				int[] signs = hits.SelectMany(h => h.at.Select(i => AmountSign(h.m.Body, i))).Distinct().ToArray();
				if (signs.Length != 1 || signs[0] == 0)
				{
					continue;
				}
				sign = signs[0] < 0 ? 1 : -1;
				feeds = sign > 0 ? "costCut" : "costRise";
				kind = "cost";
			}
			else if (make is "selfDamage" or "skipExhaust" or "lessDiscard")
			{
				sign = -1;
			}
			else if (make == "autoplay" && hits.Count == 1 && hits[0].at.Count == 1 && PickedFrom(hits[0].m.Body, hits[0].at[0]) is (int p, var f))
			{
				// Uproar's "a random Attack from your Draw Pile": more plays pick more cards the same way.
				realMake = "autoplay:pick";
				pile = p;
				filter = f;
			}
			ValueDef v = new ValueDef
			{
				Key = make switch { "cost" => "e:", "autoplay" => "a:", "channel" => "o:", "evoke" => "v:", "passive" => "p:", "selfDamage" => "h:", "upgradePick" => "u:", "skipExhaust" => "x:", _ => "l:" } + item.Name,
				Sign = sign, Base = 1, Step = 1, Kind = kind, Make = realMake, Line = true, Feeds = feeds, Pile = pile, FilterClass = filter?.Class, FilterMethod = filter?.Method,
				Why = "calls (" + realMake + ")"
			};
			v.Calls.AddRange(hits.Select(h => new Site(h.c.Name, h.m.Name, h.m.Owner, 0)).Distinct());
			yield return v;
		}
	}

	/// <summary>The sign of a cost change's amount: a negative constant or a negated value lowers the cost.</summary>
	private static int AmountSign(List<Instr> b, int i)
	{
		(int s, int e) = Il.ArgSpan(b, i, 0);
		if (s < 0)
		{
			return 0;
		}
		if (Il.ConstValue(b, e) is decimal d && Il.ConstStart(b, e) == s)
		{
			return Math.Sign(d);
		}
		return Enumerable.Range(s, e - s + 1).Any(k => b[k].Op == "neg" || b[k].IsCall && b[k].Method == "op_UnaryNegation") ? -1 : 0;
	}

	/// <summary>A card auto-played after being picked at random from a pile through a filter: (pile, filter lambda).</summary>
	private static (int Pile, (string, string)? Filter)? PickedFrom(List<Instr> b, int call)
	{
		int first = Enumerable.Range(Math.Max(0, call - 40), Math.Min(40, call)).Reverse().FirstOrDefault(k => b[k].IsCall && b[k].Method == "FirstOrDefault", -1);
		if (first < 0 || !b.Skip(Math.Max(0, first - 4)).Take(4).Any(y => y.IsCall && (y.Method is "StableShuffle" or "Shuffle")))
		{
			return null;
		}
		int pile = Enumerable.Range(Math.Max(0, first - 30), Math.Min(30, first)).Reverse().FirstOrDefault(k => b[k].IsCall && b[k].Method == "GetPile", -1);
		(int ps, int pe) = pile < 0 ? (-1, -1) : Il.ArgSpan(b, pile, 0);
		if (ps < 0 || Il.ConstValue(b, pe) is not decimal number)
		{
			return null;
		}
		int where = Enumerable.Range(pile, first - pile).FirstOrDefault(k => b[k].IsCall && b[k].Method == "Where", -1);
		Instr lambda = where < 0 ? null : b.Skip(pile).Take(where - pile).LastOrDefault(y => y.Op == "ldftn");
		return ((int)number, lambda == null ? null : (lambda.Type, lambda.Method));
	}
}
