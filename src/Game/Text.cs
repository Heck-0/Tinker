using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HarmonyLib;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using Tinker.Engine;

namespace Tinker.Game;

/// <summary>Tinker's words (content/text.&lt;lang&gt;.jsonc, English and Chinese) and its edits to item descriptions.</summary>
public static class Text
{
	private static readonly Dictionary<string, JsonNode> Files = new Dictionary<string, JsonNode>();

	/// <summary>Which item a description LocString belongs to (set when the item adds its values to it).</summary>
	private static readonly ConditionalWeakTable<LocString, AbstractModel> Owners =
		new ConditionalWeakTable<LocString, AbstractModel>();

	private static string Language => LocManager.Instance?.Language ?? "eng";

	public static JsonNode File(string name)
	{
		if (!Files.TryGetValue(name, out JsonNode node))
		{
			using Stream s = typeof(Text).Assembly.GetManifestResourceStream("Tinker." + name);
			Files[name] = node =
				s == null
					? null
					: JsonNode.Parse(
						new StreamReader(s).ReadToEnd(),
						null,
						new JsonDocumentOptions
						{
							CommentHandling = JsonCommentHandling.Skip,
							AllowTrailingCommas = true,
						}
					);
		}
		return node;
	}

	private static JsonNode Lang(string lang) => File($"text.{lang}.jsonc");

	/// <summary>One of Tinker's strings in the game's language (Chinese or English).</summary>
	public static string T(string key, params object[] args)
	{
		string s = (string)Lang(Language)?["strings"]?[key] ?? (string)Lang("eng")["strings"]?[key] ?? key;
		return args.Length == 0 ? s : string.Format(s, args);
	}

	/// <summary>A value's label: the game's own name for its power, else Tinker's word for what it feeds, else its name spaced out.</summary>
	public static string Label(ValueDef v)
	{
		string title = PowerTitle(v.Feeds);
		if (title != null)
		{
			return title;
		}
		string word = (string)Lang(Language)?["strings"]?[v.Feeds] ?? (string)Lang(Language)?["strings"]?[v.Kind];
		return word ?? Regex.Replace((v.PairedVar ?? v.Key).Replace("Var", ""), "(?<=[a-z])(?=[A-Z])", " ");
	}

	public static string Snake(string n) =>
		Regex.Replace(n, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", "_").ToUpperInvariant();

	private static List<Phrase> Phrases =>
		(Lang(Language)?["phrases"] as JsonArray)
			?.Select(p => new Phrase((string)p["find"], (decimal)p["value"], (string)p["replace"]))
			.ToList() ?? new List<Phrase>();

	/// <summary>The game's name for a power ("StrengthPower" → "Strength"), or null when the value doesn't feed a power.</summary>
	private static string PowerTitle(string feeds)
	{
		if (!feeds.EndsWith("Power", StringComparison.Ordinal))
		{
			return null;
		}
		return LocString.GetIfExists("powers", Snake(feeds) + ".title")?.GetFormattedText();
	}

	/// <summary>Words a value's number sits next to in the text, to find it when the number appears more than once.</summary>
	private static IEnumerable<string> Anchors(ValueDef v)
	{
		if (Lang(Language)?["anchors"]?[v.Feeds] is JsonArray words)
		{
			return words.Select(a => (string)a);
		}
		string title = PowerTitle(v.Feeds);
		return title != null ? new[] { title } : Array.Empty<string>();
	}

	/// <summary>The description template with the item's upgraded hard-coded numbers written in (named values show through the game's own placeholders).</summary>
	public static string Edit(AbstractModel model, string raw)
	{
		IReadOnlyDictionary<string, int> units = Store.Of(model);
		// Also a labelled named value (directions table) whose number the text writes out instead of a placeholder.
		List<(ValueDef, decimal)> changes = Catalog
			.ValuesOf(model)
			.Where(v =>
				units.ContainsKey(v.Key)
				&& (
					v.Sites.Count > 0 && v.PairedVar == null
					|| v.Row != null
					|| v.Line && v.Sites.Count == 0 && !raw.Contains("{" + v.Key)
				)
			)
			.Select(v => (v, v.After(units[v.Key])))
			.ToList();
		if (changes.Count == 0)
		{
			return raw;
		}
		(string text, List<ValueDef> unplaced) = TextEdit.Apply(raw, changes, Phrases, Anchors);
		// A fraction's change reads as percentage points ("+5%").
		string Change(ValueDef v)
		{
			decimal moved = v.After(units[v.Key]) - v.Base;
			decimal by = Math.Abs(moved);
			return (moved > 0 ? "+" : "−") + (v.Step < 1 ? TextEdit.Format(by * 100) + "%" : TextEdit.Format(by));
		}
		return text + string.Concat(unplaced.Select(v => $"\n[green]{Label(v)} {Change(v)}[/green]"));
	}

	[HarmonyPatch(typeof(DynamicVarSet), nameof(DynamicVarSet.AddTo))]
	private static class OwnerPatch
	{
		private static readonly AccessTools.FieldRef<DynamicVar, AbstractModel> Owner = AccessTools.FieldRefAccess<
			DynamicVar,
			AbstractModel
		>("_owner");

		private static void Postfix(DynamicVarSet __instance, LocString str)
		{
			if (
				str != null
				&& __instance.Values.FirstOrDefault() is DynamicVar v
				&& Owner(v) is AbstractModel owner
				&& Store.Of(owner).Count > 0
			)
			{
				Owners.AddOrUpdate(str, owner);
			}
		}
	}

	[HarmonyPatch(typeof(LocString), nameof(LocString.GetRawText))]
	private static class RawTextPatch
	{
		private static void Postfix(LocString __instance, ref string __result)
		{
			if (
				Owners.TryGetValue(__instance, out AbstractModel owner)
				&& __instance.LocEntryKey.EndsWith(".description", StringComparison.Ordinal)
			)
			{
				try
				{
					__result = Edit(owner, __result);
				}
				catch (Exception ex)
				{
					Log.Warn("Description edit failed: " + ex.Message);
				}
			}
		}
	}
}
