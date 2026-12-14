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
/// <see cref="Store.Const"/>, X fed to a hit count gets <see cref="Store.XHits"/>, and a multiplier row's argument
/// gets <see cref="Store.Mul"/>. Runs once, after the game has loaded every card, relic and power.
/// </summary>
[HarmonyPatch(typeof(ModelDb), nameof(ModelDb.Preload))]
public static class Patch
{
	private enum Kind { Const, XHits, Mul }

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
		IEnumerable<AbstractModel> models = ModelDb.AllCards.Cast<AbstractModel>().Concat(ModelDb.AllRelics).Concat(Shop.AllEnchantments);
		foreach (AbstractModel model in models.GroupBy(m => m.GetType()).Select(g => g.First()))
		{
			foreach (ValueDef v in Catalog.ValuesOf(model))
			{
				foreach (Site s in v.Sites)
				{
					Add(Catalog.Bodies.GetValueOrDefault((s.Code, s.Method, s.Owner)), new Edit(Kind.Const, s.Index, v.Key, null));
				}
				if (v.Key == "xhits")
				{
					foreach (var (key, m) in Catalog.Bodies.Where(b => b.Key.Item1 == model.GetType().Name))
					{
						if (Values.XFeedsHits(Catalog.Convert(m)))
						{
							Add(m, new Edit(Kind.XHits, 0, v.Key, null));
						}
					}
				}
				if (v.Row != null)
				{
					// The Nth matching call across the class's bodies, in the order they were read.
					int seen = 0;
					foreach (var (key, m) in Catalog.Bodies.Where(b => b.Key.Item1 == v.Row.In || (v.Row.In != model.GetType().Name && b.Key.Item1 == v.Row.In)))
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

	private static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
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
			if (e.Kind == Kind.Const && e.Ordinal < constEnds.Count && list[constEnds[e.Ordinal]].opcode != OpCodes.Ldc_I8)
			{
				int end = constEnds[e.Ordinal];
				string method = list[end].opcode == OpCodes.Ldc_R4 ? nameof(Store.ConstF) : list[end].opcode == OpCodes.Ldc_R8 ? nameof(Store.ConstD)
					: list[end].opcode.Name.StartsWith("ldc.i4") ? nameof(Store.ConstI) : nameof(Store.Const);
				inserts.Add((end + 1, Self(__originalMethod).Append(new CodeInstruction(OpCodes.Ldstr, e.Key)).Append(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Store), method))).ToList()));
			}
			else if (e.Kind == Kind.XHits)
			{
				for (int i = 0; i < body.Count; i++)
				{
					(int s, int en) = body[i].Method == "WithHitCount" ? Il.ArgSpan(body, i, 0) : (-1, -1);
					if (s >= 0 && Enumerable.Range(s, en - s + 1).Any(k => Values.FromX(body, k)))
					{
						inserts.Add((i, Self(__originalMethod).Append(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Store), nameof(Store.XHits)))).ToList()));
					}
				}
			}
			else if (e.Kind == Kind.Mul)
			{
				int arg = Array.IndexOf(body[e.Ordinal].ParamNames, e.Arg);
				(int s, int end) = arg < 0 ? (-1, -1) : Il.ArgSpan(body, e.Ordinal, arg);
				if (end >= 0 && body[e.Ordinal].ParamTypes[arg] == "Decimal")
				{
					inserts.Add((end + 1, Self(__originalMethod).Append(new CodeInstruction(OpCodes.Ldstr, e.Key)).Append(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Store), nameof(Store.Mul)))).ToList()));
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

	/// <summary>The last instruction of every constant, in the order Values numbers them.</summary>
	private static List<int> ConstantEnds(List<Instr> b) => Enumerable.Range(0, b.Count)
		.Where(i => Il.ConstValue(b, i) != null && !(i + 1 < b.Count && Il.ConstValue(b, i + 1) != null && Il.ConstStart(b, i + 1) <= i)).ToList();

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
		FieldInfo captured = m.DeclaringType?.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(f => f.Name == "<>4__this");
		return captured == null ? new[] { new CodeInstruction(OpCodes.Ldnull) } : new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, captured) };
	}
}
