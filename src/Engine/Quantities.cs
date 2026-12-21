using System;
using System.Collections.Generic;
using System.Linq;

namespace Tinker.Engine;

/// <summary>
/// A hard-coded number as one quantity, not one spot: every place in the class that works on the same thing (a field,
/// a property, a DynamicVar) with that number or the one right below it (a counter of N also checks N-1: Pen Nib's
/// 10s and 9s). Each place keeps its distance from the quantity's size (<see cref="ValueDef.Base"/>), so Store.Const
/// moves them together. A quantity is offered only when every place can find the item it belongs to, and when
/// something besides a display (the counter shown on the icon, the glow) uses it; otherwise it's rejected, with why.
/// </summary>
public static partial class Values
{
	/// <summary>What a number works on: "f:field", "p:Type.Property", "v:Var", or null when it can't be told.</summary>
	private static string Subject(ItemCode item, List<Instr> body, int at)
	{
		int use = Il.Consumer(body, at);
		if (use < 0)
		{
			return null;
		}
		Instr x = body[use];
		int start = Il.ConstStart(body, at);
		// Stored: the number a field or a var starts from or resets to (Automation's cardsLeft = 10).
		string stored = Stored(item, body, use);
		if (stored != null)
		{
			return stored;
		}
		int pops = x.IsCall ? x.ParamTypes.Length + (Il.IsInstanceCall(x) ? 1 : 0) : x.Pops;
		bool compare =
			Il.CompareOps.Contains(x.Op) || (x.IsCall && x.Type == "Decimal" && Il.CompareMethods.Contains(x.Method));
		bool divide = Il.IsDivide(x);
		bool subtract = Il.IsSubtract(x);
		if (pops != 2 || !(compare || divide || subtract))
		{
			return null;
		}
		int mine = Enumerable
			.Range(0, 2)
			.FirstOrDefault(
				k => Il.OperandSpan(body, use, k, 2) is var s && s.Start >= 0 && s.Start <= start && at <= s.End,
				-1
			);
		// A size, not a step: the divisor (count % N), or N on the left (N - count). A compare takes either side.
		if (mine < 0 || (divide && mine != 1) || (subtract && mine != 0))
		{
			return null;
		}
		(int oStart, int oEnd) = Il.OperandSpan(body, use, 1 - mine, 2);
		string subject = SpanSubject(item, body, oStart, oEnd);
		// count % N stored in a field (Pen Nib's setter: _attacksPlayed = value % 10).
		return subject ?? (divide ? Stored(item, body, Il.Consumer(body, use)) : null);
	}

	/// <summary>What the value consumed at <paramref name="use"/> is stored into: a field, a var's BaseValue, a property.</summary>
	private static string Stored(ItemCode item, List<Instr> body, int use)
	{
		if (use < 0)
		{
			return null;
		}
		Instr x = body[use];
		if (x.Op is "stfld" or "stsfld" && !Compiled(x.Str))
		{
			return Alias(item, "f:" + x.Str);
		}
		if (x.Calls("set_BaseValue") && VarName(body, use) is string var)
		{
			return "v:" + var;
		}
		if (x.IsCall && x.Method?.StartsWith("set_", StringComparison.Ordinal) == true && x.ParamTypes.Length == 1)
		{
			return Alias(item, "p:" + x.Type + "." + x.Method.Substring(4));
		}
		return null;
	}

	/// <summary>What the instructions from <paramref name="start"/> to <paramref name="end"/> read last: a field, a var, a property.</summary>
	private static string SpanSubject(ItemCode item, List<Instr> body, int start, int end)
	{
		for (int i = end; i >= start && i >= 0; i--)
		{
			Instr x = body[i];
			if (x.Op is "ldfld" or "ldsfld" && !Compiled(x.Str))
			{
				return Alias(item, "f:" + x.Str);
			}
			if (!x.IsCall || x.Method == null)
			{
				continue;
			}
			if (x.Method is "get_BaseValue" or "get_IntValue" && VarName(body, i) is string var)
			{
				return "v:" + var;
			}
			if (
				x.Method.StartsWith("get_", StringComparison.Ordinal)
				&& x.ParamTypes.Length == 0
				&& x.Type != "DynamicVarSet"
			)
			{
				return Alias(item, "p:" + x.Type + "." + x.Method.Substring(4));
			}
		}
		return null;
	}

