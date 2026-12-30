using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Tinker.Engine;

namespace Tinker.Tests;

/// <summary>Paths: the repository and the installed game / Hextech Runes.</summary>
internal static class Repo
{
	public static string Root { get; } = FindRoot();

	public static string Data(string name) => Path.Combine(Root, "tools", "tests", "data", name);

	private static string GameDir =>
		Environment.GetEnvironmentVariable("STS2_DIR")
		?? @"C:\Program Files (x86)\Steam\steamapps\common\Slay the Spire 2";

	public static string GameDll =>
		File.Exists(Path.Combine(GameDir, "data_sts2_windows_x86_64", "sts2.dll"))
			? Path.Combine(GameDir, "data_sts2_windows_x86_64", "sts2.dll")
			: null;

	/// <summary>Hextech Runes' build for the installed game version (lib/&lt;version&gt;/), or null.</summary>
	public static string HextechDll
	{
		get
		{
			string info = Path.Combine(GameDir, "release_info.json");
			Match m = File.Exists(info)
				? Regex.Match(File.ReadAllText(info), "\"version\"\\s*:\\s*\"v?([0-9.]+)\"")
				: Match.Empty;
			string path =
				Environment.GetEnvironmentVariable("HEXTECH_DLL")
				?? (
					m.Success
						? $@"C:\Program Files (x86)\Steam\steamapps\workshop\content\2868840\3747501308\lib\{m.Groups[1].Value}\HextechRunes.dll"
						: null
				);
			return path != null && File.Exists(path) ? path : null;
		}
	}

	private static string FindRoot()
	{
		string dir = AppContext.BaseDirectory;
		while (dir != null && !File.Exists(Path.Combine(dir, "Tinker.csproj")))
		{
			dir = Path.GetDirectoryName(dir);
		}
		return dir ?? throw new InvalidOperationException("Tinker.csproj not found");
	}
}

/// <summary>The game's (and mods') compiled code as the engine's input, read with Mono.Cecil: the same thing the mod reads through Harmony.</summary>
public sealed class GameDll
{
	private readonly Dictionary<string, TypeDefinition> _types;
	private readonly Dictionary<string, TypeDefinition> _modTypes = new Dictionary<string, TypeDefinition>();
	private readonly Dictionary<string, int> _powerTypes = new Dictionary<string, int>();
	private readonly Dictionary<string, ItemCode> _powers = new Dictionary<string, ItemCode>();

	public GameDll(string sts2Dll, params string[] modDlls)
	{
		_types = ModuleDefinition.ReadModule(sts2Dll).GetTypes().ToDictionary(t => t.FullName);
		// A mod's calls into the game are references without argument names; resolving them against the game's code
		// gives the names the game's reflection gives the mod at run time.
		DefaultAssemblyResolver resolver = new DefaultAssemblyResolver();
		resolver.AddSearchDirectory(Path.GetDirectoryName(sts2Dll));
		foreach (string dll in modDlls)
		{
			resolver.AddSearchDirectory(Path.GetDirectoryName(dll));
		}
		foreach (string dll in modDlls)
		{
			ReaderParameters read = new ReaderParameters { AssemblyResolver = resolver };
			foreach (TypeDefinition t in ModuleDefinition.ReadModule(dll, read).GetTypes())
			{
				_modTypes.TryAdd(t.Name, t);
			}
		}
	}

	private TypeDefinition Type(string fullName) => _types.TryGetValue(fullName, out TypeDefinition t) ? t : null;

	private TypeDefinition Power(string name) =>
		Type("MegaCrit.Sts2.Core.Models.Powers." + name)
		?? (_modTypes.TryGetValue(name, out TypeDefinition t) ? t : null);

	/// <summary>Every concrete card, relic and enchantment class: the game's, or the mods' when <paramref name="mods"/>.</summary>
	public IEnumerable<(string Kind, TypeDefinition Type)> Items(bool mods)
	{
		foreach (
			TypeDefinition t in (mods ? _modTypes.Values : _types.Values)
				.Where(t =>
					t.IsClass && !t.IsAbstract && !t.IsNested && !t.Name.StartsWith("Mock", StringComparison.Ordinal)
				)
				.OrderBy(t => t.Name, StringComparer.Ordinal)
		)
		{
			string kind = Chain(t)
				.Skip(1)
				.Select(d => d.FullName)
				.FirstOrDefault(n =>
					n.StartsWith("MegaCrit.Sts2.Core.Models.", StringComparison.Ordinal)
					&& n.EndsWith("Model", StringComparison.Ordinal)
				) switch
			{
				"MegaCrit.Sts2.Core.Models.CardModel" => "card",
				"MegaCrit.Sts2.Core.Models.RelicModel" => "relic",
				"MegaCrit.Sts2.Core.Models.EnchantmentModel" => "enchantment",
				_ => null,
			};
			if (kind != null)
			{
				yield return (kind, t);
			}
		}
	}

