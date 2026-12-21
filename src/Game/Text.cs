using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.TextEffects;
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

	/// <summary>A value's label (see Writer.Label).</summary>
	public static string Label(ValueDef v, AbstractModel model) => Writer.Label(v, Vars(model).Keys, Words);

	/// <summary>The item's DynamicVars and their values.</summary>
	private static Dictionary<string, decimal> Vars(AbstractModel model) =>
		(model == null ? null : Catalog.DynamicVarsOf(model))?.Values.ToDictionary(v => v.Name, v => v.BaseValue)
		?? new Dictionary<string, decimal>();

	/// <summary>Tinker's words and the game's, in the game's language.</summary>
	private static Words Words =>
		new Words
		{
			Tinker = key => (string)Lang(Language)?["strings"]?[key] ?? (string)Lang("eng")?["strings"]?[key],
			PowerTitle = feeds => LocString.GetIfExists("powers", Snake(feeds) + ".title")?.GetFormattedText(),
			PowerText = feeds => LocString.GetIfExists("powers", Snake(feeds) + ".smartDescription")?.GetRawText(),
			AnchorsFor = feeds => (Lang(Language)?["anchors"]?[feeds] as JsonArray)?.Select(a => (string)a),
			Phrases = Phrases,
		};

	/// <summary>
	/// A calculated number's parts (Voltaic: base + per count × Lightning channeled), named after what the item
	/// calculates: "Base Damage", "Damage per count". Null for any other value.
	/// </summary>
	public static string Snake(string n) =>
		Regex.Replace(n, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", "_").ToUpperInvariant();

	private static List<Phrase> Phrases =>
		(Lang(Language)?["phrases"] as JsonArray)
			?.Select(p => new Phrase((string)p["find"], (decimal)p["value"], (string)p["replace"], (string)p["for"]))
			.ToList() ?? new List<Phrase>();

	/// <summary>
	/// The description template with the item's upgraded values written in (see Writer.Write). As in the game, numbers
	/// are green only in an upgrade preview: the Workshop's After copy, for the value it previews.
	/// </summary>
	public static string Edit(AbstractModel model, string raw)
	{
		string previewed = Previews.TryGetValue(model, out string key) ? key : null;
		return Writer
			.Write(raw, Catalog.ValuesOf(model), Store.Of(model), Vars(model), Words, v => v.Key == previewed)
			.Text;
	}

	private static readonly ConditionalWeakTable<AbstractModel, string> Previews = new();

	private static readonly Action<CardEnergyCost, bool> CostJustUpgraded = AccessTools.MethodDelegate<
		Action<CardEnergyCost, bool>
	>(AccessTools.PropertySetter(typeof(CardEnergyCost), nameof(CardEnergyCost.WasJustUpgraded)));

	private static readonly AccessTools.FieldRef<CardModel, bool> StarCostJustUpgraded = AccessTools.FieldRefAccess<
		CardModel,
		bool
	>("_wasStarCostJustUpgraded");

	/// <summary>
	/// Marks a copy of <paramref name="item"/> with <paramref name="key"/> just bought on it as an upgrade preview: the
	/// game's own "just upgraded" mark on the numbers that changed (they show green), and green in Tinker's edits.
	/// </summary>
	public static void Preview(AbstractModel copy, AbstractModel item, string key)
	{
		Previews.AddOrUpdate(copy, key);
		DynamicVarSet before = Catalog.DynamicVarsOf(item);
		foreach (DynamicVar v in Catalog.DynamicVarsOf(copy)?.Values ?? Enumerable.Empty<DynamicVar>())
		{
			if (before != null && before.TryGetValue(v.Name, out DynamicVar was) && was.BaseValue != v.BaseValue)
			{
				v.UpgradeValueBy(0);
			}
		}
		if (copy is CardModel card && item is CardModel original)
		{
			if (Store.CostOf(card) != Store.CostOf(original))
			{
				CostJustUpgraded(card.EnergyCost, true);
			}
			if (Store.StarCostOf(card) != Store.StarCostOf(original))
			{
				StarCostJustUpgraded(card) = true;
			}
		}
	}

	private static readonly AccessTools.FieldRef<DynamicVar, AbstractModel> Owner = AccessTools.FieldRefAccess<
		DynamicVar,
		AbstractModel
	>("_owner");

	[HarmonyPatch(typeof(DynamicVarSet), nameof(DynamicVarSet.AddTo))]
	private static class OwnerPatch
	{
		private static void Postfix(DynamicVarSet __instance, LocString str)
		{
			if (str == null)
			{
				return;
			}
			// The owner, from one of its vars; an item with none (Dualcast) is known from its upgrades.
			AbstractModel owner = __instance.Values.FirstOrDefault() is DynamicVar v ? Owner(v) : null;
			owner ??= Store.OwnerOf(__instance);
			if (owner != null && Store.Of(owner).Count > 0)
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