	/// <summary>A compiler's field (a state machine's captured local or `this`): not what the number works on.</summary>
	private static bool Compiled(string field) => field == null || field.StartsWith("<", StringComparison.Ordinal);

	/// <summary>The item's own property that only wraps a field (Pen Nib's AttacksPlayed → _attacksPlayed) is that field.</summary>
	private static string Alias(ItemCode item, string subject)
	{
		if (!subject.StartsWith("p:" + item.Name + ".", StringComparison.Ordinal))
		{
			return subject;
		}
		string name = subject.Substring(item.Name.Length + 3);
		MethodCode get = item.Methods.FirstOrDefault(m => m.Name == "get_" + name);
		List<Instr> real = get?.Body.Where(y => y.Op != "nop").ToList();
		if (real is { Count: 3 } && real[0].Op == "ldarg.0" && real[1].Op == "ldfld" && real[2].Op == "ret")
		{
			return "f:" + real[1].Str;
		}
		return subject;
	}

	/// <summary>Methods that only show a number: the icon's counter and the relic's glow.</summary>
	private static bool IsDisplay(MethodCode m) => m.Owner.Contains("Display") || m.Owner.Contains("Status");

	/// <summary>
	/// Makes <paramref name="seed"/> (a constant found by what its number does) the whole quantity: every place that
	/// works on the same subject with its number or the one below. Returns why it can't be offered, or null.
	/// </summary>
	private static string Quantify(ItemCode item, string owner, ValueDef seed, MethodCode m, int at)
	{
		string subject = Subject(item, m.Body, at);
		List<(Site Site, decimal Value, MethodCode Method)> places = new List<(Site, decimal, MethodCode)>
		{
			(seed.Sites[0], seed.Base, m),
		};
		if (subject != null && seed.Base == Math.Truncate(seed.Base))
		{
			var linked = AllConstants(item)
				.Where(c => c.Value != 0 && Subject(item, c.Method.Body, c.At) == subject)
				.ToList();
			// The size is the seed's number, or the one above it when the seed is the count right before (Pen Nib's 9).
			decimal size = linked.Any(c => c.Value == seed.Base + 1) ? seed.Base + 1 : seed.Base;
			places = linked
				.Where(c => c.Value == size || c.Value == size - 1)
				.Select(c => (c.Site with { Code = owner }, c.Value, c.Method))
				.ToList();
			seed.Base = size;
			seed.Step = StepOf(size);
			seed.Subject = subject;
		}
		// A number the shown counter also uses, written right there (Pen Nib's flash shows 10): the same number.
		HashSet<string> placed = places.Select(p => p.Method.Owner).ToHashSet();
		places.AddRange(
			AllConstants(item)
				.Where(c =>
					c.Value == seed.Base
					&& IsDisplay(c.Method)
					&& placed.Contains(c.Method.Owner)
					&& places.All(p => p.Site != (c.Site with { Code = owner }))
				)
				.Select(c => (c.Site with { Code = owner }, c.Value, c.Method))
		);
		seed.Sites = places.Select(p => p.Site).Distinct().ToList();
		if (places.All(p => IsDisplay(p.Method)))
		{
			return "only shown (" + string.Join(", ", places.Select(p => p.Method.Owner).Distinct()) + ")";
		}
		foreach ((Site site, _, MethodCode method) in places)
		{
			bool reachable =
				method.Reach is Reach.This or Reach.Captured
				|| (method.Reach == Reach.Data && item.Name.EndsWith("Power", StringComparison.Ordinal));
			if (!reachable)
			{
				return "can't tell whose it is in " + method.Owner + " (" + method.Reach + ")";
			}
		}
		return null;
	}

	/// <summary>
	/// A power's vars that only its tooltip shows (never read by its code) holding the quantity's number: Automation's
	/// BaseCards, Orbit's Energy. They take the card's bought value when the card applies the power.
	/// </summary>
	private static List<string> ShownVars(ItemCode power, decimal number)
	{
		bool Read(string var) =>
			power
				.Methods.Where(m => !Skipped(m))
				.Any(m =>
					m.Body.Any(y => y.Op == "ldstr" && y.Str == var)
					|| m.Body.Any(y => y.IsCall && y.Type == "DynamicVarSet" && y.Method == "get_" + var)
				);
		return power.Vars.Where(v => v.Base == number && !Read(v.Name)).Select(v => v.Name).ToList();
	}

