using System;
using System.Collections.Generic;
using System.Linq;

namespace Tinker.Engine;

/// <summary>+1 higher is better, -1 lower is better, 0 don't upgrade; and which rule decided.</summary>
public readonly record struct Verdict(int Sign, string Why);

/// <summary>Where the code reads a value: DynamicVars["X"] or a typed accessor like DynamicVars.Damage.</summary>
public sealed class Read
{
	public MethodCode Method;
	public string Var;
	public int Start,
		End;
}

/// <summary>
/// Which way a named value should be upgraded, from the item's own compiled code. First match wins: derived,
/// not read, only on pickup, the game's own upgrade, every N / threshold, hurts you, (mods) power amount /
/// damage you take / name, subtracted, compared, type, power.
/// </summary>
public static class Rules
{
	public static readonly IReadOnlyDictionary<string, int> TypeSign = new Dictionary<string, int>
	{
		["DamageVar"] = 1,
		["BlockVar"] = 1,
		["CardsVar"] = 1,
		["EnergyVar"] = 1,
		["HealVar"] = 1,
		["GoldVar"] = 1,
		["MaxHpVar"] = 1,
		["StarsVar"] = 1,
		["ForgeVar"] = 1,
		["SummonVar"] = 1,
		["OstyDamageVar"] = 1,
		["ExtraDamageVar"] = 1,
		["HitCountVar"] = 1,
		["RepeatVar"] = 1,
		["HpLossVar"] = -1,
		["CalculationBaseVar"] = 1,
		["CalculationExtraVar"] = 1,
	};

	private static readonly HashSet<string> Derived = new HashSet<string>
	{
		"CalculatedDamageVar",
		"CalculatedBlockVar",
		"IfUpgradedVar",
	};

	/// <summary>Read by the game's damage / block formula by name, outside the item's own code.</summary>
	private static readonly HashSet<string> ReadByFormula = new HashSet<string>
	{
		"CalculationBaseVar",
		"CalculationExtraVar",
		"ExtraDamageVar",
	};

	public static Verdict Decide(ItemCode item, VarInfo v, Func<string, int> powerType)
	{
		if (Derived.Contains(v.Class))
		{
			return new Verdict(0, "derived");
		}
		List<Read> reads = Reads(item).Where(r => r.Var == v.Name).ToList();
		List<Read> uses = reads.Where(r => r.Method.Name != "OnUpgrade").ToList();
		if (!ReadByFormula.Contains(v.Class) && uses.Count == 0)
		{
			return new Verdict(0, "not read");
		}
		if (uses.Count > 0 && uses.All(r => r.Method.Owner == "AfterObtained"))
		{
			return new Verdict(0, "only on pickup");
		}
		int upgrade = UpgradeSign(item, v.Name);
		if (upgrade != 0)
		{
			return new Verdict(upgrade, "upgrade");
		}
		if (
			reads.Any(r => Il.IsDivide(After(r)))
			|| reads.Any(r =>
				r.Method.Name.StartsWith("get_", StringComparison.Ordinal)
				&& r.Method.Name.EndsWith("Threshold", StringComparison.Ordinal)
			)
		)
		{
			return new Verdict(-1, "every N / threshold");
		}
		if (v.Name.StartsWith("Lose", StringComparison.Ordinal) || reads.Any(HurtsOwner))
		{
			return new Verdict(-1, "hurts you");
		}
		if (item.Modded && v.Class == "DynamicVar")
		{
			if (PowerAmount(uses, powerType) is Verdict amount)
			{
				return amount;
			}
			if (uses.Count > 0 && uses.All(r => IsDamageTaken(item, r)))
			{
				return new Verdict(-1, "damage you take");
			}
			int byName = NameSign(v.Name);
			if (byName != 0)
			{
				return new Verdict(byName, "name");
			}
		}
		else if (v.Class == "DynamicVar" && PowerAmount(uses, powerType) is Verdict amount)
		{
			// A plain value the card passes as a power's amount (Shadowmeld's doublings).
			return amount;
		}
		if (reads.Any(r => Il.IsSubtract(After(r))))
		{
			return new Verdict(0, "subtracted (cost or discount?)");
		}
		if (reads.Any(r => Il.IsCompared(r.Method.Body, r.End)))
		{
			return new Verdict(0, "compared (threshold or limit?)");
		}
		if (TypeSign.TryGetValue(v.Class, out int sign))
		{
			return new Verdict(sign, "type");
		}
		if (v.Power != null)
		{
			int kind = powerType(v.Power);
			string target = PowerTarget(item, v.Power);
			if (kind != 0 && target != null)
			{
				return new Verdict(
					(kind == 1) == (target == "self") ? 1 : -1,
					"power (" + (kind == 1 ? "buff" : "debuff") + " on " + target + ")"
				);
			}
			return new Verdict(0, kind != 0 ? "power (target unclear)" : "power (type unclear)");
		}
		return new Verdict(0, "unknown");
	}

