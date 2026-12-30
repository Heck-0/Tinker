using System;
using System.Collections.Generic;
using System.Linq;

namespace Tinker.Engine;

/// <summary>One IL instruction, reduced to what the rules need. Built by an adapter (Harmony in game, Cecil in tests).</summary>
public sealed class Instr
{
	public string Op = "";

	/// <summary>ldstr text, a field's name, or an ldarg's parameter name.</summary>
	public string Str;
	public double? Num;

	/// <summary>Declaring type of a called method or accessed field (no namespace, no generic arity).</summary>
	public string Type;
	public string Method;
	public string[] GenericArgs = Array.Empty<string>();
	public string[] ParamTypes = Array.Empty<string>();
	public string[] ParamNames = Array.Empty<string>();

	/// <summary>Branch target, as an index into the same body.</summary>
	public int? Target;
	public int? Local;
	public int Pops,
		Pushes;

	public bool IsCall => Op == "call" || Op == "callvirt" || Op == "newobj";
	public bool IsConst => Op.StartsWith("ldc.", StringComparison.Ordinal) || (Op == "newobj" && Type == "Decimal");

	/// <summary>A call to <paramref name="method"/> (on <paramref name="type"/>, when given).</summary>
	public bool Calls(string method, string type = null) =>
		IsCall && Method == method && (type == null || Type == type);

	public override string ToString() =>
		Op + " " + (Method != null ? Type + "::" + Method : Str ?? Num?.ToString() ?? "");
}

/// <summary>A method body. Owner is the method a compiler-generated state machine or closure belongs to.</summary>
public sealed class MethodCode
{
	public string Name = "",
		Owner = "";
	public List<Instr> Body = new List<Instr>();

	/// <summary>How the running code reaches the item (or power) it belongs to: see <see cref="Reach"/>.</summary>
	public string Reach = Engine.Reach.This;
}

/// <summary>
/// How a method's code reaches the item it belongs to, which decides whether a patched number can find its upgrades:
/// the item's own method (`this`), a state machine's or closure's captured `this`, the constructor of a nested class
/// of its own (a power's private Data, reached only through the power that holds it), or not at all.
/// </summary>
public static class Reach
{
	public const string This = "this",
		Captured = "captured",
		Data = "data",
		None = "none";

	/// <summary>The reach of a nested class's methods, from its parent's: compiler-made or a class of its own.</summary>
	public static string Nested(string parent, bool compilerMade, bool capturesThis) =>
		compilerMade ? (parent is This or Captured && capturesThis ? Captured : None) : Data;
}

/// <summary>A value as the item's CanonicalVars declare it.</summary>
public sealed class VarInfo
{
	public string Name = "",
		Class = "";

	/// <summary>For PowerVar&lt;T&gt;: T's name.</summary>
	public string Power;
	public decimal Base;
}

/// <summary>An item class's code: its methods, its nested types', and for a mod its same-mod base classes'.</summary>
public sealed class ItemCode
{
	public string Name = "";
	public bool Modded;
	public List<MethodCode> Methods = new List<MethodCode>();
	public List<VarInfo> Vars = new List<VarInfo>();
}

public static class Il
{
	/// <summary>Values an opcode pops / pushes, from its StackBehaviour name; -1 for Varpop / Varpush.</summary>
	public static int StackCount(string behaviour) =>
		behaviour switch
		{
			"Pop0" or "Push0" => 0,
			"Varpop" or "Varpush" => -1,
			"Push1_push1"
			or "Pop1_pop1"
			or "Popi_pop1"
			or "Popi_popi"
			or "Popi_popi8"
			or "Popi_popr4"
			or "Popi_popr8"
			or "Popref_pop1"
			or "Popref_popi" => 2,
			"Popi_popi_popi"
			or "Popref_popi_popi"
			or "Popref_popi_popi8"
			or "Popref_popi_popr4"
			or "Popref_popi_popr8"
			or "Popref_popi_popref"
			or "Popref_popi_pop1" => 3,
			_ => 1,
		};

	public static bool IsInstanceCall(Instr x) =>
		x.Op == "callvirt" || (x.Op == "call" && x.Pops > x.ParamTypes.Length);

	/// <summary>
	/// The instructions from <paramref name="start"/> to <paramref name="end"/> inclusive, as ArgSpan and OperandSpan
	/// give them; none when start is -1.
	/// </summary>
	public static IEnumerable<Instr> Slice(List<Instr> body, int start, int end) =>
		start < 0 ? Enumerable.Empty<Instr>() : body.Skip(start).Take(end - start + 1);

	/// <summary>The up to <paramref name="count"/> instructions just before <paramref name="at"/>.</summary>
	public static IEnumerable<Instr> Before(List<Instr> body, int at, int count) =>
		body.Skip(Math.Max(0, at - count)).Take(Math.Min(count, at));

