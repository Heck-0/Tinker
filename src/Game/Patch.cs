using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using Tinker.Engine;

namespace Tinker.Game;

/// <summary>
/// Rewrites the game's code so upgrades take effect: each upgradable constant is followed by a call to
/// <see cref="Store.Const"/>, a multiplier row's argument gets <see cref="Store.Mul"/>, and a call value's calls
/// (<see cref="Hooks"/>, creation) go through <see cref="Create"/> or have their number adjusted by the store. Runs once, after the game has loaded every card, relic and power.
/// </summary>
[HarmonyPatch(typeof(ModelDb), nameof(ModelDb.Preload))]
public static class Patch
{
	private enum Kind
	{
		Const,
		Mul,
		Call,
		Pick,
	}

	private sealed record Edit(Kind Kind, int Ordinal, string Key, string Arg);

	private static readonly Dictionary<MethodBase, List<Edit>> Edits = new Dictionary<MethodBase, List<Edit>>();

	private static void Postfix()
	{
		try
		{
			Collect();
			int failed = 0;
			foreach (MethodBase m in Edits.Keys)
			{
				try
				{
					Entry.Harmony.Patch(m, transpiler: new HarmonyMethod(typeof(Patch), nameof(Transpile)));
				}
				catch (Exception ex)
				{
					failed++;
					Log.Warn($"Could not patch {m.DeclaringType?.Name}.{m.Name}: {ex.GetBaseException().Message}");
				}
			}
			Log.Info($"Patched {Edits.Count - failed} methods for upgradable constants.");
		}
		catch (Exception ex)
		{
			Log.Error("Constant patching failed: " + ex);
		}
	}

	private static void Add(MethodBase m, Edit e)
	{
		if (m != null && !(Edits.TryGetValue(m, out List<Edit> list) ? list : Edits[m] = new List<Edit>()).Contains(e))
		{
			Edits[m].Add(e);
		}
	}

	private static void Collect()
	{
		IEnumerable<AbstractModel> models = ModelDb
			.AllCards.Cast<AbstractModel>()
			.Concat(ModelDb.AllRelics)
			.Concat(Shop.AllEnchantments);
		foreach (AbstractModel model in models.GroupBy(m => m.GetType()).Select(g => g.First()))
		{
			foreach (ValueDef v in Catalog.ValuesOf(model))
			{
				if (v.FirstPickOnly)
				{
					foreach (
						var (key, m) in Catalog.Bodies.Where(b =>
							b.Key.Item1 == model.GetType().Name && PickBlock.In(Catalog.Convert(b.Value)).Any()
						)
					)
					{
						Add(m, new Edit(Kind.Pick, 0, null, null));
					}
				}
				foreach (Site s in v.Sites)
				{
					Add(
						Catalog.Bodies.GetValueOrDefault((s.Code, s.Method, s.Owner)),
						new Edit(Kind.Const, s.Index, v.Key, null)
					);
				}
				foreach (Site call in v.Calls)
				{
					Add(
						Catalog.Bodies.GetValueOrDefault((call.Code, call.Method, call.Owner)),
						new Edit(Kind.Call, 0, v.Key, v.Make)
					);
				}
				if (v.Row != null)
				{
					// The Nth matching call across the class's bodies, in the order they were read.
					int seen = 0;
					foreach (
						var (key, m) in Catalog.Bodies.Where(b =>
							b.Key.Item1 == v.Row.In || (v.Row.In != model.GetType().Name && b.Key.Item1 == v.Row.In)
						)
					)
					{
						List<Instr> body = Catalog.Convert(m);
						for (int i = 0; i < body.Count; i++)
						{
							if (IsCall(body[i], v.Row.Call) && ++seen == v.Row.Nth)
							{
								Add(m, new Edit(Kind.Mul, i, v.Key, v.Row.Arg));
							}
						}
					}
				}
			}
		}
	}

	private static bool IsCall(Instr x, string call) => x.IsCall && x.Type + "." + x.Method == call;