	/// <summary>
	/// The named value a hard-coded number is written into: through arithmetic straight into a var's BaseValue
	/// (Winged Boots's Rooms = 3 - used), or into one of the item's properties whose setter writes a var (Genetic
	/// Algorithm's CurrentBlock = 1 + growth, which sets Block). Null when it isn't written into one.
	/// </summary>
	private static string WrittenVar(ItemCode item, List<Instr> body, int at)
	{
		for (int pos = at, hops = 0; hops < 6; hops++)
		{
			int use = Il.Consumer(body, pos);
			if (use < 0)
			{
				return null;
			}
			Instr x = body[use];
			if (x.Calls("set_BaseValue"))
			{
				return VarName(body, use);
			}
			bool arithmetic =
				x.Op is "add" or "sub" or "mul" or "div" or "rem"
				|| (
					x.IsCall
					&& x.Type == "Decimal"
					&& x.Method is "op_Addition" or "op_Subtraction" or "op_Multiply" or "op_Division"
				);
			if (arithmetic)
			{
				pos = use;
				continue;
			}
			if (x.IsCall && x.Type == item.Name && x.Method?.StartsWith("set_", StringComparison.Ordinal) == true)
			{
				MethodCode setter = item.Methods.FirstOrDefault(m => m.Name == x.Method);
				List<string> vars =
					setter == null
						? new List<string>()
						: Enumerable
							.Range(0, setter.Body.Count)
							.Where(k => setter.Body[k].Calls("set_BaseValue"))
							.Select(k => VarName(setter.Body, k))
							.Where(n => n != null)
							.Distinct()
							.ToList();
				return vars.Count == 1 ? vars[0] : null;
			}
			return null;
		}
		return null;
	}

	/// <summary>
	/// A hard-coded number the item's code writes into one of its named values: that value only shows the number
	/// (Winged Boots's {Rooms}, Genetic Algorithm's Block, The Scythe's Damage). It moves with the number, and isn't
	/// sold on its own, since the code would overwrite it.
	/// </summary>
	private static void PairWrittenVars(ItemCode item, List<ValueDef> values, List<ValueDef> constants)
	{
		foreach (ValueDef c in constants.Where(c => c.PairedVar == null && c.Row == null))
		{
			List<string> written = c
				.Sites.Where(s => s.Code == item.Name)
				.Select(s => ConstAt(item, s) is (MethodCode m, int at) ? WrittenVar(item, m.Body, at) : null)
				.Where(n => n != null && item.Vars.Any(v => v.Name == n))
				.Distinct()
				.ToList();
			if (written.Count != 1)
			{
				continue;
			}
			c.PairedVar = written[0];
			c.PairMode = 1;
			values.RemoveAll(v => v.Key == written[0] && v.Sites.Count == 0);
		}
	}

	/// <summary>
	/// The amount passed to CardSelectCmd.FromDeckForEnchantment only previews the enchantment on the cards to pick
	/// (the game's own doc: "Amount of the enchantment to apply"); CardCmd.Enchant applies it. The preview is a place
	/// of the Enchant value in the same method, keeping its distance from it (Pael's Growth previews 1 of Clone 4), so
	/// the preview shows what's applied. With no Enchant value there, it isn't sold: it would change only the preview.
	/// </summary>
	private static void MergeEnchantPreviews(List<ValueDef> constants, List<string> rejected)
	{
		foreach (ValueDef preview in constants.Where(c => c.Feeds == "FromDeckForEnchantment").ToList())
		{
			Site at = preview.Sites[0];
			ValueDef applied = constants.FirstOrDefault(c =>
				c.Feeds == "Enchant"
				&& c.Sites.Any(s => s.Code == at.Code && s.Method == at.Method && s.Owner == at.Owner)
			);
			constants.Remove(preview);
			if (applied == null)
			{
				rejected?.Add(preview.Key + "\t" + preview.Base + "\tonly shown (the enchantment preview)");
				continue;
			}
			applied.Sites.AddRange(preview.Sites.Except(applied.Sites));
		}
	}
}
