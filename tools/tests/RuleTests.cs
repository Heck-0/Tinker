using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
	/// Cards that use only the first card you pick (Headbutt): the patch can repeat what they do with it, in each of them,
	/// so "choose 2 cards" uses both.
	/// </summary>
	[SkippableFact]
	public void EveryPickCanBeUsed()
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		GameDll dll = new GameDll(Repo.GameDll);
		int found = 0;
		List<string> wrong = new List<string>();
		foreach ((_, var type) in dll.Items(false))
		{
			foreach (MethodCode m in dll.ItemFor(type).Methods)
			{
				for (int i = 0; i < m.Body.Count; i++)
				{
					if (m.Body[i].Type != "CardSelectCmd" || PickBlock.After(m.Body, i) is not (true, var block))
					{
						continue;
					}
					found++;
					if (block == null || block.End <= block.Restart || !m.Body[block.Store].Op.StartsWith("st"))
					{
						wrong.Add(type.Name + ": " + block);
					}
				}
			}
		}
		Assert.Empty(wrong);
		Assert.InRange(found, 28, 60);
	}

	/// <summary>
	/// A value only one form of the card uses is known as such (True Grit chooses once upgraded, and is random before),
	/// and a power's "1 for each of its amount" is sold once (Subroutine).
	/// </summary>
	[SkippableFact]
	public void FormsAndStacks()
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		GameDll dll = new GameDll(Repo.GameDll);
		List<ValueDef> Of(string name) =>
			Values.Discover(
				dll.ItemFor(dll.Items(false).First(i => i.Type.Name == name).Type),
				dll.PowerType,
				dll.PowerCode,
				null,
				null,
				Directions(),
				dll.CardType
			);
		List<ValueDef> grit = Of("TrueGrit");
		Assert.Equal(Form.Unupgraded, grit.Single(v => v.Key == "x:TrueGrit").Form);
		Assert.Equal(Form.Upgraded, grit.Single(v => v.Feeds == "choose").Form);
		Assert.Equal(Form.Both, grit.Single(v => v.Key == "Block").Form);
		Assert.Equal(Form.Upgraded, Of("Spinner").Single(v => v.Key == "o:Spinner").Form);
		Assert.Single(Of("Subroutine"));
		Assert.Contains(Of("KinglyPunch"), v => v.Key == "Damage");
	}

	/// <summary>A count the code divides by or waits to equal stops at 1: at 0 it would throw, or never trigger.</summary>
	[SkippableFact]
	public void CountsStopAtOne()
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		GameDll dll = new GameDll(Repo.GameDll);
		Dictionary<string, Direction> directions = Direction.Table(
			File.ReadAllText(Path.Combine(Repo.Root, "content", "directions.jsonc"))
		);
		string[] counts =
		{
			"Metronome.OrbCount",
			"StoneCalendar.DamageTurn",
			"BrilliantScarf.Cards",
			"HappyFlower.Turns",
		};
		List<string> found = new List<string>();
		foreach ((_, var type) in dll.Items(false))
		{
			foreach (
				ValueDef v in Values.Discover(dll.ItemFor(type), dll.PowerType, dll.PowerCode, null, null, directions)
			)
			{
				if (counts.Contains(type.Name + "." + v.Key))
				{
					found.Add(type.Name + "." + v.Key);
					Assert.Equal(1m, v.After(v.Room(0)));
				}
			}
		}
		Assert.Equal(counts.OrderBy(c => c), found.OrderBy(c => c));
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
}