	/// <summary>The operation right after a read, skipping casts; an empty instruction at the end of the body.</summary>
	private static Instr After(Read r) =>
		r.Method.Body.ElementAtOrDefault(Il.SkipCasts(r.Method.Body, r.End + 1)) ?? new Instr();

	/// <summary>
	/// The value is passed as the amount of a power with a known type and target: a buff on you or a debuff on an enemy
	/// is better higher (the other way round when the code negates it first: "lose X Strength").
	/// </summary>
	private static Verdict? PowerAmount(IEnumerable<Read> uses, Func<string, int> powerType)
	{
		foreach (Read r in uses)
		{
			(string applied, string on) = AppliedPower(r);
			int kind = applied == null ? 0 : powerType(applied);
			if (kind != 0 && on != "?")
			{
				Instr next = After(r);
				bool negated = next.Op == "neg" || next.Calls("op_UnaryNegation", "Decimal");
				int sign = ((kind == 1) == (on == "self") ? 1 : -1) * (negated ? -1 : 1);
				return new Verdict(sign, "power amount (" + applied + " on " + on + (negated ? ", negated" : "") + ")");
			}
		}
		return null;
	}

	/// <summary>The power doesn't stack: it's on or off (Corruption).</summary>
	public static bool OnOrOff(ItemCode power) =>
		power.Methods.Any(m =>
			m.Name == "get_StackType" && m.Body.Count > 0 && Il.ConstValue(m.Body, m.Body.Count - 2) == SingleStack
		);

	/// <summary>The game's PowerStackType number for a power that is only on or off.</summary>
	private const int SingleStack = 2;

	/// <summary>
	/// A power's amount does something: its code reads it (Amount, AmountOnTurnStart) or counts it down
	/// (PowerCmd.Decrement: uses or turns left, as for "your next Skill is free" or "Retain your hand this turn").
	/// </summary>
	public static bool AmountMatters(ItemCode power, Func<string, ItemCode> powerCode, int hops = 3)
	{
		// Tank only hands its amount to Guarded, which doesn't read it.
		bool HandedOn(MethodCode m, int at) =>
			AppliedPower(
				new Read
				{
					Method = m,
					Var = "",
					Start = at,
					End = at,
				}
			).Power
				is string next
			&& hops > 0
			&& powerCode(next) is ItemCode code
			&& !AmountMatters(code, powerCode, hops - 1);
		return power?.Methods.Any(m =>
				!m.Name.StartsWith("get_", StringComparison.Ordinal)
				&& Enumerable
					.Range(0, m.Body.Count)
					.Any(i =>
						m.Body[i].IsCall
						&& (
							m.Body[i].Method is "get_Amount" or "get_AmountOnTurnStart" && !HandedOn(m, i)
							|| m.Body[i].Type == "PowerCmd" && m.Body[i].Method == "Decrement"
						)
					)
			) == true;
	}

	/// <summary>The game's TargetType numbers for a player other than you.</summary>
	private const int AnyAlly = 6,
		AllAllies = 7;

	/// <summary>The card is played on a teammate (Soulbound): what it targets is a friend, not an enemy.</summary>
	public static bool AimsAtAlly(ItemCode item) =>
		item
			.Methods.Where(m => m.Owner == ".ctor")
			.Any(m =>
				Enumerable
					.Range(0, m.Body.Count)
					.Any(i =>
						m.Body[i].Method == ".ctor"
						&& Array.IndexOf(m.Body[i].ParamTypes, "TargetType") is int arg and >= 0
						&& Il.ArgSpan(m.Body, i, arg) is { Start: >= 0 } span
						&& Il.ConstValue(m.Body, span.End) is AnyAlly or AllAllies
					)
			);

