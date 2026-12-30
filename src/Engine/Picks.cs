using System;
using System.Collections.Generic;
using System.Linq;

namespace Tinker.Engine;

/// <summary>
/// "Choose a card" code that takes only the first card picked: `card = (await CardSelectCmd...).FirstOrDefault();
/// if (card != null) { ... }`. Picking two would still use one, so the patch runs that block again for each further
/// pick: at <see cref="End"/>, the next picked card is stored where the first was and the code goes back to
/// <see cref="Restart"/>.
/// </summary>
/// <param name="First">The FirstOrDefault call.</param>
/// <param name="Store">The instruction that keeps the picked card (a local, or a state machine's field).</param>
/// <param name="Restart">The first instruction after it.</param>
/// <param name="End">The first instruction after the block that uses the card.</param>
public sealed record PickBlock(int First, int Store, int Restart, int End)
{
	/// <summary>
	/// The block for the choice made at or after <paramref name="from"/>. Taken: the code uses only the first card picked.
	/// Block: how to use the others too, null when the code around it can't be repeated.
	/// </summary>
	public static (bool FirstOnly, PickBlock Block) After(List<Instr> body, int from)
	{
		int select = Il.Find(body, from, 60, IsSelect);
		int next = select < 0 ? -1 : Il.Find(body, select + 1, body.Count, IsSelect);
		int first =
			select < 0 ? -1 : Il.Find(body, select + 1, (next < 0 ? body.Count : next) - select - 1, TakesFirst);
		return first < 0 ? (false, null) : (true, At(body, first));
	}

	/// <summary>Every such block in the body.</summary>
	public static IEnumerable<PickBlock> In(List<Instr> body) =>
		Enumerable
			.Range(0, body.Count)
			.Where(i => IsSelect(body[i]))
			.Select(i => After(body, i).Block)
			.Where(b => b != null)
			.GroupBy(b => b.First)
			.Select(g => g.First());

	private static bool IsSelect(Instr x) => x.IsCall && x.Type == "CardSelectCmd";

	private static bool TakesFirst(Instr x) =>
		x.Calls("FirstOrDefault", "Enumerable")
		&& x.ParamTypes.Length == 1
		&& x.GenericArgs.SequenceEqual(new[] { "CardModel" });

	private static PickBlock At(List<Instr> body, int first)
	{
		int store = first + 1;
		if (store + 1 >= body.Count || !IsStore(body[store]))
		{
			return null;
		}
		Instr kept = body[store];
		bool Loads(Instr x) =>
			kept.Op == "stfld" ? x.Op == "ldfld" && x.Str == kept.Str : IsLocal(x, "ldloc") && x.Local == kept.Local;
		int last = body.FindLastIndex(Loads);
		// The check that skips the block when nothing was picked jumps to its end.
		int check = Enumerable
			.Range(store + 1, Math.Max(0, last - store - 1))
			.FirstOrDefault(i => IsCheck(body[i]) && body[i].Target > last, -1);
		int end = check < 0 ? EndOfRest(body, store) : body[check].Target.Value;
		PickBlock block = new PickBlock(first, store, store + 1, end);
		return end > last && block.CanRepeat(body) ? block : null;
	}

	/// <summary>
	/// The check written the other way round, "if nothing was picked, leave" (Nightmare): all the code after it is the
	/// block, up to the last place that leaves to the same end. -1 if it isn't written so.
	/// </summary>
	private static int EndOfRest(List<Instr> body, int store)
	{
		int leave = Il.Find(body, store + 1, 5, x => x.Op.StartsWith("leave", StringComparison.Ordinal));
		if (leave < 0 || !IsCheck(body[leave - 1]) || body[leave - 1].Target != leave + 1)
		{
			return -1;
		}
		int caught = Il.Find(body, leave, body.Count, x => x.Calls("SetException"));
		return caught < 0
			? -1
			: Il.FindBack(
				body,
				caught,
				caught - leave - 1,
				x => x.Op.StartsWith("leave", StringComparison.Ordinal) && x.Target == body[leave].Target
			);
	}

	/// <summary>
	/// The block sets every local it reads (or the method does at its start, as it does with `this`): one set before the
	/// choice is gone when the block runs again after waiting.
	/// </summary>
	private bool CanRepeat(List<Instr> body)
	{
		HashSet<int?> set = new HashSet<int?> { body[Store].Op == "stfld" ? null : body[Store].Local };
		int start = body.FindIndex(x => x.Op == "switch" || IsCheck(x));
		set.UnionWith(body.Take(Math.Max(0, start)).Where(x => IsLocal(x, "stloc")).Select(x => x.Local));
		for (int i = Restart; i < End; i++)
		{
			Instr x = body[i];
			bool cleared = x.Op.StartsWith("ldloca", StringComparison.Ordinal) && body[i + 1].Op == "initobj";
			if (IsLocal(x, "stloc") || cleared)
			{
				set.Add(x.Local);
			}
			else if (x.Op.StartsWith("ldloc", StringComparison.Ordinal) && !set.Contains(x.Local))
			{
				return false;
			}
		}
		return true;
	}

	private static bool IsStore(Instr x) => x.Op == "stfld" || IsLocal(x, "stloc");

	private static bool IsLocal(Instr x, string op) =>
		x.Op.StartsWith(op, StringComparison.Ordinal) && !x.Op.StartsWith(op + "a", StringComparison.Ordinal);

	private static bool IsCheck(Instr x) =>
		x.Op.StartsWith("brfalse", StringComparison.Ordinal) || x.Op.StartsWith("brtrue", StringComparison.Ordinal);
}
