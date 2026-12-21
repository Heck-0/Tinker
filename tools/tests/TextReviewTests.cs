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
/// prints the number), Edited (Tinker rewrote it), Line / Calculation (a line under the text), Hidden (nowhere).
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

	private static Words WordsFor(string lang)
	{
		JsonNode text = Jsonc($"text.{lang}.jsonc"),
			eng = Jsonc("text.eng.jsonc");
		JsonObject powers = JsonNode.Parse(TextTests.PckFile($"localization/{lang}/powers.json")).AsObject();
		return new Words
		{
			Tinker = key => (string)text["strings"]?[key] ?? (string)eng["strings"]?[key],
			PowerTitle = feeds => (string)powers[Snake(feeds) + ".title"],
			PowerText = feeds => (string)powers[Snake(feeds) + ".smartDescription"],
			AnchorsFor = feeds => (text["anchors"]?[feeds] as JsonArray)?.Select(a => (string)a),
			Phrases = (text["phrases"] as JsonArray)
				.Select(p => new Phrase((string)p["find"], (decimal)p["value"], (string)p["replace"], (string)p["for"]))
				.ToList(),
		};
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
			foreach (ValueDef v in values)
			{
				Dictionary<string, int> units = new Dictionary<string, int> { [v.Key] = 1 };
				(string text, var shown) = Writer.Write(
					raw,
					values,
					units,
					item.Vars.GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().Base),
					words
				);
				Shown how = shown.Single().How;
				counts[how]++;
				string filled = Fill(text, item, v, v.After(1) + v.Shift);
				rows.Add($"{type.Name}\t{v.Key}\t{how}\t{filled.Replace("\n", " / ")}");
			}
		}
		_out.WriteLine(string.Join(", ", counts.Select(c => $"{c.Key} {c.Value}")));
		RuleTests.Check($"text_review.{lang}.tsv", rows);
	}
}