	/// <summary>The item's code and values, as the engine reads them.</summary>
	public ItemCode ItemFor(TypeDefinition type)
	{
		ItemCode item = new ItemCode { Name = type.Name };
		AddMethods(type, null, item.Methods);
		if (!_types.ContainsKey(type.FullName))
		{
			item.Modded = true;
			for (TypeReference b = type.BaseType; b != null; )
			{
				if (
					(b is GenericInstanceType g ? g.ElementType : b) is not TypeDefinition bd
					|| bd.Module != type.Module
				)
				{
					break;
				}
				AddMethods(bd, null, item.Methods);
				b = bd.BaseType;
			}
		}
		MethodDefinition getter = Chain(type)
			.Select(d => d.Methods.FirstOrDefault(m => m.Name == "get_CanonicalVars" && m.HasBody))
			.FirstOrDefault(m => m != null);
		if (getter != null)
		{
			AddVars(getter, item.Vars, 0);
		}
		return item;
	}

	public ItemCode PowerCode(string name)
	{
		if (!_powers.TryGetValue(name, out ItemCode code))
		{
			TypeDefinition t = Power(name);
			_powers[name] = code = t == null ? null : ItemFor(t);
		}
		return code;
	}

	private void AddVars(MethodDefinition getter, List<VarInfo> vars, int depth)
	{
		List<Instr> body = Convert(getter);
		var raw = getter.Body.Instructions;
		for (int i = 0; i < raw.Count; i++)
		{
			if (
				depth == 0
				&& raw[i].OpCode.Code == Code.Call
				&& raw[i].Operand is MethodReference helper
				&& helper.ReturnType.Name.StartsWith("IEnumerable", StringComparison.Ordinal)
				&& helper.Resolve() is MethodDefinition hd
				&& hd.HasBody
				&& hd.IsStatic
			)
			{
				AddVars(hd, vars, depth + 1);
				continue;
			}
			if (raw[i].OpCode.Code != Code.Newobj || raw[i].Operand is not MethodReference ctor)
			{
				continue;
			}
			TypeReference varType = ctor.DeclaringType;
			TypeDefinition varDef =
				(varType is GenericInstanceType gi ? gi.ElementType : varType) as TypeDefinition
				?? Type(Strip(varType.FullName));
			if (
				varDef == null
				|| !Chain(varDef).Any(d => d.FullName == "MegaCrit.Sts2.Core.Localization.DynamicVars.DynamicVar")
			)
			{
				continue;
			}
			string cls = Clean(varDef.Name);
			if (cls is "BoolVar" or "StringVar")
			{
				continue;
			}
			string power =
				(varType is GenericInstanceType g && cls == "PowerVar") ? Clean(g.GenericArguments[0].Name) : null;
			string name = null;
			decimal value = 0m;
			for (int a = 0; a < ctor.Parameters.Count; a++)
			{
				(int s, int e) span = Il.ArgSpan(body, i, a);
				if (span.s < 0)
				{
					continue;
				}
				string pt = ctor.Parameters[a].ParameterType.FullName;
				if (pt == "System.String" && span.s == span.e && body[span.s].Op == "ldstr")
				{
					name ??= body[span.s].Str;
				}
				else if (pt is "System.Decimal" or "System.Int32" && Il.ConstValue(body, span.e) is decimal d)
				{
					value = d;
				}
			}
			name ??= DefaultName(varDef, ctor) ?? power;
			if (name != null && vars.All(v => v.Name != name))
			{
				vars.Add(
					new VarInfo
					{
						Name = name,
						Class = cls,
						Power = power,
						Base = value,
					}
				);
			}
		}
	}

	private static string Strip(string fullName) =>
		fullName.IndexOf('<') is int i && i >= 0 ? fullName.Substring(0, i) : fullName;

	private static string DefaultName(TypeDefinition varDef, MethodReference ctor) =>
		varDef
			.Methods.FirstOrDefault(m =>
				m.IsConstructor
				&& !m.IsStatic
				&& m.Parameters.Count == ctor.Parameters.Count
				&& m.Parameters.Select(p => p.ParameterType.Name)
					.SequenceEqual(ctor.Parameters.Select(p => p.ParameterType.Name))
			)
			?.Body?.Instructions.FirstOrDefault(x => x.OpCode.Code == Code.Ldstr)
			?.Operand as string;

