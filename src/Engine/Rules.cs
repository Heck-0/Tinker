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
	public int Start, End;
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
		["DamageVar"] = 1, ["BlockVar"] = 1, ["CardsVar"] = 1, ["EnergyVar"] = 1, ["HealVar"] = 1, ["GoldVar"] = 1,
		["MaxHpVar"] = 1, ["StarsVar"] = 1, ["ForgeVar"] = 1, ["SummonVar"] = 1, ["OstyDamageVar"] = 1,
		["ExtraDamageVar"] = 1, ["HitCountVar"] = 1, ["RepeatVar"] = 1, ["HpLossVar"] = -1,
		["CalculationBaseVar"] = 1, ["CalculationExtraVar"] = 1
	};

	private static readonly HashSet<string> Derived = new HashSet<string> { "CalculatedDamageVar", "CalculatedBlockVar", "IfUpgradedVar" };

	/// <summary>Read by the game's damage / block formula by name, outside the item's own code.</summary>
	private static readonly HashSet<string> ReadByFormula = new HashSet<string> { "CalculationBaseVar", "CalculationExtraVar", "ExtraDamageVar" };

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
		if (reads.Any(r => Il.IsDivide(r.Method.Body.ElementAtOrDefault(Il.SkipCasts(r.Method.Body, r.End + 1)) ?? new Instr()))
			|| reads.Any(r => r.Method.Name.StartsWith("get_", StringComparison.Ordinal) && r.Method.Name.EndsWith("Threshold", StringComparison.Ordinal)))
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
		if (reads.Any(r => Il.IsSubtract(r.Method.Body.ElementAtOrDefault(Il.SkipCasts(r.Method.Body, r.End + 1)) ?? new Instr())))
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
				return new Verdict((kind == 1) == (target == "self") ? 1 : -1, "power (" + (kind == 1 ? "buff" : "debuff") + " on " + target + ")");
			}
			return new Verdict(0, kind != 0 ? "power (target unclear)" : "power (type unclear)");
		}
		return new Verdict(0, "unknown");
	}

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
				Instr next = r.Method.Body.ElementAtOrDefault(Il.SkipCasts(r.Method.Body, r.End + 1)) ?? new Instr();
				bool negated = next.Op == "neg" || next.IsCall && next.Type == "Decimal" && next.Method == "op_UnaryNegation";
				int sign = ((kind == 1) == (on == "self") ? 1 : -1) * (negated ? -1 : 1);
				return new Verdict(sign, "power amount (" + applied + " on " + on + (negated ? ", negated" : "") + ")");
			}
		}
		return null;
	}

	/// <summary>
	/// A power's amount does something: its code reads it (Amount, AmountOnTurnStart) or counts it down
	/// (PowerCmd.Decrement: uses or turns left, as for "your next Skill is free" or "Retain your hand this turn").
	/// </summary>
	public static bool AmountMatters(ItemCode power) => power?.Methods.Any(m => !m.Name.StartsWith("get_", StringComparison.Ordinal)
		&& m.Body.Any(x => x.IsCall && (x.Method is "get_Amount" or "get_AmountOnTurnStart" || x.Type == "PowerCmd" && x.Method == "Decrement"))) == true;

	// ---------------------------------------------------------------- a plain value's name (mods)

	private static readonly string[] WorseWords = { "Needed", "Required", "Threshold", "Interval", "Cooldown", "Delay", "Lost", "Loss", "Penalty" };

	private static readonly string[] BetterWords =
	{
		"Percent", "Multiplier", "Bonus", "Count", "Replays", "Repeat", "Times", "Stacks", "Charges", "Chance", "Heal", "Hp",
		"Plating", "Lightning", "Orbs", "Slots", "Arrows", "Souls", "Shivs", "Stars", "Forge", "Summon", "Gain", "Damage",
		"Block", "Energy", "Gold", "Cards", "Draw", "Potion", "Doom", "Strength", "Dexterity", "Focus", "Vigor", "Thorns",
		"Regen", "Artifact", "Hits"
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
			return RequirementNouns.Contains(before) ? -1 : BetterWords.Any(w => before.Contains(w)) ? 1 : 0;
		}
		return BetterWords.Any(Has) ? 1 : 0;
	}

	// ---------------------------------------------------------------- reads

	public static IEnumerable<Read> Reads(ItemCode item)
	{
		HashSet<string> names = new HashSet<string>(item.Vars.Select(x => x.Name));
		foreach (MethodCode m in item.Methods)
		{
			List<Instr> b = m.Body;
			for (int i = 0; i < b.Count; i++)
			{
				Instr x = b[i];
				if (!x.IsCall || x.Type != "DynamicVarSet" || x.Method == null || !x.Method.StartsWith("get_", StringComparison.Ordinal))
				{
					continue;
				}
				string name = null;
				int start = i;
				if (x.Method == "get_Item" && i > 0 && b[i - 1].Op == "ldstr")
				{
					name = b[i - 1].Str;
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
				int end = (i + 1 < b.Count && b[i + 1].IsCall && b[i + 1].Method is "get_BaseValue" or "get_IntValue") ? i + 1 : i;
				yield return new Read { Method = m, Var = name, Start = start, End = end };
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

	/// <summary>How much the game's own OnUpgrade moves a value (Strike: Damage +3), or 0.</summary>
	public static decimal UpgradeStep(ItemCode item, string var)
	{
		foreach (MethodCode m in item.Methods.Where(x => x.Name == "OnUpgrade"))
		{
			List<Read> reads = Reads(new ItemCode { Methods = { m }, Vars = item.Vars }).ToList();
			for (int i = 0; i < m.Body.Count; i++)
			{
				Read r = reads.LastOrDefault(x => x.End < i);
				if (m.Body[i].IsCall && m.Body[i].Method == "UpgradeValueBy" && r?.Var == var)
				{
					return StepBefore(m.Body, r.End, i) ?? 0m;
				}
			}
		}
		return 0m;
	}

	/// <summary>The last constant between a value's read and its UpgradeValueBy call.</summary>
	private static decimal? StepBefore(List<Instr> b, int from, int call)
	{
		for (int k = call - 1; k > from; k--)
		{
			if (Il.ConstValue(b, k) is decimal d)
			{
				return d;
			}
		}
		return null;
	}

	// ---------------------------------------------------------------- hurts you

	private static bool HurtsOwner(Read r)
	{
		List<Instr> b = r.Method.Body;
		for (int i = r.End + 1; i < b.Count && i <= r.End + 25; i++)
		{
			Instr x = b[i];
			if (!x.IsCall)
			{
				continue;
			}
			if (x.Type == "PlayerCmd" && x.Method.StartsWith("Lose", StringComparison.Ordinal))
			{
				return Enumerable.Range(0, x.ParamTypes.Length).Select(a => Il.ArgSpan(b, i, a)).Any(s => s.Start >= 0 && s.Start <= r.Start && r.End <= s.End);
			}
			if (x.Type == "CreatureCmd" && x.Method == "Damage" && x.ParamTypes.Length >= 3)
			{
				int amountArg = x.ParamTypes[0].Contains("Context") ? 2 : 1;
				(int s, int e) target = Il.ArgSpan(b, i, amountArg - 1);
				(int s, int e) amount = Il.ArgSpan(b, i, amountArg);
				return amount.s <= r.Start && r.End <= amount.e && target.s >= 0 && b[target.e].IsCall && b[target.e].Method == "get_Creature" && IsOwnerCreature(b, target.s, target.e);
			}
		}
		return false;
	}

	private static bool IsOwnerCreature(List<Instr> b, int s, int e)
	{
		bool owner = false;
		for (int i = s; i <= e; i++)
		{
			owner |= b[i].IsCall && b[i].Method == "get_Owner";
			if (owner && b[i].IsCall && b[i].Method == "get_Creature")
			{
				return true;
			}
		}
		return false;
	}

	// ---------------------------------------------------------------- powers

	/// <summary>PowerCmd.Apply&lt;P&gt;, or a mod's PowerCmd wrapper of it.</summary>
	public static bool IsApplyPower(Instr x) => x.Method == "Apply" && x.Type != null && x.Type.Contains("PowerCmd") && x.ParamTypes.Length >= 2;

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
		List<Instr> b = r.Method.Body;
		for (int i = r.End + 1; i < b.Count && i <= r.End + 30; i++)
		{
			Instr x = b[i];
			if (!x.IsCall || x.GenericArgs.Length != 1 || !IsApplyPower(x))
			{
				continue;
			}
			int target = Array.FindIndex(x.ParamTypes, p => p is "Creature" or "IEnumerable");
			(int s, int e) amount = (target < 0 || target + 1 >= x.ParamTypes.Length) ? (-1, -1) : Il.ArgSpan(b, i, target + 1);
			return (amount.s >= 0 && amount.s <= r.Start && r.End <= amount.e) ? (x.GenericArgs[0], ApplyTarget(b, i)) : (null, null);
		}
		return (null, null);
	}

	private const int EnemySide = 2;

	/// <summary>Who an Apply call targets: "self", "enemy" or "?".</summary>
	public static string ApplyTarget(List<Instr> b, int i)
	{
		int arg = Array.FindIndex(b[i].ParamTypes, p => p is "Creature" or "IEnumerable");
		if (arg < 0)
		{
			return "?";
		}
		(int s, int e) span = Il.ArgSpan(b, i, arg);
		if (span.s < 0)
		{
			return "?";
		}
		string target = Classify(b, span.s, span.e);
		if (target == "?" && CheckedEnemy(b, span.s, span.e, i))
		{
			return "enemy";
		}
		// A loop variable over an enemy list (foreach (Creature c in ...HittableEnemies)).
		if (target == "?" && span.s == span.e && b[span.s].Op.StartsWith("ldloc", StringComparison.Ordinal) && LoopsOverEnemies(b, b[span.s].Local))
		{
			return "enemy";
		}
		return target;
	}

	/// <summary>The local is filled from an enemy collection's enumerator (get_Current after an enemies getter).</summary>
	private static bool LoopsOverEnemies(List<Instr> b, int? local)
	{
		for (int i = 1; i < b.Count; i++)
		{
			if (b[i].Op.StartsWith("stloc", StringComparison.Ordinal) && b[i].Local == local && b[i - 1].IsCall && b[i - 1].Method == "get_Current")
			{
				return b.Take(i).Any(y => y.IsCall && y.Method != null && y.Method.Contains("nem"));
			}
		}
		return b.Any(y => y.IsCall && y.Method != null && y.Method.Contains("nem"));
	}

	private static bool CheckedEnemy(List<Instr> b, int s, int e, int apply)
	{
		int length = e - s + 1;
		for (int c = 0; c + length + 2 < apply; c++)
		{
			if (c == s || !Enumerable.Range(0, length).All(k => !b[c + k].IsCall && b[c + k].Op == b[s + k].Op && b[c + k].Str == b[s + k].Str && b[c + k].Num == b[s + k].Num))
			{
				continue;
			}
			Instr call = b[c + length], value = b[c + length + 1], branch = b[c + length + 2];
			if (!call.IsCall || call.Method != "get_Side" || value.Num != EnemySide || !branch.Target.HasValue)
			{
				continue;
			}
			int to = branch.Target.Value;
			if ((branch.Op.StartsWith("bne", StringComparison.Ordinal) && (to > apply || Il.Exits(b[to])))
				|| (branch.Op.StartsWith("beq", StringComparison.Ordinal) && to <= apply && c + length + 3 < b.Count && Il.Exits(b[c + length + 3])))
			{
				return true;
			}
		}
		return false;
	}

	private static string Classify(List<Instr> b, int s, int e)
	{
		if (IsOwnerCreature(b, s, e))
		{
			return "self";
		}
		for (int i = s; i < e; i++)
		{
			if (b[i].Str != null && b[i].Str.IndexOf("player", StringComparison.OrdinalIgnoreCase) >= 0 && b[i + 1].IsCall && b[i + 1].Method == "get_Creature")
			{
				return "self";
			}
		}
		for (int i = s; i <= e; i++)
		{
			Instr x = b[i];
			if (x.IsCall && x.Method == "get_Target")
			{
				return "enemy";
			}
			foreach (string n in new[] { x.Str, x.Method })
			{
				if (n != null && (n.Contains("Target") || n.Contains("nem") || n.StartsWith("<item>", StringComparison.Ordinal) || n.StartsWith("<e>", StringComparison.Ordinal)))
				{
					return "enemy";
				}
			}
		}
		return "?";
	}

	// ---------------------------------------------------------------- damage you take (mods)

	private static bool IsDamageTaken(ItemCode item, Read r)
	{
		string hook = r.Method.Owner ?? r.Method.Name;
		if (hook.EndsWith("Compat", StringComparison.Ordinal))
		{
			hook = hook.Substring(0, hook.Length - 6);
		}
		List<Instr> b = r.Method.Body;
		int next = Il.SkipCasts(b, r.End + 1);
		if (hook is not ("ModifyDamageMultiplicative" or "ModifyDamageAdditive") || next >= b.Count || b[next].Op != "ret")
		{
			return false;
		}
		for (int j = r.Start - 1; j >= 0; j--)
		{
			Instr br = b[j];
			if (!br.Target.HasValue || br.Op is "br" or "br.s" || br.Op.StartsWith("leave", StringComparison.Ordinal))
			{
				continue;
			}
			int to = br.Target.Value;
			bool takenReaches = to <= r.Start && to > j && !b.Skip(to).Take(r.Start - to).Any(Il.Exits);
			bool fallReaches = to > r.End && !b.Skip(j + 1).Take(r.Start - j - 1).Any(Il.Exits);
			if (!takenReaches && !fallReaches)
			{
				return false;
			}
			if (j >= 3 && b[j - 1].Num == EnemySide && b[j - 2].IsCall && b[j - 2].Method == "get_Side" && IsDealer(b[j - 3])
				&& ((br.Op.StartsWith("bne", StringComparison.Ordinal) && fallReaches) || (br.Op.StartsWith("beq", StringComparison.Ordinal) && takenReaches)))
			{
				return true;
			}
			bool onTrue = br.Op.StartsWith("brtrue", StringComparison.Ordinal) || br.Op.StartsWith("brinst", StringComparison.Ordinal);
			bool onFalse = br.Op.StartsWith("brfalse", StringComparison.Ordinal) || br.Op.StartsWith("brnull", StringComparison.Ordinal) || br.Op.StartsWith("brzero", StringComparison.Ordinal);
			if (j >= 1 && b[j - 1].IsCall && ((onTrue && takenReaches) || (onFalse && fallReaches)) && HelperNeedsEnemyDealer(item, b, j - 1))
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsDealer(Instr x) => x.Op.StartsWith("ldarg", StringComparison.Ordinal) && x.Str == "dealer";

	private static bool HelperNeedsEnemyDealer(ItemCode item, List<Instr> b, int call)
	{
		Instr x = b[call];
		MethodCode helper = item.Methods.FirstOrDefault(m => m.Name == x.Method && m.Owner == x.Method);
		if (helper == null)
		{
			return false;
		}
		for (int k = 0; k < x.ParamTypes.Length; k++)
		{
			(int s, int e) span = Il.ArgSpan(b, call, k);
			if (span.s < 0 || span.s != span.e || !IsDealer(b[span.s]))
			{
				continue;
			}
			string argOp = "ldarg." + (k + (Il.IsInstanceCall(x) ? 1 : 0));
			List<Instr> h = helper.Body;
			for (int i = 0; i + 3 < h.Count; i++)
			{
				if ((h[i].Op == argOp || IsDealer(h[i])) && h[i + 1].IsCall && h[i + 1].Method == "get_Side" && h[i + 2].Num == EnemySide
					&& h[i + 3].Op.StartsWith("bne", StringComparison.Ordinal) && h[i + 3].Target is int t && t + 1 < h.Count && h[t].Num == 0 && h[t + 1].Op == "ret")
				{
					return true;
				}
			}
		}
		return false;
	}
}
