using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tinker.Engine;
using Xunit;
using Xunit.Abstractions;

namespace Tinker.Tests;

/// <summary>
/// The text a player reads after one upgrade of each value of every game card, relic and enchantment, in English and
/// Chinese (data/text_review.&lt;lang&gt;.tsv): one file to read for bad or missing text. How: Placeholder (the game
/// prints the number), Edited (Tinker rewrote it), Line (a line under the text), Hidden (nowhere).
/// Placeholders of the item's other values show their numbers; the upgraded one shows its new number in [green].
/// </summary>
public class TextReviewTests
{
	private readonly ITestOutputHelper _out;

	public TextReviewTests(ITestOutputHelper output) => _out = output;

	private static JsonNode Jsonc(string file) =>
		JsonNode.Parse(
			File.ReadAllText(Path.Combine(Repo.Root, "content", file)),
			null,
			new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }
		);

	private static string Snake(string n) =>
		Regex.Replace(n, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", "_").ToUpperInvariant();

	public static Words WordsFor(string lang)
	{
		JsonNode text = Jsonc($"text.{lang}.jsonc"),
			eng = Jsonc("text.eng.jsonc");
		JsonObject powers = JsonNode.Parse(TextTests.PckFile($"localization/{lang}/powers.json")).AsObject();
		return Words.Read(text, eng, key => (string)powers[key]);
	}

	private static List<MultiplierRow> Multipliers() =>
		Jsonc("multipliers.jsonc")
			.AsArray()
			.Select(r => new MultiplierRow(
				(string)r["item"],
				(string)r["in"],
				(string)r["call"],
				(string)r["arg"],
				(int)r["nth"],
				(string)r["phrase"]
			))
			.ToList();

	/// <summary>Simple placeholders ({Damage}, {Damage:diff()}) as numbers; anything richer is left as written.</summary>
	private static string Fill(string text, ItemCode item, ValueDef upgraded, decimal after) =>
		Regex.Replace(
			text,
			@"\{(\w+)(:(diff|inverseDiff)\(\))?\}",
			m =>
			{
				string name = m.Groups[1].Value;
				if (name == upgraded.Key)
				{
					return $"[green]{TextEdit.Format(after)}[/green]";
				}
				if (name.StartsWith("Calculated", StringComparison.Ordinal))
				{
					// Out of combat a calculated number is its base.
					decimal start = item.Vars.FirstOrDefault(x => x.Name == "CalculationBase")?.Base ?? 0;
					return upgraded.Key == "CalculationBase"
						? $"[green]{TextEdit.Format(after)}[/green]"
						: TextEdit.Format(start);
				}
				if (name == upgraded.PairedVar)
				{
					return $"[green]{{{name}}}[/green]";
				}
				VarInfo var = item.Vars.FirstOrDefault(x => x.Name == name);
				return var != null ? TextEdit.Format(var.Base) : m.Value;
			}
		);

	[SkippableTheory]
	[InlineData("eng")]
	[InlineData("zhs")]
	public void Review(string lang)
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		GameDll dll = new GameDll(Repo.GameDll);
		Words words = WordsFor(lang);
		Dictionary<string, JsonObject> tables = new[] { "card", "relic", "enchantment" }.ToDictionary(
			k => k,
			k => JsonNode.Parse(TextTests.PckFile($"localization/{lang}/{k}s.json")).AsObject()
		);
		Dictionary<string, Direction> directions = RuleTests.Directions();
		List<MultiplierRow> multipliers = Multipliers();
		List<string> rows = new List<string> { "item\tvalue\thow\ttext after one upgrade" };
		Dictionary<Shown, int> counts = Enum.GetValues<Shown>().ToDictionary(h => h, _ => 0);
		foreach ((string kind, var type) in dll.Items(false))
		{
			string raw = (string)tables[kind][Snake(type.Name) + ".description"];
			ItemCode item = dll.ItemFor(type);
			List<ValueDef> values = Values.Discover(
				item,
				dll.PowerType,
				dll.PowerCode,
				null,
				multipliers,
				directions,
				dll.CardType
			);
			// As the game: only a card can carry upgrades into the powers it applies.
			values.RemoveAll(v => v.Sites.Count > 0 && v.Sites[0].Code != type.Name && kind != "card");
			if (raw == null || values.Count == 0)
			{
				continue;
			}
			Dictionary<string, decimal> vars = item
				.Vars.GroupBy(x => x.Name)
				.ToDictionary(g => g.Key, g => g.First().Base);
			// Values that share a number in the text are sold together: one row, under all their keys.
			List<List<ValueDef>> shared = Writer.Shared(raw, values, vars, words);
			foreach (ValueDef v in values.Where(v => shared.All(g => g.IndexOf(v) <= 0)))
			{
				List<ValueDef> sold = shared.FirstOrDefault(g => g[0] == v) ?? new List<ValueDef> { v };
				(string text, var shown) = Writer.Write(
					raw,
					values,
					sold.ToDictionary(x => x.Key, _ => 1),
					vars,
					words,
					null,
					shared
				);
				Shown how = shown.Select(s => s.How).Distinct().Single();
				counts[how]++;
				string filled = Fill(text, item, v, v.After(1) + v.Shift);
				rows.Add(
					$"{type.Name}\t{string.Join(" + ", sold.Select(x => x.Key))}\t{how}\t{filled.Replace("\n", " / ")}"
				);
			}
		}
		_out.WriteLine(string.Join(", ", counts.Select(c => $"{c.Key} {c.Value}")));
		RuleTests.Check($"text_review.{lang}.tsv", rows);
	}

	/// <summary>
	/// Every upgrade of an item bought together, once and three times: the text still has its placeholders whole, and
	/// nothing is said to be upgraded without showing it.
	/// </summary>
	[SkippableTheory]
	[InlineData("eng")]
	[InlineData("zhs")]
	public void AllUpgradesTogether(string lang)
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		GameDll dll = new GameDll(Repo.GameDll);
		Words words = WordsFor(lang);
		Dictionary<string, Direction> directions = RuleTests.Directions();
		List<MultiplierRow> multipliers = Multipliers();
		List<string> wrong = new List<string>();
		foreach (
			IGrouping<string, (string Kind, Mono.Cecil.TypeDefinition Type)> table in dll.Items(false)
				.GroupBy(i => i.Kind)
		)
		{
			JsonObject texts = JsonNode.Parse(TextTests.PckFile($"localization/{lang}/{table.Key}s.json")).AsObject();
			foreach ((string kind, var type) in table)
			{
				ItemCode item = dll.ItemFor(type);
				List<ValueDef> values = Values.Discover(
					item,
					dll.PowerType,
					dll.PowerCode,
					null,
					multipliers,
					directions,
					dll.CardType
				);
				values.RemoveAll(v => v.Sites.Count > 0 && v.Sites[0].Code != type.Name && kind != "card");
				if ((string)texts[Snake(type.Name) + ".description"] is not string raw || values.Count == 0)
				{
					continue;
				}
				Dictionary<string, decimal> vars = item
					.Vars.GroupBy(x => x.Name)
					.ToDictionary(g => g.Key, g => g.First().Base);
				foreach (int units in new[] { 1, 3 })
				{
					(string text, var shown) = Writer.Write(
						raw,
						values,
						values.ToDictionary(v => v.Key, _ => units),
						vars,
						words,
						units == 1 ? null : _ => false,
						Writer.Shared(raw, values, vars, words)
					);
					int depth = 0;
					bool whole =
						text.All(c =>
							(
								depth +=
									c == '{' ? 1
									: c == '}' ? -1
									: 0
							) >= 0
						)
						&& depth == 0;
					// As even as in the game's own text (Charge's has two closing tags for one opening).
					int Uneven(string s) => Regex.Matches(s, @"\[\w+\]").Count - Regex.Matches(s, @"\[/\w+\]").Count;
					bool tags = Uneven(text) == Uneven(raw);
					if (!whole || !tags || shown.Any(s => s.How == Shown.Hidden))
					{
						wrong.Add($"{type.Name} x{units}: {text}");
					}
				}
			}
		}
		Assert.True(wrong.Count == 0, string.Join("\n", wrong));
	}
}
