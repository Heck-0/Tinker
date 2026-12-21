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

	private static List<Phrase> Phrases(string lang) =>
		(Text(lang)["phrases"] as JsonArray)
			.Select(p => new Phrase((string)p["find"], (decimal)p["value"], (string)p["replace"], (string)p["for"]))
			.ToList();

	private static string Snake(string n) =>
		Regex.Replace(n, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", "_").ToUpperInvariant();

	[SkippableTheory]
	[InlineData("eng")]
	[InlineData("zhs")]
	public void EditsKeepPlaceholders(string lang)
	{
		Skip.If(Repo.GameDll == null, "game not installed");
		JsonObject cards = JsonNode.Parse(PckFile($"localization/{lang}/cards.json")).AsObject();
		List<Phrase> phrases = Phrases(lang);
		JsonObject anchors = Text(lang)["anchors"].AsObject();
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
					phrases,
					x =>
						(anchors[x.Feeds] as JsonArray)?.Select(a => (string)a)
						?? new[] { x.Feeds.Replace("Power", "") }
				);
				if (unplaced.Count == 0)
				{
					placed++;
				}
				else
				{
					missed.Add($"{type.Name} {v.Key} ({v.Base}): {raw.Replace("\n", " / ")}");
				}
				if (Regex.Matches(text, @"[{}]").Count != Regex.Matches(raw, @"[{}]").Count)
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
}
