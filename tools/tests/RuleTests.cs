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
	public static Dictionary<string, Direction> Directions() =>
		Direction.Table(File.ReadAllText(Path.Combine(Repo.Root, "content", "directions.jsonc")));

	public static List<string> Table(GameDll dll, bool mods, List<string> rejected = null)
	{
		List<string> rows = new List<string>
		{
			"kind\titem\tkey\tsign\tbase\tstep\tkind\tfeeds\tpaired\twhy\ttwoWay\tsubject\tplaces",
		};
		foreach ((string kind, var type) in dll.Items(mods))
		{
			ItemCode item = dll.ItemFor(type);
			List<string> notOffered = new List<string>();
			foreach (
				ValueDef v in Values.Discover(
					item,
					dll.PowerType,
					dll.PowerCode,
					null,
					null,
					Directions(),
					dll.CardType,
					notOffered
				)
			)
			{
				// Where a hard-coded number is changed: each place's class, method and index among its constants.
				string places = string.Join(" ", v.Sites.Select(s => $"{s.Code}.{s.Owner}:{s.Index}"));
				rows.Add(
					$"{kind}\t{type.Name}\t{v.Key}\t{v.Sign}\t{v.Base}\t{v.Step}\t{v.Kind}\t{v.Feeds}\t{v.PairedVar}\t{v.Why}\t{(v.TwoWay ? "both" : "")}\t{v.Subject}\t{places}"
				);
			}
			foreach (string r in notOffered.Distinct())
			{
				rejected?.Add($"{kind}\t{type.Name}\t{r}");
			}
		}
		return rows;
	}

	internal static void Check(string file, List<string> rows)
	{
		string path = Repo.Data(file);
		if (Environment.GetEnvironmentVariable("TINKER_UPDATE_BASELINE") == "1" || !File.Exists(path))
		{
			File.WriteAllText(path, string.Join("\n", rows) + "\n");
			return;
		}
		HashSet<string> was = new HashSet<string>(File.ReadAllLines(path)),
			now = new HashSet<string>(rows);
		string diff = string.Join(
			"\n",
			was.Except(now).Select(l => "- " + l).Concat(now.Except(was).Select(l => "+ " + l)).Take(200)
		);
		Assert.True(diff.Length == 0, file + " changed (TINKER_UPDATE_BASELINE=1 to accept):\n" + diff);
	}

	[SkippableFact]
	public void GameValues()
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		List<string> rejected = new List<string> { "kind\titem\tkey\tbase\twhy not offered" };
		Check("values.tsv", Table(new GameDll(Repo.GameDll), false, rejected));
		Check("rejected.tsv", rejected);
	}

	[SkippableFact]
	public void HextechValues()
	{
		Skip.If(Repo.GameDll == null || Repo.HextechDll == null, "game or Hextech Runes not installed");
		List<string> rejected = new List<string> { "kind\titem\tkey\tbase\twhy not offered" };
		Check("values_hextech.tsv", Table(new GameDll(Repo.GameDll, Repo.HextechDll), true, rejected));
		Check("rejected_hextech.tsv", rejected);
	}

	/// <summary>
	/// Every row of directions.jsonc names a real value (a named value, or a constant "Item.c:...") and is needed: it
	/// changes the rules' direction, or it adds something the rules can't (limits, a label...).
	/// </summary>
	[SkippableFact]
	public void EveryDirectionOverrideIsNeeded()
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		GameDll dll = Repo.HextechDll == null ? new GameDll(Repo.GameDll) : new GameDll(Repo.GameDll, Repo.HextechDll);
		Dictionary<string, (ItemCode Item, VarInfo Var)> all = new Dictionary<string, (ItemCode, VarInfo)>();
		Dictionary<string, (ItemCode Item, string Key)> constants = new Dictionary<string, (ItemCode, string)>();
		foreach (
			(string kind, var type) in dll.Items(false)
				.Concat(
					Repo.HextechDll == null ? Enumerable.Empty<(string, Mono.Cecil.TypeDefinition)>() : dll.Items(true)
				)
		)
		{
			ItemCode item = dll.ItemFor(type);
			item.Vars.ForEach(v => all[type.Name + "." + v.Name] = (item, v));
			// The item's own constants, and those of the powers it applies (Hellraiser's lives in HellraiserPower).
			IEnumerable<ItemCode> powers = item
				.Methods.SelectMany(m => m.Body)
				.Where(x => x.IsCall && Rules.IsApplyPower(x) && x.GenericArgs.Length == 1)
				.Select(x => dll.PowerCode(x.GenericArgs[0]))
				.Where(p => p != null);
			foreach (var c in new[] { item }.Concat(powers).SelectMany(Values.AllConstants))
			{
				constants[type.Name + "." + c.Key] = (item, c.Key);
			}
		}
		bool Extra(Direction d) =>
			d.Min != null || d.Max != null || d.Neutral != null || d.Label != null || d.Shows != null || d.Refresh;
		bool Needed(KeyValuePair<string, Direction> d)
		{
			if (all.TryGetValue(d.Key, out var x))
			{
				return Extra(d.Value) || Rules.Decide(x.Item, x.Var, dll.PowerType).Sign != d.Value.Sign;
			}
			if (constants.TryGetValue(d.Key, out var c))
			{
				int now =
					Values.Discover(c.Item, dll.PowerType, dll.PowerCode).FirstOrDefault(v => v.Key == c.Key)?.Sign
					?? 0;
				return Extra(d.Value) || now != d.Value.Sign;
			}
			return false;
		}
		List<string> bad = Directions().Where(d => !Needed(d)).Select(d => d.Key).ToList();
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
		Dictionary<(string, string), string[]> legacy = File.ReadAllLines(Repo.Data(file))
			.Skip(1)
			.Select(l => l.Split('\t'))
			.Where(r => r.Length > 5)
			.ToDictionary(r => (r[1], r[2]));
		StringBuilder diff = new StringBuilder();
		foreach ((string kind, var type) in dll.Items(mods))
		{
			ItemCode item = dll.ItemFor(type);
			foreach (VarInfo v in item.Vars)
			{
				Verdict now = Rules.Decide(item, v, dll.PowerType);
				if (
					legacy.TryGetValue((type.Name, v.Name), out string[] r)
					&& (r[4] != now.Sign.ToString() || r[5] != now.Why)
				)
				{
					diff.AppendLine($"{type.Name}.{v.Name}: was {r[4]} {r[5]}, now {now.Sign} {now.Why}");
				}
			}
		}
		Assert.True(diff.Length == 0, diff.ToString());
	}
}