	/// <summary>The first of the <paramref name="count"/> instructions from <paramref name="from"/> that matches, or -1.</summary>
	public static int Find(List<Instr> body, int from, int count, Func<Instr, bool> match)
	{
		for (int i = Math.Max(0, from); i < Math.Min(body.Count, from + count); i++)
		{
			if (match(body[i]))
			{
				return i;
			}
		}
		return -1;
	}

	/// <summary>The nearest of the up to <paramref name="count"/> instructions before <paramref name="at"/> that matches, or -1.</summary>
	public static int FindBack(List<Instr> body, int at, int count, Func<Instr, bool> match)
	{
		for (int i = at - 1; i >= Math.Max(0, at - count); i--)
		{
			if (match(body[i]))
			{
				return i;
			}
		}
		return -1;
	}

	/// <summary>
	/// The instructions that push argument <paramref name="arg"/> of the call at <paramref name="call"/> (0 = first
	/// parameter, not `this`), found by walking back over stack effects; (-1, -1) when it can't be told.
	/// </summary>
	public static (int Start, int End) ArgSpan(List<Instr> body, int call, int arg)
	{
		int self = IsInstanceCall(body[call]) ? 1 : 0;
		return OperandSpan(body, call, arg + self, body[call].ParamTypes.Length + self);
	}

	/// <summary>
	/// The instructions that push operand <paramref name="index"/> of the <paramref name="count"/> the instruction at
	/// <paramref name="call"/> pops.
	/// </summary>
	public static (int Start, int End) OperandSpan(List<Instr> body, int call, int index, int count)
	{
		if (index < 0 || index >= count)
		{
			return (-1, -1);
		}
		int[] starts = Enumerable.Repeat(-1, count).ToArray();
		int produced = 0,
			need = 1;
		for (int i = call - 1; i >= 0 && need <= count; i--)
		{
			Instr x = body[i];
			if (x.Op == "ret" || x.Op == "throw" || (x.Target.HasValue && x.Target.Value <= i))
			{
				return (-1, -1);
			}
			produced += x.Pushes - x.Pops;
			while (need <= count && produced >= need)
			{
				starts[count - need++] = i;
			}
		}
		if (starts[index] < 0)
		{
			return (-1, -1);
		}
		int end = (index + 1 < count) ? starts[index + 1] - 1 : call - 1;
		return (end < starts[index]) ? (-1, -1) : (starts[index], end);
	}

	/// <summary>Where the value pushed at <paramref name="at"/> is consumed: the next instruction that pops it, skipping casts.</summary>
	public static int Consumer(List<Instr> body, int at)
	{
		int depth = 0;
		for (int i = at + 1; i < body.Count; i++)
		{
			Instr x = body[i];
			bool conditional = CompareOps.Contains(x.Op) || x.Op.StartsWith("brtrue") || x.Op.StartsWith("brfalse");
			if (x.Target.HasValue && !conditional)
			{
				return -1;
			}
			depth -= x.Pops;
			if (depth < 0)
			{
				return IsConversion(x) ? Consumer(body, i) : i;
			}
			depth += x.Pushes;
		}
		return -1;
	}

	/// <summary>The instruction pushes the item itself: `this`, a state machine's captured one, or a local filled from it.</summary>
	public static bool IsThis(List<Instr> body, int at)
	{
		bool Direct(int k) => body[k].Op == "ldarg.0" || (body[k].Op == "ldfld" && body[k].Str == "<>4__this");
		int? local = LocalOf(body[at], "ldloc");
		return Direct(at)
			|| local != null
				&& Enumerable.Range(1, body.Count - 1).Any(k => LocalOf(body[k], "stloc") == local && Direct(k - 1));
	}

	/// <summary>The local an ldloc / stloc (<paramref name="op"/>) works on; null for anything else, ldloca included.</summary>
	private static int? LocalOf(Instr x, string op)
	{
		if (!x.Op.StartsWith(op, StringComparison.Ordinal) || x.Op.StartsWith(op + "a", StringComparison.Ordinal))
		{
			return null;
		}
		// The short forms carry the local in their name: ldloc.0 ... ldloc.3.
		bool shortForm = x.Op.Length == op.Length + 2 && char.IsDigit(x.Op[^1]);
		return x.Local ?? (shortForm ? x.Op[^1] - '0' : null);
	}

	public static bool IsConversion(Instr x) =>
		x.Op.StartsWith("conv.", StringComparison.Ordinal)
		|| (
			x.IsCall
			&& (x.Type == "Decimal" || x.Type == "Convert")
			&& (x.Method is "op_Explicit" or "op_Implicit" or "ToInt32" or "ToDecimal")
		);

	public static bool Exits(Instr x) =>
		x.Op.StartsWith("leave", StringComparison.Ordinal) || x.Op == "ret" || x.Op == "throw";

