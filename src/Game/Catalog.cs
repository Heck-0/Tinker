using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using Tinker.Engine;

namespace Tinker.Game;

/// <summary>The engine's view of the game: each item class's code (read through Harmony) and its values, cached per class.</summary>
public static class Catalog
{
	private static readonly Dictionary<Type, ItemCode> Items = new Dictionary<Type, ItemCode>();
	private static readonly Dictionary<Type, List<ValueDef>> ValueCache = new Dictionary<Type, List<ValueDef>>();
	private static readonly Dictionary<string, PowerModel> Powers = new Dictionary<string, PowerModel>();

	/// <summary>Where each method body read came from, for the constant patch: (class name, method name, owner) → method.</summary>
	public static readonly Dictionary<(string, string, string), MethodBase> Bodies =
		new Dictionary<(string, string, string), MethodBase>();

	public static Engine.Balance Balance = new Engine.Balance();
	public static List<MultiplierRow> Multipliers = new List<MultiplierRow>();

	/// <summary>directions.jsonc: "Item.value" → direction (and limits...), where the rules get it wrong or can't tell.</summary>
	public static Dictionary<string, Direction> Directions = new Dictionary<string, Direction>();

	/// <summary>The item's upgradable values (cards, relics, enchantments).</summary>
	public static List<ValueDef> ValuesOf(AbstractModel model)
	{
		Type type = model.GetType();
		lock (Items)
		{
			if (!ValueCache.TryGetValue(type, out List<ValueDef> values))
			{
				try
				{
					values = Values.Discover(
						ItemFor(type, VarsOf(model)),
						PowerType,
						PowerCode,
						Balance.Exceptions,
						Multipliers,
						Directions,
						CardType
					);
					// Only a card can tell a power it applied which upgrades to use (see Store.SourceOf).
					values.RemoveAll(v => v.Sites.Count > 0 && v.Sites[0].Code != type.Name && model is not CardModel);
					// Energy and star cost: any card whose cost isn't X or 0 (measured on the unupgraded card) can lower it.
					if (model is CardModel card)
					{
						CardModel canonical = ModelDb.AllCards.FirstOrDefault(c => c.GetType() == type) ?? card;
						foreach (string key in new[] { Store.CostKey, Store.StarCostKey })
						{
							if (Store.CostOf(canonical, key) is int cost && cost > 0)
							{
								values.Add(
									new ValueDef
									{
										Key = key,
										Sign = -1,
										Base = cost,
										Step = 1m,
										Kind = "cost",
										Feeds = key,
										Why = key == Store.CostKey ? "energy cost" : "star cost",
									}
								);
							}
						}
					}
				}
				catch (Exception ex)
				{
					values = new List<ValueDef>();
					Log.Warn($"Could not read {type.Name}: {ex.Message}");
				}
				ValueCache[type] = values;
			}
			return values;
		}
	}

	/// <summary>The item's DynamicVars (a card's, relic's, enchantment's or power's), or null.</summary>
	public static DynamicVarSet DynamicVarsOf(AbstractModel model) =>
		(model as CardModel)?.DynamicVars
		?? (model as RelicModel)?.DynamicVars
		?? (model as EnchantmentModel)?.DynamicVars
		?? (model as PowerModel)?.DynamicVars;

	private static IEnumerable<VarInfo> VarsOf(AbstractModel model)
	{
		DynamicVarSet vars = DynamicVarsOf(model);
		foreach (string key in vars?.Keys ?? Enumerable.Empty<string>())
		{
			Type t = vars[key].GetType();
			if (t.Name is "BoolVar" or "StringVar")
			{
				continue;
			}
			yield return new VarInfo
			{
				Name = key,
				Class = Clean(t.Name),
				Base = vars[key].BaseValue,
				Power = t.IsGenericType && Clean(t.Name) == "PowerVar" ? t.GetGenericArguments()[0].Name : null,
			};
		}
	}

