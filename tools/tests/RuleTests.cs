using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Tinker.Engine;
using Xunit;

namespace Tinker.Tests;

/// <summary>
/// The engine on compiled code against baselines in data/: every value Discover finds for each game (values.tsv) and
/// Hextech Runes (values_hextech.tsv) item. Accept intended changes with TINKER_UPDATE_BASELINE=1.
/// </summary>
public class RuleTests
{
	public static Dictionary<string, int> Directions() => System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(Repo.Root, "content", "directions.jsonc")), null,
		new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true }).AsObject().ToDictionary(p => p.Key, p => (int)p.Value);

	public static List<string> Table(GameDll dll, bool mods)
	{
		List<string> rows = new List<string> { "kind\titem\tkey\tsign\tbase\tstep\tkind\tfeeds\tpaired\twhy" };
		foreach ((string kind, var type) in dll.Items(mods))
		{
			ItemCode item = dll.ItemFor(type);
			foreach (ValueDef v in Values.Discover(item, dll.PowerType, dll.PowerCode, dll.CostsX(type), null, null, Directions()))
			{
				rows.Add($"{kind}\t{type.Name}\t{v.Key}\t{v.Sign}\t{v.Base}\t{v.Step}\t{v.Kind}\t{v.Feeds}\t{v.PairedVar}\t{v.Why}");
			}
		}
		return rows;
	}

	private static void Check(string file, List<string> rows)
	{
		string path = Repo.Data(file);
		if (Environment.GetEnvironmentVariable("TINKER_UPDATE_BASELINE") == "1" || !File.Exists(path))
		{
			File.WriteAllText(path, string.Join("\n", rows) + "\n");
			return;
		}
		HashSet<string> was = new HashSet<string>(File.ReadAllLines(path)), now = new HashSet<string>(rows);
		string diff = string.Join("\n", was.Except(now).Select(l => "- " + l).Concat(now.Except(was).Select(l => "+ " + l)).Take(200));
		Assert.True(diff.Length == 0, file + " changed (TINKER_UPDATE_BASELINE=1 to accept):\n" + diff);
	}

	[SkippableFact]
	public void GameValues()
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		Check("values.tsv", Table(new GameDll(Repo.GameDll), false));
	}

	[SkippableFact]
	public void HextechValues()
	{
		Skip.If(Repo.GameDll == null || Repo.HextechDll == null, "game or Hextech Runes not installed");
		Check("values_hextech.tsv", Table(new GameDll(Repo.GameDll, Repo.HextechDll), true));
	}

	/// <summary>Every row of directions.jsonc names a real value and changes the rules' answer.</summary>
	[SkippableFact]
	public void EveryDirectionOverrideIsNeeded()
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		GameDll dll = Repo.HextechDll == null ? new GameDll(Repo.GameDll) : new GameDll(Repo.GameDll, Repo.HextechDll);
		Dictionary<string, (ItemCode Item, VarInfo Var)> all = new Dictionary<string, (ItemCode, VarInfo)>();
		foreach ((string kind, var type) in dll.Items(false).Concat(Repo.HextechDll == null ? Enumerable.Empty<(string, Mono.Cecil.TypeDefinition)>() : dll.Items(true)))
		{
			ItemCode item = dll.ItemFor(type);
			item.Vars.ForEach(v => all[type.Name + "." + v.Name] = (item, v));
		}
		List<string> bad = Directions().Where(d => !all.TryGetValue(d.Key, out var x) || Rules.Decide(x.Item, x.Var, dll.PowerType).Sign == d.Value).Select(d => d.Key).ToList();
		Assert.True(bad.Count == 0, "Not needed or not found: " + string.Join(", ", bad));
	}

	/// <summary>[Legacy] Named values keep the old engine's direction (legacy rules*.tsv: sign, why). Delete at cutover.</summary>
	[SkippableTheory, Trait("Legacy", "cutover")]
	[InlineData("rules.tsv", false)]
	[InlineData("rules_hextech.tsv", true)]
	public void NamedValuesMatchLegacy(string file, bool mods)
	{
		Skip.If(Repo.GameDll == null || (mods && Repo.HextechDll == null), "game or mod not installed");
		GameDll dll = mods ? new GameDll(Repo.GameDll, Repo.HextechDll) : new GameDll(Repo.GameDll);
		Dictionary<(string, string), string[]> legacy = File.ReadAllLines(Repo.Data(file)).Skip(1).Select(l => l.Split('\t')).Where(r => r.Length > 5).ToDictionary(r => (r[1], r[2]));
		StringBuilder diff = new StringBuilder();
		foreach ((string kind, var type) in dll.Items(mods))
		{
			ItemCode item = dll.ItemFor(type);
			foreach (VarInfo v in item.Vars)
			{
				Verdict now = Rules.Decide(item, v, dll.PowerType);
				if (legacy.TryGetValue((type.Name, v.Name), out string[] r) && (r[4] != now.Sign.ToString() || r[5] != now.Why))
				{
					diff.AppendLine($"{type.Name}.{v.Name}: was {r[4]} {r[5]}, now {now.Sign} {now.Why}");
				}
			}
		}
		Assert.True(diff.Length == 0, diff.ToString());
	}
}