	public static bool IsDivide(Instr x) =>
		x.Op is "rem" or "rem.un" or "div" or "div.un"
		|| (x.IsCall && x.Type == "Decimal" && x.Method is "op_Division" or "op_Modulus" or "Divide" or "Remainder");

	public static bool IsSubtract(Instr x) =>
		x.Op is "sub" or "sub.ovf" or "sub.ovf.un"
		|| (x.IsCall && x.Type == "Decimal" && x.Method is "op_Subtraction" or "Subtract");

	public static readonly HashSet<string> CompareOps = new HashSet<string>
	{
		"clt",
		"cgt",
		"ceq",
		"clt.un",
		"cgt.un",
		"bge",
		"bgt",
		"ble",
		"blt",
		"beq",
		"bne.un",
		"bge.un",
		"bgt.un",
		"ble.un",
		"blt.un",
		"bge.s",
		"bgt.s",
		"ble.s",
		"blt.s",
		"beq.s",
		"bne.un.s",
		"bge.un.s",
		"bgt.un.s",
		"ble.un.s",
		"blt.un.s",
	};

	public static readonly HashSet<string> CompareMethods = new HashSet<string>
	{
		"op_GreaterThan",
		"op_GreaterThanOrEqual",
		"op_LessThan",
		"op_LessThanOrEqual",
		"op_Equality",
		"op_Inequality",
		"Compare",
	};

	/// <summary>The next real operation after <paramref name="i"/>, skipping casts.</summary>
	public static int SkipCasts(List<Instr> body, int i)
	{
		while (i < body.Count && IsConversion(body[i]))
		{
			i++;
		}
		return i;
	}

	/// <summary>A branch at <paramref name="i"/> that jumps back: a loop.</summary>
	private static bool BranchesBack(List<Instr> body, int i) =>
		i < body.Count && body[i].Target.HasValue && body[i].Target.Value <= i;

	/// <summary>Compared against something, except as a loop's bound (a backward branch).</summary>
	public static bool IsCompared(List<Instr> body, int end)
	{
		int i = SkipCasts(body, end + 1);
		if (i >= body.Count)
		{
			return false;
		}
		Instr x = body[i];
		if (CompareOps.Contains(x.Op))
		{
			return !BranchesBack(body, i);
		}
		if (x.IsCall && x.Type == "Decimal" && CompareMethods.Contains(x.Method))
		{
			return !BranchesBack(body, i + 1);
		}
		return false;
	}

	/// <summary>
	/// The decimal value a constant (or a `new decimal(...)` built from constants) ending at <paramref name="at"/>
	/// stands for.
	/// </summary>
	public static decimal? ConstValue(List<Instr> body, int at)
	{
		Instr x = body[at];
		if (x.Op.StartsWith("ldc.", StringComparison.Ordinal))
		{
			return x.Num.HasValue ? (decimal)x.Num.Value : null;
		}
		if (x.Op == "newobj" && x.Type == "Decimal")
		{
			int n = x.ParamTypes.Length;
			if (at < n || Before(body, at, n).Any(part => !part.Num.HasValue))
			{
				return null;
			}
			double[] parts = Before(body, at, n).Select(part => part.Num.Value).ToArray();
			if (n == 5)
			{
				return new decimal((int)parts[0], (int)parts[1], (int)parts[2], parts[3] != 0, (byte)parts[4]);
			}
			return (decimal)parts[0];
		}
		if (x.Op == "ldsfld" && x.Type == "Decimal")
		{
			return x.Str switch
			{
				"One" => 1m,
				"MinusOne" => -1m,
				"Zero" => 0m,
				_ => null,
			};
		}
		if (x.IsCall && x.Type == "Decimal" && x.Method == "op_Implicit" && at > 0)
		{
			return ConstValue(body, at - 1);
		}
		return null;
	}

	/// <summary>
	/// A constant ends at <paramref name="i"/>: it pushes one, and the next instruction doesn't take it as part of a
	/// bigger one (a decimal's parts).
	/// </summary>
	public static bool IsConstEnd(List<Instr> body, int i)
	{
		bool partOfNext = i + 1 < body.Count && ConstValue(body, i + 1) != null && ConstStart(body, i + 1) <= i;
		return ConstValue(body, i) != null && !partOfNext;
	}

	/// <summary>The first instruction of the constant ending at <paramref name="at"/> (a decimal's parts come before it).</summary>
	public static int ConstStart(List<Instr> body, int at)
	{
		Instr x = body[at];
		if (x.Op == "newobj" && x.Type == "Decimal")
		{
			return at - x.ParamTypes.Length;
		}
		return (x.IsCall && x.Type == "Decimal" && x.Method == "op_Implicit") ? at - 1 : at;
	}
}