	public static ItemCode ItemFor(Type type, IEnumerable<VarInfo> vars)
	{
		if (!Items.TryGetValue(type, out ItemCode item))
		{
			item = new ItemCode { Name = type.Name, Modded = type.Assembly != typeof(AbstractModel).Assembly };
			AddMethods(type, type.Name, null, item.Methods);
			for (Type b = type.BaseType; item.Modded && b != null && b.Assembly == type.Assembly; b = b.BaseType)
			{
				AddMethods(b.IsGenericType ? b.GetGenericTypeDefinition() : b, type.Name, null, item.Methods);
			}
			Items[type] = item;
		}
		if (vars != null && item.Vars.Count == 0)
		{
			item.Vars.AddRange(vars);
		}
		return item;
	}

	public static ItemCode PowerCode(string name)
	{
		if (Powers.Count == 0)
		{
			foreach (PowerModel p in ModelDb.AllPowers)
			{
				Powers[p.GetType().Name] = p;
			}
		}
		// With the power's own vars, as the tests' reader has them: its counters and fractions are found by name.
		return Powers.TryGetValue(name, out PowerModel m) ? ItemFor(m.GetType(), VarsOf(m)) : null;
	}

	/// <summary>A card class's CardType number (4 status, 5 curse...), 0 if it isn't a card.</summary>
	public static int CardType(string name) =>
		(int?)ModelDb.AllCards.FirstOrDefault(c => c.GetType().Name == name)?.Type ?? 0;

	public static int PowerType(string name)
	{
		PowerModel p = PowerCode(name) == null ? null : Powers[name];
		return p?.Type switch
		{
			MegaCrit.Sts2.Core.Entities.Powers.PowerType.Buff => 1,
			MegaCrit.Sts2.Core.Entities.Powers.PowerType.Debuff => -1,
			_ => 0,
		};
	}

	private static string Clean(string name) => name.IndexOf('`') is int i && i >= 0 ? name.Substring(0, i) : name;