	private static IEnumerable<CodeInstruction> Transpile(
		IEnumerable<CodeInstruction> instructions,
		MethodBase __originalMethod,
		ILGenerator generator
	)
	{
		List<CodeInstruction> list = instructions.ToList();
		List<Instr> body = Catalog.Convert(__originalMethod);
		if (!Edits.TryGetValue(__originalMethod, out List<Edit> edits) || body.Count != list.Count)
		{
			return list;
		}
		// (position, insert after?, code), applied from the end so earlier positions stay valid.
		List<(int At, List<CodeInstruction> Code)> inserts = new List<(int, List<CodeInstruction>)>();
		List<int> constEnds = ConstantEnds(body);
		foreach (Edit e in edits)
		{
			if (
				e.Kind == Kind.Const
				&& e.Ordinal < constEnds.Count
				&& list[constEnds[e.Ordinal]].opcode != OpCodes.Ldc_I8
			)
			{
				int end = constEnds[e.Ordinal];
				string method =
					list[end].opcode == OpCodes.Ldc_R4 ? nameof(Store.ConstF)
					: list[end].opcode == OpCodes.Ldc_R8 ? nameof(Store.ConstD)
					: list[end].opcode.Name.StartsWith("ldc.i4") ? nameof(Store.ConstI)
					: nameof(Store.Const);
				inserts.Add((end + 1, StoreCall(__originalMethod, e.Key, method)));
			}
			else if (e.Kind == Kind.Pick)
			{
				foreach (PickBlock block in PickBlock.In(body))
				{
					inserts.AddRange(RepeatForPicks(list, block, __originalMethod, generator));
				}
			}
			else if (e.Kind == Kind.Call)
			{
				for (int at = 0; at < body.Count; at++)
				{
					if (!Hooks.Matches(body, at, e.Arg))
					{
						continue;
					}
					string make = e.Arg.Split(':')[0];
					if (make is "cost" or "selfDamage" or "lessDiscard")
					{
						// A number the call takes: the cost change, the HP lost, the discard count.
						int arg = make switch
						{
							"cost" => 0,
							"selfDamage" => 2,
							_ => 1,
						};
						(int s, int end) = Il.ArgSpan(body, at, arg);
						string adjust = make switch
						{
							"cost" => nameof(Store.MulI),
							"selfDamage" => nameof(Store.Mul),
							_ => nameof(Store.LessI),
						};
						if (end >= 0)
						{
							inserts.Add((end + 1, StoreCall(__originalMethod, e.Key, adjust)));
						}
						continue;
					}
					// The call's own arguments stay on the stack; the item and the key go after them, then Tinker's version runs.
					MethodInfo wrapper = AccessTools.Method(
						typeof(Create),
						make switch
						{
							"copy" or "random" or "status" => nameof(Create.Card),
							"potion" => nameof(Create.Potion),
							"autoplay" => nameof(Create.Play),
							"channel" => nameof(Create.Channel),
							"evoke" => nameof(Create.Evoke),
							"passive" => nameof(Create.Passive),
							"upgradePick" => nameof(Create.UpgradePick),
							_ => nameof(Create.Exhaust),
						}
					);
					if (wrapper.IsGenericMethodDefinition)
					{
						if (list[at].operand is not MethodInfo { IsGenericMethod: true } original)
						{
							continue;
						}
						wrapper = wrapper.MakeGenericMethod(original.GetGenericArguments());
					}
					list[at].opcode = OpCodes.Call;
					list[at].operand = wrapper;
					inserts.Add(
						(at, Self(__originalMethod).Append(new CodeInstruction(OpCodes.Ldstr, e.Key)).ToList())
					);
				}
			}
			else if (e.Kind == Kind.Mul)
			{
				// The argument by name, or by position ("#1") for a call whose parameters have none (Decimal's operators).
				int arg =
					e.Arg.StartsWith("#", StringComparison.Ordinal) && int.TryParse(e.Arg.Substring(1), out int n)
						? n
						: Array.IndexOf(body[e.Ordinal].ParamNames, e.Arg);
				(int s, int end) =
					arg < 0 || arg >= body[e.Ordinal].ParamTypes.Length ? (-1, -1) : Il.ArgSpan(body, e.Ordinal, arg);
				if (end >= 0 && body[e.Ordinal].ParamTypes[arg] is "Decimal" or "Int32")
				{
					string mul = body[e.Ordinal].ParamTypes[arg] == "Decimal" ? nameof(Store.Mul) : nameof(Store.MulI);
					inserts.Add((end + 1, StoreCall(__originalMethod, e.Key, mul)));
				}
			}
		}
		foreach ((int at, List<CodeInstruction> code) in inserts.OrderByDescending(x => x.At))
		{
			// Code inserted before an instruction takes over its labels, so jumps to it still run the insert.
			if (at < list.Count && code.Count > 0)
			{
				code[0].labels.AddRange(list[at].labels);
				list[at].labels.Clear();
			}
			list.InsertRange(at, code);
		}
		return list;
	}