	// ---------------------------------------------------------------- a count that must stay at 1 or more

	private static readonly string[] CountWords = { "Needed", "Required", "Interval" };

	/// <summary>
	/// A lowered count that breaks at 0: the code divides by it (Chain in Sleeve's plays % ShivsNeeded would throw), or
	/// waits for a count to equal it (Metronome's OrbsChanneled == OrbCount would never happen), or its name says it's
	/// how many are needed.
	/// </summary>
	public static bool StopsAtOne(ItemCode item, string var) =>
		CountWords.Any(w => var.Contains(w))
		|| Reads(item).Any(r => r.Var == var && r.Method.Name != "OnUpgrade" && BreaksAtZero(item, r.Method, r.End, 5));

	/// <summary>
	/// Whether the value pushed at <paramref name="at"/> ends up as a divisor or one side of an equality, followed
	/// through locals, fields, adding or subtracting, and the item's own properties and helpers.
	/// </summary>
	private static bool BreaksAtZero(ItemCode item, MethodCode m, int at, int hops)
	{
		List<Instr> body = m.Body;
		int use = hops > 0 ? Il.Consumer(body, at) : -1;
		if (use < 0)
		{
			return false;
		}
		Instr x = body[use];
		bool IsPart(int start, int end) => start >= 0 && start <= at && at <= end;
		if (Il.IsDivide(x))
		{
			(int start, int end) = Il.OperandSpan(body, use, 1, 2);
			return IsPart(start, end);
		}
		bool equality =
			x.Op is "ceq"
			|| x.Op.StartsWith("beq", StringComparison.Ordinal)
			|| x.Op.StartsWith("bne", StringComparison.Ordinal)
			|| x.IsCall && x.Type == "Decimal" && x.Method is "op_Equality" or "op_Inequality";
		if (equality)
		{
			return true;
		}
		bool Follow(MethodCode where, Func<Instr, bool> reads) =>
			Enumerable
				.Range(0, where.Body.Count)
				.Any(i => reads(where.Body[i]) && BreaksAtZero(item, where, i, hops - 1));
		if (x.Op.StartsWith("stloc", StringComparison.Ordinal))
		{
			return Follow(m, y => y.Op.StartsWith("ldloc", StringComparison.Ordinal) && y.Local == x.Local);
		}
		// Math.Max(1, count): the code keeps it at 1 itself, so a step to 0 would change nothing.
		bool clamped = x.Calls("Max", "Math") || x.Calls("Min", "Math");
		if (Il.IsSubtract(x) || x.Op == "add" || x.Calls("op_Addition", "Decimal") || clamped)
		{
			return BreaksAtZero(item, m, use, hops - 1);
		}
		if (x.Op == "ret")
		{
			return item.Methods.Any(caller =>
				Follow(caller, y => y.IsCall && y.Method == m.Name && y.Type == item.Name)
			);
		}
		if (!x.IsCall || x.Method == null)
		{
			return false;
		}
		// Passed to one of the item's own methods (or a base class's): what it does with that argument.
		int arg = Enumerable
			.Range(0, x.ParamTypes.Length)
			.FirstOrDefault(k => Il.ArgSpan(body, use, k) is var s && IsPart(s.Start, s.End), -1);
		string param = arg >= 0 && arg < x.ParamNames.Length ? x.ParamNames[arg] : null;
		return !string.IsNullOrEmpty(param)
			&& item.Methods.Any(callee =>
				callee.Name == x.Method
				&& Follow(callee, y => y.Op.StartsWith("ldarg", StringComparison.Ordinal) && y.Str == param)
			);
	}

	// ---------------------------------------------------------------- a plain value's name (mods)

	private static readonly string[] WorseWords =
	{
		"Needed",
		"Required",
		"Threshold",
		"Interval",
		"Cooldown",
		"Delay",
		"Lost",
		"Loss",
		"Penalty",
	};

	private static readonly string[] BetterWords =
	{
		"Percent",
		"Multiplier",
		"Bonus",
		"Count",
		"Replays",
		"Repeat",
		"Times",
		"Stacks",
		"Charges",
		"Chance",
		"Heal",
		"Hp",
		"Plating",
		"Lightning",
		"Orbs",
		"Slots",
		"Arrows",
		"Souls",
		"Shivs",
		"Stars",
		"Forge",
		"Summon",
		"Gain",
		"Damage",
		"Block",
		"Energy",
		"Gold",
		"Cards",
		"Draw",
		"Potion",
		"Doom",
		"Strength",
		"Dexterity",
		"Focus",
		"Vigor",
		"Thorns",
		"Regen",
		"Artifact",
		"Hits",
	};

