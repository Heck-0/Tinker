using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tinker.Engine;
using Xunit;
using Xunit.Abstractions;

namespace Tinker.Tests;

/// <summary>Inline number edits against the game's real English and Chinese descriptions (read from SlayTheSpire2.pck).</summary>
public class TextTests
{
	private readonly ITestOutputHelper _out;

	public TextTests(ITestOutputHelper output) => _out = output;

	/// <summary>A file from the game's Godot package, or null.</summary>
	public static string PckFile(string name)
	{
		string pck = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Repo.GameDll)), "SlayTheSpire2.pck");
		using BinaryReader r = new BinaryReader(File.OpenRead(pck));
		r.ReadBytes(4);
		uint format = r.ReadUInt32();
		r.ReadBytes(12);
		r.ReadUInt32();
		ulong baseOffset = r.ReadUInt64();
		r.BaseStream.Position = (long)r.ReadUInt64();
		uint count = r.ReadUInt32();
		for (int i = 0; i < count; i++)
		{
			string path = Encoding.UTF8.GetString(r.ReadBytes((int)r.ReadUInt32())).TrimEnd('\0');
			ulong offset = r.ReadUInt64(),
				size = r.ReadUInt64();
			r.ReadBytes(20);
			if (path == name)
			{
				r.BaseStream.Position = (long)(baseOffset + offset);
				return Encoding.UTF8.GetString(r.ReadBytes((int)size));
			}
		}
		return null;
	}

	private static JsonNode Text(string lang) =>
		JsonNode.Parse(
			File.ReadAllText(Path.Combine(Repo.Root, "content", $"text.{lang}.jsonc")),
			null,
			new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
		);

	/// <summary>The placeholders' names in order of name, icons left out, and whether the braces still match.</summary>
	private static string Placeholders(string text) =>
		string.Join(
			" ",
			Regex
				.Matches(text, @"\{(\w+)")
				.Select(m => m.Groups[1].Value)
				.Where(n => n is not ("energyPrefix" or "singleStarIcon"))
				.OrderBy(n => n, StringComparer.Ordinal)
		) + (text.Count(c => c == '{') - text.Count(c => c == '}'));

	private static string Snake(string n) =>
		Regex.Replace(n, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", "_").ToUpperInvariant();

	/// <summary>One word for several multipliers stays when only one was bought (it gets a line); a multiplier with its own word is written in.</summary>
	[Theory]
	[InlineData(
		"eng",
		"The Block you gain and the damage you deal are doubled.",
		"Deals double damage to 2 enemies.",
		"2.1×"
	)]
	[InlineData("zhs", "你获得的格挡量和造成的伤害翻倍。", "对2名敌人造成双倍伤害。", "2.1倍")]
	public void MultipliersKeepASharedWord(string lang, string shared, string own, string written)
	{
		Words w = Words.Read(Text(lang), Text("eng"), _ => null);
		ValueDef Multiplier(string feeds) =>
			new ValueDef
			{
				Key = "c:X." + feeds + ":0",
				Sign = 1,
				Base = 2,
				Step = 0.1m,
				Feeds = feeds,
				Sites = { new Site("X", feeds, feeds, 0) },
			};
		ValueDef damage = Multiplier("damageMultiplier"),
			block = Multiplier("blockMultiplier");
		Dictionary<string, int> bought = new Dictionary<string, int> { [damage.Key] = 1 };
		Dictionary<string, decimal> vars = new Dictionary<string, decimal>();
		ValueDef[] values = { damage, block };
		string both = Writer.Write(shared, values, bought, vars, w, null, Writer.Shared(shared, values, vars, w)).Text;
		Assert.StartsWith(shared + "\n", both);
		Assert.EndsWith("+10%[/green]", both);
		string one = Writer.Write(own, new[] { damage }, bought, vars, w).Text;
		Assert.Contains(written, one);
		Assert.Contains("2", one.Replace(written, ""));
		Assert.DoesNotContain("\n", one);
	}

	[SkippableTheory]
	[InlineData("eng")]
	[InlineData("zhs")]
	public void EditsKeepPlaceholders(string lang)
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		JsonObject cards = JsonNode.Parse(PckFile($"localization/{lang}/cards.json")).AsObject();
		Words w = TextReviewTests.WordsFor(lang);
		GameDll dll = new GameDll(Repo.GameDll);
		int placed = 0,
			total = 0;
		List<string> missed = new List<string>(),
			broken = new List<string>();
		List<MultiplierRow> rows = new List<MultiplierRow>
		{
			new("Fisticuffs", "Fisticuffs", "CreatureCmd.GainBlock", "amount", 1, ""),
		};
		foreach ((string kind, var type) in dll.Items(false).Where(i => i.Kind == "card"))
		{
			string raw = (string)cards[Snake(type.Name) + ".description"];
			List<ValueDef> values = Values
				.Discover(dll.ItemFor(type), dll.PowerType, dll.PowerCode, null, rows)
				.Where(v => v.Sites.Count > 0 && v.PairedVar == null || v.Row != null)
				.ToList();
			if (raw == null || values.Count == 0)
			{
				continue;
			}
			foreach (ValueDef v in values)
			{
				total++;
				(string text, List<ValueDef> unplaced) = TextEdit.Apply(
					raw,
					new[] { (v, v.After(1)) },
					w,
					x => Writer.Anchors(x, w)
				);
				if (unplaced.Count == 0)
				{
					placed++;
				}
				else
				{
					missed.Add($"{type.Name} {v.Key} ({v.Base}): {raw.Replace("\n", " / ")}");
				}
				// Every placeholder is still there (an amount written as icons may take more or fewer of them).
				if (Placeholders(text) != Placeholders(raw))
				{
					broken.Add($"{type.Name} {v.Key}: {text}");
				}
			}
		}
		_out.WriteLine(
			$"{lang}: {placed} of {total} hard-coded numbers edited in place; the rest get a line under the description."
		);
		missed.Take(40).ToList().ForEach(_out.WriteLine);
		Assert.True(broken.Count == 0, string.Join("\n", broken));
	}

	private static string Write(string lang, string raw, ValueDef v, string power = null)
	{
		Words w = Words.Read(Text(lang), Text("eng"), key => key.EndsWith(".title") ? null : power);
		Dictionary<string, decimal> vars = new Dictionary<string, decimal>();
		return Writer.Write(raw, new[] { v }, new Dictionary<string, int> { [v.Key] = 1 }, vars, w, _ => false).Text;
	}

	private static ValueDef One(
		string feeds,
		string kind = "selection",
		decimal at = 1,
		int sign = 1,
		decimal step = 1
	) =>
		new ValueDef
		{
			Key = "c:X.OnPlay:0",
			Sign = sign,
			Base = at,
			Step = step,
			Feeds = feeds,
			Kind = kind,
			Sites = { new Site("X", "OnPlay", "OnPlay", 0) },
		};

	/// <summary>The cost orb shows a lower cost; the text has nothing to add.</summary>
	[Theory]
	[InlineData("cost")]
	[InlineData("stars")]
	public void CostAddsNoLine(string key)
	{
		ValueDef cost = new ValueDef
		{
			Key = key,
			Feeds = key,
			Kind = "cost",
			Sign = -1,
			Base = 3,
			Step = 1,
		};
		Assert.Equal("Draw 3 cards.", Write("eng", "Draw 3 cards.", cost));
	}

	/// <summary>A number goes into the sentence that states it, with the noun after it, never over what a trigger counts.</summary>
	[Fact]
	public void NumbersGoIntoTheSentence()
	{
		Assert.Equal(
			"Put 2 Skills from your Draw Pile into your Hand.",
			Write("eng", "Put a Skill from your Draw Pile into your Hand.", One("choose"))
		);
		Assert.Equal(
			"choose 2 Attacks or Skills in your Deck",
			Write("eng", "choose an Attack or Skill in your Deck", One("choose"))
		);
		Assert.Equal("Choose 2 Attack or Power cards.", Write("eng", "Choose an Attack or Power card.", One("choose")));
		Assert.Equal(
			"Add 0 [gold]Dazed[/gold] into your Hand.",
			Write("eng", "Add a [gold]Dazed[/gold] into your Hand.", One("statuses", "drawback", sign: -1))
		);
		Assert.Equal(
			"Draw 1 card.\nDiscard 0 cards.",
			Write("eng", "Draw 1 card.\nDiscard 1 card.", One("discard", "drawback", sign: -1))
		);
		Assert.Equal(
			"Whenever you create a [gold]Soul[/gold], add 2 [gold]Souls[/gold] to your Hand.",
			Write(
				"eng",
				"Whenever you create a [gold]Soul[/gold], add a [gold]Soul[/gold] to your Hand.",
				One("cardsMade")
			)
		);
		Assert.Equal(
			"每当你打出一张攻击牌时，将2张技能牌加入你的手牌。",
			Write("zhs", "每当你打出一张攻击牌时，将一张技能牌加入你的手牌。", One("cardsMade"))
		);
		Assert.Equal(
			"You receive 60% less damage.",
			Write("eng", "You receive 50% less damage.", One("DamageDecrease", "drawback", 0.5m, -1, 0.1m))
		);
		Assert.Equal(
			"Play a random Attack from your Hand twice.",
			Write("eng", "Play a random Attack from your Hand.", One("autoPlays", "repeat"))
		);
	}

	/// <summary>A power's own sentence takes the place of the card's, not a second copy of it under the text.</summary>
	[Fact]
	public void APowersSentenceReplacesTheCards()
	{
		string Of(string raw, string power) => Write("eng", raw, One("XPower", "power"), power: power);
		Assert.Equal(
			"Deal 5 damage.\nThe next 2 Skills you play cost 0.",
			Of(
				"Deal 5 damage.\nThe next Skill you play costs 0.",
				"The next {Amount:plural:Skill|[blue]{}[/blue] Skills} you play {Amount:plural:costs|cost} 0."
			)
		);
		// Nothing alike: the power's sentence is a line of its own.
		Assert.StartsWith("Deal 5 damage.\n", Of("Deal 5 damage.", "At the end of combat, gain {Amount} Gold."));
	}

	private static (List<ValueDef> Values, Words Words) Goliath()
	{
		ValueDef Part(string key) =>
			new ValueDef
			{
				Key = key,
				Sign = 1,
				Base = 1.2m,
				Step = 0.1m,
				Feeds = "DynamicVar",
				Kind = "triggerConstant",
			};
		return (
			new List<ValueDef> { Part("DamageMultiplier"), Part("SustainMultiplier") },
			Words.Read(Text("eng"), Text("eng"), _ => null)
		);
	}

	/// <summary>One number for several effects (Hextech's Goliath): one upgrade for all of them, shown as the text's percent.</summary>
	[Fact]
	public void ASharedNumberIsSoldOnce()
	{
		const string raw = "gain [blue]35%[/blue] Max HP, and gain [blue]20%[/blue] more damage, Block, and healing.";
		(List<ValueDef> values, Words w) = Goliath();
		Dictionary<string, decimal> vars = values.ToDictionary(v => v.Key, v => v.Base);
		List<List<ValueDef>> shared = Writer.Shared(raw, values, vars, w);
		Assert.Equal(values, Assert.Single(shared));
		Func<decimal, decimal> percent = Writer.AsPercent(raw, values, values[0], vars, w);
		Assert.Equal(20m, percent(1.2m));
		Assert.Equal(30m, percent(1.3m));

		string With(int damage, int sustain) =>
			Writer
				.Write(
					raw,
					values,
					new Dictionary<string, int> { ["DamageMultiplier"] = damage, ["SustainMultiplier"] = sustain }
						.Where(p => p.Value > 0)
						.ToDictionary(p => p.Key, p => p.Value),
					vars,
					w,
					_ => false,
					shared
				)
				.Text;
		Assert.Equal(raw.Replace("20%", "40%"), With(2, 2));
		// One bought alone before they were sold together: the number both share stays, a line says which one moved.
		Assert.StartsWith(raw + "\n", With(1, 0));
	}

	/// <summary>
	/// Damage, Block and healing multipliers under one number or one word are one upgrade (Hextech's Back To Basics and
	/// Overflow); with a word each, they're two (Vitruvian Minion).
	/// </summary>
	[Theory]
	[InlineData("eng", 1.4, "The Block you gain and the damage you deal increase by [blue]40%[/blue].", "50%")]
	[InlineData("eng", 2, "The Block you gain and the damage you deal are doubled.", "are multiplied by 2.1.")]
	[InlineData("zhs", 1.4, "你获得的[gold]格挡[/gold]和造成的伤害提升[blue]40%[/blue]。", "50%")]
	[InlineData("zhs", 2, "你获得的[gold]格挡[/gold]和造成的伤害翻倍。", "变为2.1倍")]
	[InlineData("eng", 2, "Cards deal double damage and gain double [gold]Block[/gold].", null)]
	public void MultipliersUnderOneNumberAreSoldOnce(string lang, double at, string raw, string after)
	{
		ValueDef Part(string feeds) =>
			new ValueDef
			{
				Key = "c:" + feeds,
				Sign = 1,
				Base = (decimal)at,
				Step = 0.1m,
				Feeds = feeds,
				Kind = "triggerConstant",
			};
		List<ValueDef> values = new List<ValueDef> { Part("blockMultiplier"), Part("damageMultiplier") };
		Words w = Words.Read(Text(lang), Text("eng"), _ => null);
		Dictionary<string, decimal> vars = new Dictionary<string, decimal>();
		List<List<ValueDef>> shared = Writer.Shared(raw, values, vars, w);
		if (after == null)
		{
			Assert.Empty(shared);
			return;
		}
		Assert.Equal(values, Assert.Single(shared));
		string text = Writer
			.Write(raw, values, values.ToDictionary(v => v.Key, _ => 1), vars, w, _ => false, shared)
			.Text;
		Assert.Contains(after, text);
		Assert.DoesNotContain("\n", text);
	}

	/// <summary>Two of the same number, one a percent: the words next to it say which one moves (Flying Kick's heal).</summary>
	[Fact]
	public void APercentIsNotTheOtherNumber()
	{
		const string raw =
			"execute monsters below ([blue]10[/blue] + [blue]8%[/blue]) and heal [blue]10%[/blue] of your max HP.";
		Assert.Equal(raw.Replace("10%", "11%"), Write("eng", raw, Named("Heal", "HealVar", 10)));
		Assert.Equal(raw.Replace("10[", "11["), Write("eng", raw, Named("BaseExecutePercent", "DynamicVar", 10)));
	}

	private static ValueDef Named(string key, string feeds, decimal at) =>
		new ValueDef
		{
			Key = key,
			Sign = 1,
			Base = at,
			Step = 1,
			Feeds = feeds,
		};
}