	/// <summary>A card class's CardType number (4 status, 5 curse...): the type argument its constructor passes to CardModel's; 0 if unknown.</summary>
	public int CardType(string name)
	{
		TypeDefinition card =
			Type("MegaCrit.Sts2.Core.Models.Cards." + name)
			?? (_modTypes.TryGetValue(name, out TypeDefinition m) ? m : null)
			?? _types.Values.FirstOrDefault(t => t.Name == name);
		MethodDefinition ctor = card?.Methods.FirstOrDefault(x => x.IsConstructor && !x.IsStatic && x.HasBody);
		List<Instruction> code = ctor?.Body.Instructions.ToList() ?? new List<Instruction>();
		int call = code.FindIndex(i =>
			i.Operand is MethodReference mr
			&& mr.Name == ".ctor"
			&& mr.Parameters.Count >= 2
			&& mr.Parameters[1].Name == "type"
		);
		if (call < 0)
		{
			return 0;
		}
		// The pushes after `this`: energy cost, then type.
		List<Instruction> pushes = code.Take(call).SkipWhile(i => i.OpCode.Code != Code.Ldarg_0).Skip(1).ToList();
		Instruction t = pushes.ElementAtOrDefault(1);
		return t == null ? 0
			: t.Operand is int n ? n
			: t.Operand is sbyte s ? s
			: t.OpCode.Code.ToString().StartsWith("Ldc_I4_")
			&& int.TryParse(t.OpCode.Code.ToString().Substring(7), out int k)
				? k
			: 0;
	}

	/// <summary>1 buff, -1 debuff, 0 unknown, from the nearest Type getter (or IsPositive) up the class chain.</summary>
	public int PowerType(string name)
	{
		if (!_powerTypes.TryGetValue(name, out int t))
		{
			TypeDefinition power = Power(name);
			MethodDefinition getter = Chain(power)
				.Select(d => d.Methods.FirstOrDefault(m => m.Name == "get_Type" && m.HasBody))
				.FirstOrDefault(m => m != null);
			if (
				getter != null
				&& getter.Body.Instructions.Any(i => i.Operand is MethodReference mr && mr.Name == "get_IsPositive")
			)
			{
				Instruction v = Chain(power)
					.Select(d => d.Methods.FirstOrDefault(m => m.Name == "get_IsPositive" && m.HasBody))
					.FirstOrDefault(m => m != null)
					?.Body.Instructions.FirstOrDefault(i => i.OpCode.Code is Code.Ldc_I4_0 or Code.Ldc_I4_1);
				t =
					v == null ? 0
					: v.OpCode.Code == Code.Ldc_I4_1 ? 1
					: -1;
			}
			else
			{
				Instruction c = getter?.Body.Instructions.FirstOrDefault(i =>
					i.OpCode.Code is Code.Ldc_I4_1 or Code.Ldc_I4_2
				);
				t =
					c == null ? 0
					: c.OpCode.Code == Code.Ldc_I4_1 ? 1
					: -1;
			}
			_powerTypes[name] = t;
		}
		return t;
	}

	private IEnumerable<TypeDefinition> Chain(TypeDefinition type)
	{
		for (TypeDefinition d = type; d != null; )
		{
			yield return d;
			TypeReference b = d.BaseType is GenericInstanceType g ? g.ElementType : d.BaseType;
			d = b == null ? null : (b as TypeDefinition) ?? Type(b.FullName) ?? ResolvedType(b);
		}
	}

	/// <param name="ownClass">For a nested class of its own (a power's Data): its constructor is owned by the class, so it
	/// isn't taken for the outer class's (and holds a counter's start).</param>
	private static void AddMethods(
		TypeDefinition t,
		string owner,
		List<MethodCode> into,
		string ownClass = null,
		string reach = Reach.This
	)
	{
		foreach (MethodDefinition m in t.Methods.Where(m => m.HasBody))
		{
			into.Add(
				new MethodCode
				{
					Name = m.Name,
					Owner = ownClass != null && m.IsConstructor ? ownClass : owner ?? m.Name,
					Body = Convert(m),
					Reach = m.IsStatic ? Reach.None : reach,
				}
			);
		}
		foreach (TypeDefinition n in t.NestedTypes)
		{
			// A compiler-made class belongs to the method it was made for; a nested class of its own (a power's Data,
			// which holds a counter's start) is its own owner.
			Match om = Regex.Match(n.Name, @"^<(\w+)>");
			bool compilerMade = n.Name.StartsWith("<", StringComparison.Ordinal);
			AddMethods(
				n,
				om.Success ? om.Groups[1].Value : owner,
				into,
				compilerMade ? null : n.Name,
				Reach.Nested(reach, compilerMade, n.Fields.Any(f => f.Name == "<>4__this"))
			);
		}
	}