	private static readonly string[] RequirementNouns = { "Attacks", "Plays", "Turns", "EnemyMaxHp", "CardsPlayed" };

	/// <summary>+1 / -1 from a plain value's name, 0 when the name doesn't say.</summary>
	public static int NameSign(string name)
	{
		bool Has(string w) => name.IndexOf(w, StringComparison.Ordinal) >= 0;
		if (Has("Hp") && Has("Threshold"))
		{
			return 0;
		}
		if (WorseWords.Any(Has))
		{
			return -1;
		}
		if (name == "CostReduction" || Has("Discount"))
		{
			return 1;
		}
		if (Has("Reduction") || Has("Scale"))
		{
			return 0;
		}
		if (Has("Cost"))
		{
			return -1;
		}
		if (name.StartsWith("Min", StringComparison.Ordinal))
		{
			return 0;
		}
		int per = name.IndexOf("Per", StringComparison.Ordinal);
		if (per > 0 && per + 3 < name.Length && char.IsUpper(name[per + 3]))
		{
			string before = name.Substring(0, per);
			return RequirementNouns.Contains(before) ? -1
				: BetterWords.Any(w => before.Contains(w)) ? 1
				: 0;
		}
		return BetterWords.Any(Has) ? 1 : 0;
	}

	// ---------------------------------------------------------------- reads

	public static IEnumerable<Read> Reads(ItemCode item)
	{
		HashSet<string> names = new HashSet<string>(item.Vars.Select(x => x.Name));
		foreach (MethodCode m in item.Methods)
		{
			List<Instr> body = m.Body;
			for (int i = 0; i < body.Count; i++)
			{
				Instr x = body[i];
				if (
					!x.IsCall
					|| x.Type != "DynamicVarSet"
					|| x.Method == null
					|| !x.Method.StartsWith("get_", StringComparison.Ordinal)
				)
				{
					continue;
				}
				string name = null;
				int start = i;
				if (x.Method == "get_Item" && i > 0 && body[i - 1].Op == "ldstr")
				{
					name = body[i - 1].Str;
					start = i - 1;
				}
				else if (x.Method is not ("get_Item" or "get_Keys" or "get_Values" or "get_Count"))
				{
					name = Resolve(x.Method.Substring(4), names);
				}
				if (name == null)
				{
					continue;
				}
				int end =
					(
						i + 1 < body.Count
						&& body[i + 1].IsCall
						&& body[i + 1].Method is "get_BaseValue" or "get_IntValue"
					)
						? i + 1
						: i;
				yield return new Read
				{
					Method = m,
					Var = name,
					Start = start,
					End = end,
				};
			}
		}
	}

	private static string Resolve(string name, ISet<string> names) =>
		names.Contains(name) ? name : new[] { name + "Power", name + "Var" }.FirstOrDefault(names.Contains) ?? name;

	// ---------------------------------------------------------------- the game's own upgrade

	private static int UpgradeSign(ItemCode item, string var)
	{
		foreach (MethodCode m in item.Methods.Where(x => x.Name == "OnUpgrade"))
		{
			List<Read> reads = Reads(new ItemCode { Methods = { m }, Vars = item.Vars }).ToList();
			for (int i = 0; i < m.Body.Count; i++)
			{
				if (!(m.Body[i].IsCall && m.Body[i].Method == "UpgradeValueBy"))
				{
					continue;
				}
				Read r = reads.LastOrDefault(x => x.End < i);
				if (r?.Var == var && StepBefore(m.Body, r.End, i) is decimal step && step != 0)
				{
					return Math.Sign(step);
				}
			}
		}
		return 0;
	}

	/// <summary>The last constant between a value's read and its UpgradeValueBy call.</summary>
	private static decimal? StepBefore(List<Instr> body, int from, int call)
	{
		for (int k = call - 1; k > from; k--)
		{
			if (Il.ConstValue(body, k) is decimal d)
			{
				return d;
			}
		}
		return null;
	}

