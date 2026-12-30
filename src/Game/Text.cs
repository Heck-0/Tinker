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

	/// <summary>The label of values sold together: theirs, or "Multiplier" when each has its own.</summary>
	public static string Label(List<ValueDef> group, AbstractModel model)
	{
		List<string> labels = group.Select(v => Label(v, model)).Distinct().ToList();
		return labels.Count == 1 || group[0].Step >= 1 ? labels[0] : T("multiplier");
	}

	/// <summary>The item's DynamicVars and their values.</summary>
	private static Dictionary<string, decimal> Vars(AbstractModel model) =>
		(model == null ? null : Catalog.DynamicVarsOf(model))?.Values.ToDictionary(v => v.Name, v => v.BaseValue)
		?? new Dictionary<string, decimal>();

	private static readonly Dictionary<string, Words> WordsByLanguage = new Dictionary<string, Words>();

	/// <summary>Tinker's words and the game's, in the game's language.</summary>
	private static Words Words =>
		WordsByLanguage.TryGetValue(Language, out Words words)
			? words
			: WordsByLanguage[Language] = Words.Read(
				Lang(Language),
				Lang("eng"),
				key =>
					key.EndsWith(".title", StringComparison.Ordinal)
						? LocString.GetIfExists("powers", key)?.GetFormattedText()
						: LocString.GetIfExists("powers", key)?.GetRawText()
			);

	/// <summary>
	/// The description template with the item's upgraded values written in (see Writer.Write). As in the game, numbers
	/// are green only in an upgrade preview: the Workshop's After copy, for the value it previews.
	/// </summary>
	public static string Edit(AbstractModel model, string raw)
	{
		string previewed = Previews.TryGetValue(model, out string key) ? key : null;
		return Writer
			.Write(
				raw,
				Catalog.ValuesOf(model).Where(v => Store.InUse(model, v)).ToList(),
				Store.Of(model),
				Vars(model),
				Words,
				v => v.Key == previewed,
				ReadingOf(model).Shared
			)
			.Text;
	}

	/// <summary>What an item's text says about its values: which share one number, and which it writes as percents.</summary>
	private sealed record Reading(List<List<ValueDef>> Shared, Dictionary<string, Func<decimal, decimal>> Percents);

	private static readonly Dictionary<(Type, string), Reading> Readings = new Dictionary<(Type, string), Reading>();

	private static Reading ReadingOf(AbstractModel model)
	{
		if (Readings.TryGetValue((model.GetType(), Language), out Reading known))
		{
			return known;
		}
		Reading reading = new Reading(new List<List<ValueDef>>(), new Dictionary<string, Func<decimal, decimal>>());
		string table =
			model is CardModel ? "cards"
			: model is RelicModel ? "relics"
			: "enchantments";
		try
		{
			string raw = LocString.GetIfExists(table, model.Id.Entry + ".description")?.GetRawText();
			List<ValueDef> values = Catalog.ValuesOf(model);
			if (raw != null)
			{
				Dictionary<string, decimal> vars = Vars(model);
				reading.Shared.AddRange(Writer.Shared(raw, values, vars, Words));
				foreach (ValueDef v in values)
				{
					if (Writer.AsPercent(raw, values, v, vars, Words) is Func<decimal, decimal> read)
					{
						reading.Percents[v.Key] = read;
					}
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"Could not read {model.Id.Entry}'s text: {ex.Message}");
		}
		return Readings[(model.GetType(), Language)] = reading;
	}

	/// <summary>
	/// The values sold with <paramref name="v"/>, itself included: those that share its number in the text
	/// (<see cref="Writer.Shared"/>), unless one of them was bought alone before.
	/// </summary>
	public static List<ValueDef> SoldWith(AbstractModel model, ValueDef v)
	{
		int Units(ValueDef x) => Store.Of(model).TryGetValue(x.Key, out int n) ? n : 0;
		List<ValueDef> group = ReadingOf(model).Shared.FirstOrDefault(g => g.Contains(v));
		return group != null && group.All(x => Units(x) == Units(v)) ? group : new List<ValueDef> { v };
	}

	/// <summary>A fraction as the item's text writes it: 1.2 as 20, for "20% more". Null when it isn't a percent there.</summary>
	public static decimal? Percent(AbstractModel model, ValueDef v, decimal value) =>
		ReadingOf(model).Percents.TryGetValue(v.Key, out Func<decimal, decimal> read) ? read(value) : null;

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