	private static string Clean(string n) => n.IndexOf('`') is int i && i >= 0 ? n.Substring(0, i) : n;

	public static List<Instr> Convert(MethodDefinition m)
	{
		var body = m.Body.Instructions;
		var index = new Dictionary<Instruction, int>();
		for (int i = 0; i < body.Count; i++)
		{
			index[body[i]] = i;
		}
		var list = new List<Instr>();
		foreach (Instruction ins in body)
		{
			var x = new Instr { Op = ins.OpCode.Name };
			switch (ins.Operand)
			{
				case string s:
					x.Str = s;
					break;
				case sbyte sb:
					x.Num = sb;
					break;
				case int iv:
					x.Num = iv;
					break;
				case long lv:
					x.Num = lv;
					break;
				case float fv:
					x.Num = fv;
					break;
				case double dv:
					x.Num = dv;
					break;
				case Instruction t:
					x.Target = index[t];
					break;
				case Instruction[] ts:
					x.Target = ts.Length > 0 ? index[ts[0]] : null;
					break;
				case FieldReference f:
					x.Str = f.Name;
					x.Type = Clean(f.DeclaringType.Name);
					break;
				case ParameterDefinition p:
					x.Str = p.Name;
					break;
				case VariableDefinition v:
					x.Local = v.Index;
					break;
				case MethodReference mr:
					x.Type = Clean(mr.DeclaringType.Name);
					x.Method = mr.Name;
					x.ParamTypes = mr.Parameters.Select(p => Clean(p.ParameterType.Name)).ToArray();
					x.ParamNames = mr.Parameters.Select(p => p.Name).ToArray();
					if (x.ParamNames.Any(string.IsNullOrEmpty) && Resolved(mr) is MethodDefinition md)
					{
						x.ParamNames = md.Parameters.Select(p => p.Name).ToArray();
					}
					if (mr is GenericInstanceMethod g)
					{
						x.GenericArgs = g.GenericArguments.Select(a => Clean(a.Name)).ToArray();
					}
					break;
			}
			Match mm = Regex.Match(ins.OpCode.Name, @"^ldc\.i4\.(m1|\d)$");
			if (mm.Success)
			{
				x.Num = mm.Groups[1].Value == "m1" ? -1 : int.Parse(mm.Groups[1].Value);
			}
			Match lm = Regex.Match(ins.OpCode.Name, @"^(ld|st)loc\.(\d)$");
			if (lm.Success)
			{
				x.Local = int.Parse(lm.Groups[2].Value);
			}
			Match am = Regex.Match(ins.OpCode.Name, @"^ldarg\.(\d)$");
			if (
				am.Success
				&& int.Parse(am.Groups[1].Value) - (m.HasThis ? 1 : 0) is int a
				&& a >= 0
				&& a < m.Parameters.Count
			)
			{
				x.Str = m.Parameters[a].Name;
			}
			int pops = Il.StackCount(ins.OpCode.StackBehaviourPop.ToString());
			int pushes = Il.StackCount(ins.OpCode.StackBehaviourPush.ToString());
			if (ins.Operand is MethodReference sig)
			{
				bool ctor = ins.OpCode.Code == Code.Newobj;
				if (pops < 0)
					pops = sig.Parameters.Count + (sig.HasThis && !ctor ? 1 : 0);
				if (pushes < 0)
					pushes = sig.ReturnType.FullName == "System.Void" ? 0 : 1;
				if (ctor)
				{
					pops = sig.Parameters.Count;
					pushes = 1;
				}
			}
			if (pops < 0)
				pops = ins.OpCode.Code == Code.Ret ? (m.ReturnType.FullName == "System.Void" ? 0 : 1) : 0;
			x.Pops = pops;
			x.Pushes = Math.Max(0, pushes);
			list.Add(x);
		}
		return list;
	}

	/// <summary>A base class in another mod (BaseLib's CustomCardModel), read from that mod's file.</summary>
	private static TypeDefinition ResolvedType(TypeReference t)
	{
		try
		{
			return t.Resolve();
		}
		catch (AssemblyResolutionException)
		{
			return null;
		}
	}

	private static MethodDefinition Resolved(MethodReference mr)
	{
		try
		{
			return mr.Resolve();
		}
		catch (AssemblyResolutionException)
		{
			return null;
		}
	}
}