	// ---------------------------------------------------------------- hurts you

	private static bool HurtsOwner(Read r)
	{
		List<Instr> body = r.Method.Body;
		for (int i = r.End + 1; i < body.Count && i <= r.End + 25; i++)
		{
			Instr x = body[i];
			if (!x.IsCall)
			{
				continue;
			}
			if (x.Type == "PlayerCmd" && x.Method.StartsWith("Lose", StringComparison.Ordinal))
			{
				// The value is one of the Lose call\'s arguments.
				return Enumerable
					.Range(0, x.ParamTypes.Length)
					.Select(a => Il.ArgSpan(body, i, a))
					.Any(arg => arg.Start >= 0 && arg.Start <= r.Start && r.End <= arg.End);
			}
			if (x.Type == "CreatureCmd" && x.Method == "Damage" && x.ParamTypes.Length >= 3)
			{
				int amountArg = x.ParamTypes[0].Contains("Context") ? 2 : 1;
				var target = Il.ArgSpan(body, i, amountArg - 1);
				var amount = Il.ArgSpan(body, i, amountArg);
				return amount.Start <= r.Start
					&& r.End <= amount.End
					&& target.Start >= 0
					&& body[target.End].IsCall
					&& body[target.End].Method == "get_Creature"
					&& IsOwnerCreature(body, target.Start, target.End);
			}
		}
		return false;
	}

	/// <summary>The span reads the owner's creature: an Owner getter, then Creature.</summary>
	private static bool IsOwnerCreature(List<Instr> body, int start, int end)
	{
		bool owner = false;
		for (int i = start; i <= end; i++)
		{
			owner |= body[i].IsCall && body[i].Method == "get_Owner";
			if (owner && body[i].IsCall && body[i].Method == "get_Creature")
			{
				return true;
			}
		}
		return false;
	}

	// ---------------------------------------------------------------- powers

	/// <summary>PowerCmd.Apply&lt;P&gt;, or a mod's PowerCmd wrapper of it.</summary>
	public static bool IsApplyPower(Instr x) =>
		x.Method == "Apply" && x.Type != null && x.Type.Contains("PowerCmd") && x.ParamTypes.Length >= 2;

	/// <summary>"self" or "enemy" when every call that applies the power agrees, else null.</summary>
	public static string PowerTarget(ItemCode item, string power)
	{
		HashSet<string> targets = new HashSet<string>();
		HashSet<string> helpers = new HashSet<string>(item.Methods.Select(m => m.Name));
		foreach (MethodCode m in item.Methods)
		{
			for (int i = 0; i < m.Body.Count; i++)
			{
				Instr x = m.Body[i];
				if (!x.IsCall || x.GenericArgs.Length != 1 || x.GenericArgs[0] != power)
				{
					continue;
				}
				if (IsApplyPower(x))
				{
					targets.Add(ApplyTarget(m.Body, i));
				}
				else if (x.Method != null && helpers.Contains(x.Method))
				{
					foreach (MethodCode h in item.Methods.Where(h => h.Name == x.Method || h.Owner == x.Method))
					{
						for (int j = 0; j < h.Body.Count; j++)
						{
							if (h.Body[j].IsCall && h.Body[j].GenericArgs.Length == 1 && IsApplyPower(h.Body[j]))
							{
								targets.Add(ApplyTarget(h.Body, j));
							}
						}
					}
				}
			}
		}
		return (targets.Count == 1 && !targets.Contains("?")) ? targets.First() : null;
	}

	/// <summary>The power a read value is the amount of, and its target; (null, null) if none.</summary>
	public static (string Power, string Target) AppliedPower(Read r)
	{
		List<Instr> body = r.Method.Body;
		for (int i = r.End + 1; i < body.Count && i <= r.End + 30; i++)
		{
			Instr x = body[i];
			if (!x.IsCall || x.GenericArgs.Length != 1 || !IsApplyPower(x))
			{
				continue;
			}
			int target = Array.FindIndex(x.ParamTypes, p => p is "Creature" or "IEnumerable");
			(int Start, int End) amount =
				(target < 0 || target + 1 >= x.ParamTypes.Length) ? (-1, -1) : Il.ArgSpan(body, i, target + 1);
			return (amount.Start >= 0 && amount.Start <= r.Start && r.End <= amount.End)
				? (x.GenericArgs[0], ApplyTarget(body, i))
				: (null, null);
		}
		return (null, null);
	}