	/// <param name="ownClass">For a nested class of its own (a power's Data): its constructor is owned by the class, as in the tests' reader.</param>
	private static void AddMethods(
		Type type,
		string code,
		string owner,
		List<MethodCode> into,
		string ownClass = null,
		string reach = Reach.This
	)
	{
		const BindingFlags all =
			BindingFlags.Instance
			| BindingFlags.Static
			| BindingFlags.Public
			| BindingFlags.NonPublic
			| BindingFlags.DeclaredOnly;
		foreach (
			MethodBase m in type.GetMethods(all)
				.Cast<MethodBase>()
				.Concat(type.GetConstructors(all))
				.Where(m => !m.IsAbstract && m.GetMethodBody() != null)
		)
		{
			try
			{
				string by = ownClass != null && m.IsConstructor ? ownClass : owner ?? m.Name;
				into.Add(
					new MethodCode
					{
						Name = m.Name,
						Owner = by,
						Body = Convert(m),
						Reach = m.IsStatic ? Reach.None : reach,
					}
				);
				Bodies[(code, m.Name, by)] = m;
			}
			catch (Exception)
			{
				// A body Harmony can't read just isn't looked at.
			}
		}
		foreach (Type nested in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
		{
			Match om = Regex.Match(nested.Name, @"^<(\w+)>");
			bool compilerMade = nested.Name.StartsWith("<", StringComparison.Ordinal);
			bool capturesThis = nested
				.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
				.Any(f => f.Name == "<>4__this");
			AddMethods(
				nested,
				code,
				om.Success ? om.Groups[1].Value : owner,
				into,
				compilerMade ? null : nested.Name,
				Reach.Nested(reach, compilerMade, capturesThis)
			);
		}
	}

	public static List<Instr> Convert(MethodBase method)
	{
		List<CodeInstruction> code = PatchProcessor.GetOriginalInstructions(method);
		Dictionary<Label, int> labels = new Dictionary<Label, int>();
		for (int i = 0; i < code.Count; i++)
		{
			code[i].labels.ForEach(l => labels[l] = i);
		}
		ParameterInfo[] parameters = method.GetParameters();
		List<Instr> list = new List<Instr>(code.Count);
		foreach (CodeInstruction ci in code)
		{
			OpCode op = ci.opcode;
			Instr x = new Instr { Op = op.Name };
			switch (ci.operand)
			{
				case string s:
					x.Str = s;
					break;
				case sbyte or byte or short or int or long or float or double:
					x.Num = System.Convert.ToDouble(ci.operand);
					break;
				case ParameterInfo pi:
					x.Str = pi.Name;
					break;
				case Label l:
					x.Target = labels.TryGetValue(l, out int t) ? t : null;
					break;
				case Label[] ls:
					x.Target = ls.Length > 0 && labels.TryGetValue(ls[0], out int t2) ? t2 : null;
					break;
				case LocalBuilder lb:
					x.Local = lb.LocalIndex;
					break;
				case FieldInfo f:
					x.Str = f.Name;
					x.Type = Clean(f.DeclaringType?.Name ?? "");
					break;
				case MethodBase mb:
					x.Type = Clean(mb.DeclaringType?.Name ?? "");
					x.Method = mb.Name;
					x.ParamTypes = mb.GetParameters().Select(p => Clean(p.ParameterType.Name)).ToArray();
					x.ParamNames = mb.GetParameters().Select(p => p.Name ?? "").ToArray();
					x.GenericArgs =
						mb is MethodInfo mi && mi.IsGenericMethod
							? mi.GetGenericArguments().Select(a => Clean(a.Name)).ToArray()
							: Array.Empty<string>();
					break;
			}
			Match lc = Regex.Match(op.Name, @"^ldc\.i4\.(m1|\d)$");
			if (lc.Success)
			{
				x.Num = lc.Groups[1].Value == "m1" ? -1 : int.Parse(lc.Groups[1].Value);
			}
			Match ll = Regex.Match(op.Name, @"^(ld|st)loc\.(\d)$");
			if (ll.Success)
			{
				x.Local = int.Parse(ll.Groups[2].Value);
			}
			else if (op.Name.StartsWith("ldloc") || op.Name.StartsWith("stloc"))
			{
				x.Local ??= x.Num.HasValue ? (int)x.Num.Value : null;
				x.Num = null;
			}
			Match la = Regex.Match(op.Name, @"^ldarg(?:\.s)?\.?(\d*)$");
			if (op.Name.StartsWith("ldarg") && ci.operand is not ParameterInfo && x.Str == null)
			{
				int arg =
					la.Success && la.Groups[1].Value != "" ? int.Parse(la.Groups[1].Value)
					: x.Num.HasValue ? (int)x.Num.Value
					: -1;
				x.Num = null;
				int index = arg - (method.IsStatic ? 0 : 1);
				x.Str = index >= 0 && index < parameters.Length ? parameters[index].Name : null;
			}
			int pops = Il.StackCount(op.StackBehaviourPop.ToString()),
				pushes = Il.StackCount(op.StackBehaviourPush.ToString());
			if (ci.operand is MethodBase sig)
			{
				int count = sig.GetParameters().Length;
				bool ctor = op == OpCodes.Newobj;
				pops =
					ctor ? count
					: pops < 0 ? count + (sig.IsStatic ? 0 : 1)
					: pops;
				pushes =
					ctor ? 1
					: pushes < 0 ? (sig is MethodInfo r && r.ReturnType != typeof(void) ? 1 : 0)
					: pushes;
			}
			x.Pops =
				pops < 0
					? (op == OpCodes.Ret && method is MethodInfo rm && rm.ReturnType != typeof(void) ? 1 : 0)
					: pops;
			x.Pushes = Math.Max(0, pushes);
			list.Add(x);
		}
		return list;
	}
}
