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
	/// <summary>
	/// The kinds of call value, by <see cref="ValueDef.Make"/>, in the order they're looked for: the prefix of the
	/// value's key, and what it feeds.
	/// </summary>
	private static readonly (string Make, string Prefix, string Feeds)[] Makes =
	{
		("cost", "e:", "cost"),
		("autoplay", "a:", "autoPlays"),
		("channel", "o:", "orbs"),
		("evoke", "v:", "evokes"),
		("passive", "p:", "passives"),
		("selfDamage", "h:", "hpLoss"),
		("upgradePick", "u:", "upgrades"),
		("skipExhaust", "x:", "randomExhaust"),
		("lessDiscard", "l:", "discardLess"),
	};

	private static readonly HashSet<string> CostAdds = new HashSet<string>
	{
		"AddThisTurn",
		"AddThisCombat",
		"AddUntilPlayed",
		"AddThisTurnOrUntilPlayed",
	};

	/// <summary>Whether the instruction at <paramref name="i"/> is a call the value with this Make works on.</summary>
	/// <param name="inPower">The code is a power's: self HP loss there may come from the power's own var (Crimson Mantle's).</param>
	public static bool Matches(List<Instr> body, int i, string make, bool inPower = false)
	{
		Instr x = body[i];
		if (!x.IsCall || x.Method == null)
		{
			return false;
		}
		switch (make.Split(':')[0])
		{
			case "copy" or "random" or "potion" or "status":
				return x.Calls("AddGeneratedCardToCombat", "CardPileCmd")
					|| (x.Calls("TryToProcure", "PotionCmd") && x.ParamTypes.Length == 3);
			case "cost":
				// Not an amount that is a named value already (Banshee's Cry's Energy).
				return x.Type == "CardEnergyCost"
					&& CostAdds.Contains(x.Method)
					&& OwnCost(body, i)
					&& !ReadsVar(body, i, 0);
			case "autoplay":
				return x.Calls("AutoPlay", "CardCmd");
			case "channel":
				return x.Calls("Channel", "OrbCmd") && x.GenericArgs.Length == 1 && !InCountedLoop(body, i);
			case "evoke":
				return x.Calls("EvokeNext", "OrbCmd") && LeavesOrb(body, i);
			case "passive":
				return x.Calls("Passive", "OrbCmd");
			case "selfDamage":
				return x.Calls("Damage", "CreatureCmd")
					&& x.ParamTypes.Length >= 3
					&& x.ParamTypes[1] == "Creature"
					&& SelfTarget(body, i)
					&& !ConstantArg(body, i, 2, out _)
					&& (inPower || !ReadsVar(body, i, 2));
			case "upgradePick":
				return x.Calls("FromHandForUpgrade", "CardSelectCmd");
			case "skipExhaust":
				return x.Calls("Exhaust", "CardCmd") && Il.Before(body, i, 12).Any(y => y.Calls("NextItem", "Rng"));
			case "lessDiscard":
				return x.Calls(".ctor", "CardSelectorPrefs") && SharedWithDraw(body, i);
		}
		return false;
	}

	/// <summary>Dualcast's and Shatter's "evoke twice": the evoke's third argument is a lone `false`, so the orb stays.</summary>
	private static bool LeavesOrb(List<Instr> body, int i)
	{
		(int start, int end) = Il.ArgSpan(body, i, 2);
		return start >= 0 && start == end && Il.ConstValue(body, end) == 0;
	}

	/// <summary>The call's receiver is the card's own cost: this.EnergyCost (`this` possibly through a local copy).</summary>
	private static bool OwnCost(List<Instr> body, int i)
	{
		(int start, int end) = Il.OperandSpan(body, i, 0, body[i].ParamTypes.Length + 1);
		if (start < 0 || !Il.Slice(body, start, end).Any(y => y.Calls("get_EnergyCost")))
		{
			return false;
		}
		return Il.IsThis(body, start) || (start + 1 <= end && Il.IsThis(body, start + 1));
	}

	/// <summary>Inside any loop but one over a list: the call runs a number of times, or until something is full.</summary>
	public static bool InLoop(List<Instr> body, int i) =>
		Enumerable
			.Range(i + 1, body.Count - i - 1)
			.Any(k =>
				body[k].Target is int back
				&& back <= i
				&& !body.Skip(Math.Max(0, k - 4)).Take(4).Any(y => y.Calls("MoveNext"))
			);

	/// <summary>Inside a loop that counts up to a number (Tempest's X, Glacier's 2), not one over a list (Chill's enemies).</summary>
	public static bool InCountedLoop(List<Instr> body, int i)
	{
		for (int k = i + 1; k < body.Count; k++)
		{
			bool loopsBackOverCall = body[k].Target is int back && back <= i && Il.CompareOps.Contains(body[k].Op);
			if (loopsBackOverCall && !body.Skip(Math.Max(0, k - 4)).Take(4).Any(y => y.Calls("MoveNext")))
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>The damage's target (argument 1) is the card's owner, not a target or the enemies.</summary>
	private static bool SelfTarget(List<Instr> body, int i)
	{
		(int start, int end) = Il.ArgSpan(body, i, 1);
		if (start < 0)
		{
			return false;
		}
		List<Instr> target = Il.Slice(body, start, end).ToList();
		// Sleight of Flesh's `power.Owner` is the enemy that got the debuff: only the item's own owner is you.
		bool IsAnothers(int k) =>
			k > start
			&& (
				body[k - 1].Op == "ldfld" && body[k - 1].Str != "<>4__this"
				|| body[k - 1].Op is "ldarg.1" or "ldarg.2" or "ldarg.3" or "ldarg.s"
			);
		bool owner = Enumerable
			.Range(start, end - start + 1)
			.Any(k => body[k].Calls("get_Owner") && !IsAnothers(k) || body[k].Calls("get_Creature", "Player"));
		bool other = target.Any(y =>
			(y.IsCall && (y.Method ?? "").Contains("Target")) || (y.Method ?? "").Contains("Enem")
		);
		return owner && !other;
	}

	/// <summary>The argument reads one of the item's named values (Bloodletting's HpLoss is already a value).</summary>
	private static bool ReadsVar(List<Instr> body, int i, int arg)
	{
		(int start, int end) = Il.ArgSpan(body, i, arg);
		bool IsVar(Instr y) =>
			y.IsCall
			&& (
				y.Type == "DynamicVarSet" || y.Type == "DynamicVar" || y.Type.EndsWith("Var", StringComparison.Ordinal)
			);
		return start < 0 || Il.Slice(body, start, end).Any(IsVar);
	}

	/// <summary>The argument is a constant and nothing else; <paramref name="value"/> is that constant.</summary>
	private static bool ConstantArg(List<Instr> body, int i, int arg, out decimal value)
	{
		(int start, int end) = Il.ArgSpan(body, i, arg);
		value = 0;
		if (start < 0 || Il.ConstValue(body, end) is not decimal constant || Il.ConstStart(body, end) != start)
		{
			return false;
		}
		value = constant;
		return true;
	}

	/// <summary>Prepared's discard: a choice of cards to discard whose count is the same local the card draws by.</summary>
	private static bool SharedWithDraw(List<Instr> body, int i)
	{
		int next = Il.Find(body, i + 1, 39, y => y.IsCall && y.Type == "CardSelectCmd");
		if (next < 0 || !body[next].Method.Contains("Discard") || body[i].ParamNames.Length < 2)
		{
			return false;
		}
		// The count is one loaded local or field (in a state machine, `this.<cardCount>`), and the draw reads the same one.
		(int start, int end) = Il.ArgSpan(body, i, 1);
		if (start < 0 || end - start > 1 || (end > start && body[start].Op != "ldarg.0"))
		{
			return false;
		}
		Instr count = body[end];
		if (!(count.Op == "ldfld" || count.Op.StartsWith("ldloc", StringComparison.Ordinal)))
		{
			return false;
		}
		bool LoadsCount(Instr y) => y.Op == count.Op && y.Str == count.Str && y.Local == count.Local;
		return Enumerable
			.Range(0, body.Count)
			.Any(k => body[k].Calls("Draw", "CardPileCmd") && Il.Before(body, k, 8).Any(LoadsCount));
	}

	/// <summary>
	/// The item's call values. <paramref name="applied"/>: the code of the buffs it applies (self HP loss and channels
	/// can live there);
	/// <paramref name="counted"/>: methods whose loop count is already a value (Glacier's 2 Frost), left alone.
	/// </summary>
	public static IEnumerable<ValueDef> Find(
		ItemCode item,
		IEnumerable<ItemCode> applied,
		Func<MethodCode, bool> skipped,
		Func<string, string, bool> counted,
		Func<string, bool> orbCounted
	)
	{
		foreach ((string make, string prefix, string makeFeeds) in Makes)
		{
			// Self HP loss and orbs channelled each turn (Lightning Rod's Lightning) can live in a power the item applies.
			IEnumerable<ItemCode> codes = make is "selfDamage" or "channel"
				? new[] { item }.Concat(applied)
				: new[] { item };
			List<(ItemCode Code, MethodCode Method, List<int> At)> hits = new List<(ItemCode, MethodCode, List<int>)>();
			foreach (ItemCode code in codes)
			{
				foreach (MethodCode method in code.Methods.Where(m => !skipped(m)))
				{
					List<int> at = Enumerable
						.Range(0, method.Body.Count)
						.Where(i => Matches(method.Body, i, make, code != item))
						.ToList();
					if (at.Count == 0)
					{
						continue;
					}
					// Orbs channelled in a loop whose count is already a value.
					if (
						make == "channel"
						&& (
							counted(method.Name, method.Owner) || at.Any(i => orbCounted(method.Body[i].GenericArgs[0]))
						)
					)
					{
						continue;
					}
					hits.Add((code, method, at));
				}
			}
			if (hits.Count == 0)
			{
				continue;
			}
			int sign = 1;
			string realMake = make,
				feeds = makeFeeds;
			string kind = make is "upgradePick" ? "selection" : "repeat";
			(string Class, string Method)? filter = null;
			int pile = 0;
			if (make == "cost")
			{
				// Every change the card makes to its own cost goes the same way: a discount gets bigger, a surcharge smaller.
				int[] signs = hits.SelectMany(h => h.At.Select(i => AmountSign(h.Method.Body, i))).Distinct().ToArray();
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
			else if (
				make == "autoplay"
				&& hits.Count == 1
				&& hits[0].At.Count == 1
				&& PickedFrom(hits[0].Method.Body, hits[0].At[0]) is (int pickPile, var pickFilter)
			)
			{
				// Uproar's "a random Attack from your Draw Pile": more plays pick more cards the same way.
				realMake = "autoplay:pick";
				pile = pickPile;
				filter = pickFilter;
			}
			ValueDef v = new ValueDef
			{
				Key = prefix + item.Name,
				Sign = sign,
				Base = 1,
				Step = 1,
				Kind = kind,
				Make = realMake,
				Line = true,
				Feeds = feeds,
				Shift = make == "evoke" ? 1 : 0,
				Pile = pile,
				FilterClass = filter?.Class,
				FilterMethod = filter?.Method,
				Why = "calls (" + realMake + ")",
			};
			v.Calls.AddRange(hits.Select(h => new Site(h.Code.Name, h.Method.Name, h.Method.Owner, 0)).Distinct());
			yield return v;
		}
	}

	/// <summary>The sign of a cost change's amount: a negative constant or a negated value lowers the cost.</summary>
	private static int AmountSign(List<Instr> body, int i)
	{
		if (ConstantArg(body, i, 0, out decimal amount))
		{
			return Math.Sign(amount);
		}
		(int start, int end) = Il.ArgSpan(body, i, 0);
		bool negated = Il.Slice(body, start, end).Any(y => y.Op == "neg" || y.Calls("op_UnaryNegation"));
		return negated ? -1 : 0;
	}

	/// <summary>A card auto-played after being picked at random from a pile through a filter: (pile, filter lambda).</summary>
	private static (int Pile, (string, string)? Filter)? PickedFrom(List<Instr> body, int call)
	{
		int first = Il.FindBack(body, call, 40, y => y.Calls("FirstOrDefault"));
		if (
			first < 0
			|| !body.Skip(Math.Max(0, first - 4))
				.Take(4)
				.Any(y => y.IsCall && (y.Method is "StableShuffle" or "Shuffle"))
		)
		{
			return null;
		}
		int pile = Il.FindBack(body, first, 30, y => y.Calls("GetPile"));
		(int pileStart, int pileEnd) = pile < 0 ? (-1, -1) : Il.ArgSpan(body, pile, 0);
		if (pileStart < 0 || Il.ConstValue(body, pileEnd) is not decimal number)
		{
			return null;
		}
		int where = Il.Find(body, pile, first - pile, y => y.Calls("Where"));
		Instr lambda = where < 0 ? null : body.Skip(pile).Take(where - pile).LastOrDefault(y => y.Op == "ldftn");
		return ((int)number, lambda == null ? null : (lambda.Type, lambda.Method));
	}
}