	private const int EnemySide = 2;

	/// <summary>Who an Apply call targets: "self", "enemy" or "?".</summary>
	public static string ApplyTarget(List<Instr> body, int i)
	{
		int arg = Array.FindIndex(body[i].ParamTypes, p => p is "Creature" or "IEnumerable");
		if (arg < 0)
		{
			return "?";
		}
		var span = Il.ArgSpan(body, i, arg);
		if (span.Start < 0)
		{
			return "?";
		}
		string target = Classify(body, span.Start, span.End);
		if (target == "?" && CheckedEnemy(body, span.Start, span.End, i))
		{
			return "enemy";
		}
		// A loop variable over an enemy list (foreach (Creature c in ...HittableEnemies)).
		if (
			target == "?"
			&& span.Start == span.End
			&& body[span.Start].Op.StartsWith("ldloc", StringComparison.Ordinal)
			&& LoopsOverEnemies(body, body[span.Start].Local)
		)
		{
			return "enemy";
		}
		return target;
	}

	/// <summary>The local is filled from an enemy collection's enumerator (get_Current after an enemies getter).</summary>
	private static bool LoopsOverEnemies(List<Instr> body, int? local)
	{
		for (int i = 1; i < body.Count; i++)
		{
			if (
				body[i].Op.StartsWith("stloc", StringComparison.Ordinal)
				&& body[i].Local == local
				&& body[i - 1].IsCall
				&& body[i - 1].Method == "get_Current"
			)
			{
				return body.Take(i).Any(y => y.IsCall && y.Method != null && y.Method.Contains("nem"));
			}
		}
		return body.Any(y => y.IsCall && y.Method != null && y.Method.Contains("nem"));
	}