	/// <summary>
	/// The block that uses the first card picked, run again for each other one: at its end, the next card goes where the
	/// first was kept, and if there is one the code goes back to the block's start.
	/// </summary>
	private static IEnumerable<(int, List<CodeInstruction>)> RepeatForPicks(
		List<CodeInstruction> list,
		PickBlock block,
		MethodBase m,
		ILGenerator generator
	)
	{
		Label again = generator.DefineLabel();
		list[block.Restart].labels.Add(again);
		CodeInstruction store = list[block.Store];
		bool field = store.opcode == OpCodes.Stfld;
		LocalBuilder next = generator.DeclareLocal(typeof(CardModel));
		List<CodeInstruction> code = Self(m)
			.Append(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Create), nameof(Create.NextPick))))
			.Append(new CodeInstruction(OpCodes.Stloc, next))
			.ToList();
		if (field)
		{
			code.Add(new CodeInstruction(OpCodes.Ldarg_0));
		}
		code.Add(new CodeInstruction(OpCodes.Ldloc, next));
		code.Add(new CodeInstruction(store.opcode, store.operand));
		code.Add(new CodeInstruction(OpCodes.Ldloc, next));
		code.Add(new CodeInstruction(OpCodes.Brtrue, again));
		list[block.First].operand = AccessTools.Method(typeof(Create), nameof(Create.FirstPick));
		return new[] { (block.First, Self(m).ToList()), (block.End, code) };
	}

	/// <summary>Loads the item and the key, then calls Store's method of that name (which takes the value on the stack and returns it changed).</summary>
	private static List<CodeInstruction> StoreCall(MethodBase m, string key, string method) =>
		Self(m)
			.Append(new CodeInstruction(OpCodes.Ldstr, key))
			.Append(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Store), method)))
			.ToList();

	/// <summary>The last instruction of every constant, in the order Values numbers them.</summary>
	private static List<int> ConstantEnds(List<Instr> body) =>
		Enumerable.Range(0, body.Count).Where(i => Il.IsConstEnd(body, i)).ToList();

	/// <summary>Loads the item (or power) the code belongs to: `this`, a state machine's or closure's captured `this`, or null.</summary>
	private static IEnumerable<CodeInstruction> Self(MethodBase m)
	{
		if (m.IsStatic)
		{
			return new[] { new CodeInstruction(OpCodes.Ldnull) };
		}
		if (typeof(AbstractModel).IsAssignableFrom(m.DeclaringType))
		{
			return new[] { new CodeInstruction(OpCodes.Ldarg_0) };
		}
		FieldInfo captured = m
			.DeclaringType?.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
			.FirstOrDefault(f => f.Name == "<>4__this");
		return captured == null
			? new[] { new CodeInstruction(OpCodes.Ldnull) }
			: new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, captured) };
	}
}