	/// <summary>
	/// The target (the span <paramref name="start"/>..<paramref name="end"/>) is checked to be an enemy before the
	/// Apply call: the same loads appear earlier followed by `.Side == Enemy`, and the other side skips the Apply.
	/// </summary>
	private static bool CheckedEnemy(List<Instr> body, int start, int end, int apply)
	{
		int length = end - start + 1;
		bool SameLoads(int copy) =>
			Enumerable
				.Range(0, length)
				.All(k =>
					!body[copy + k].IsCall
					&& body[copy + k].Op == body[start + k].Op
					&& body[copy + k].Str == body[start + k].Str
					&& body[copy + k].Num == body[start + k].Num
				);
		for (int copy = 0; copy + length + 2 < apply; copy++)
		{
			if (copy == start || !SameLoads(copy))
			{
				continue;
			}
			Instr call = body[copy + length];
			Instr value = body[copy + length + 1];
			Instr branch = body[copy + length + 2];
			if (!call.IsCall || call.Method != "get_Side" || value.Num != EnemySide || !branch.Target.HasValue)
			{
				continue;
			}
			int to = branch.Target.Value;
			if (
				(branch.Op.StartsWith("bne", StringComparison.Ordinal) && (to > apply || Il.Exits(body[to])))
				|| (
					branch.Op.StartsWith("beq", StringComparison.Ordinal)
					&& to <= apply
					&& copy + length + 3 < body.Count
					&& Il.Exits(body[copy + length + 3])
				)
			)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>Who the target span reads: "self" (the owner or the player's creature), "enemy", or "?".</summary>
	private static string Classify(List<Instr> body, int start, int end)
	{
		if (IsOwnerCreature(body, start, end))
		{
			return "self";
		}
		for (int i = start; i < end; i++)
		{
			if (
				body[i].Str != null
				&& body[i].Str.IndexOf("player", StringComparison.OrdinalIgnoreCase) >= 0
				&& body[i + 1].IsCall
				&& body[i + 1].Method == "get_Creature"
			)
			{
				return "self";
			}
		}
		for (int i = start; i <= end; i++)
		{
			Instr x = body[i];
			if (x.IsCall && x.Method == "get_Target")
			{
				return "enemy";
			}
			foreach (string n in new[] { x.Str, x.Method })
			{
				if (
					n != null
					&& (
						n.Contains("Target")
						|| n.Contains("nem")
						|| n.StartsWith("<item>", StringComparison.Ordinal)
						|| n.StartsWith("<e>", StringComparison.Ordinal)
					)
				)
				{
					return "enemy";
				}
			}
		}
		return "?";
	}

	// ---------------------------------------------------------------- damage you take (mods)

	/// <summary>
	/// The game hook a method is: its name without an interface's in front (a mod's own hooks are often explicit
	/// implementations: "IHealing.ModifyHealingMultiplicative") or a mod wrapper's "Compat" behind.
	/// </summary>
	public static string Hook(string method)
	{
		string hook = method.Substring(method.LastIndexOf('.') + 1);
		return hook.EndsWith("Compat", StringComparison.Ordinal) ? hook.Substring(0, hook.Length - 6) : hook;
	}

	/// <summary>The value read is what a damage hook returns for damage an enemy deals.</summary>
	public static bool IsDamageTaken(ItemCode item, Read r)
	{
		string hook = Hook(r.Method.Owner ?? r.Method.Name);
		List<Instr> body = r.Method.Body;
		int next = Il.SkipCasts(body, r.End + 1);
		if (
			hook is not ("ModifyDamageMultiplicative" or "ModifyDamageAdditive")
			|| next >= body.Count
			|| body[next].Op != "ret"
		)
		{
			return false;
		}
		for (int j = r.Start - 1; j >= 0; j--)
		{
			Instr br = body[j];
			if (!br.Target.HasValue || br.Op is "br" or "br.s" || br.Op.StartsWith("leave", StringComparison.Ordinal))
			{
				continue;
			}
			int to = br.Target.Value;
			bool takenReaches = to <= r.Start && to > j && !body.Skip(to).Take(r.Start - to).Any(Il.Exits);
			bool fallReaches = to > r.End && !body.Skip(j + 1).Take(r.Start - j - 1).Any(Il.Exits);
			if (!takenReaches && !fallReaches)
			{
				return false;
			}
			if (
				j >= 3
				&& body[j - 1].Num == EnemySide
				&& body[j - 2].IsCall
				&& body[j - 2].Method == "get_Side"
				&& IsDealer(body[j - 3])
				&& (
					(br.Op.StartsWith("bne", StringComparison.Ordinal) && fallReaches)
					|| (br.Op.StartsWith("beq", StringComparison.Ordinal) && takenReaches)
				)
			)
			{
				return true;
			}
			bool onTrue =
				br.Op.StartsWith("brtrue", StringComparison.Ordinal)
				|| br.Op.StartsWith("brinst", StringComparison.Ordinal);
			bool onFalse =
				br.Op.StartsWith("brfalse", StringComparison.Ordinal)
				|| br.Op.StartsWith("brnull", StringComparison.Ordinal)
				|| br.Op.StartsWith("brzero", StringComparison.Ordinal);
			if (
				j >= 1
				&& body[j - 1].IsCall
				&& ((onTrue && takenReaches) || (onFalse && fallReaches))
				&& HelperNeedsEnemyDealer(item, body, j - 1)
			)
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsDealer(Instr x) => x.Op.StartsWith("ldarg", StringComparison.Ordinal) && x.Str == "dealer";

	private static bool HelperNeedsEnemyDealer(ItemCode item, List<Instr> body, int call)
	{
		Instr x = body[call];
		MethodCode helper = item.Methods.FirstOrDefault(m => m.Name == x.Method && m.Owner == x.Method);
		if (helper == null)
		{
			return false;
		}
		for (int k = 0; k < x.ParamTypes.Length; k++)
		{
			var span = Il.ArgSpan(body, call, k);
			if (span.Start < 0 || span.Start != span.End || !IsDealer(body[span.Start]))
			{
				continue;
			}
			string argOp = "ldarg." + (k + (Il.IsInstanceCall(x) ? 1 : 0));
			List<Instr> h = helper.Body;
			for (int i = 0; i + 3 < h.Count; i++)
			{
				if (
					(h[i].Op == argOp || IsDealer(h[i]))
					&& h[i + 1].IsCall
					&& h[i + 1].Method == "get_Side"
					&& h[i + 2].Num == EnemySide
					&& h[i + 3].Op.StartsWith("bne", StringComparison.Ordinal)
					&& h[i + 3].Target is int t
					&& t + 1 < h.Count
					&& h[t].Num == 0
					&& h[t + 1].Op == "ret"
				)
				{
					return true;
				}
			}
		}
		return false;
	}
}
