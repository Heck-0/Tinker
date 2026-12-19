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
			?.Select(p => new Phrase((string)p["find"], (decimal)p["value"], (string)p["replace"]))
			.ToList() ?? new List<Phrase>();

	/// <summary>The description template with the item's upgraded values written in (see Writer.Write).</summary>
	public static string Edit(AbstractModel model, string raw) =>
		Writer.Write(raw, Catalog.ValuesOf(model), Store.Of(model), Vars(model), Words).Text;

	private static readonly AccessTools.FieldRef<DynamicVar, AbstractModel> Owner = AccessTools.FieldRefAccess<
		DynamicVar,
		AbstractModel
	>("_owner");

	/// <summary>The var shows a value Tinker upgraded on its item (the value itself, or the display var paired with it).</summary>
	private static bool UpgradedByTinker(DynamicVar var)
	{
		AbstractModel owner = Owner(var);
		IReadOnlyDictionary<string, int> units = owner == null ? null : Store.Of(owner);
		if (units == null || units.Count == 0)
		{
			return false;
		}
		return Catalog
			.ValuesOf(owner)
			.Any(v =>
				units.TryGetValue(v.Key, out int bought)
				&& bought != 0
				&& ((v.Key == var.Name && v.Sites.Count == 0) || v.PairedVar == var.Name)
			);
	}

	/// <summary>
	/// The game makes a number green only right after an upgrade (WasJustUpgraded) or when combat changes it. A number
	/// Tinker upgraded stays green whenever combat leaves it alone, like Tinker's edits to written-out numbers.
	/// </summary>
	[HarmonyPatch(typeof(DynamicVar), nameof(DynamicVar.ToHighlightedString))]
	private static class UpgradedGreenPatch
	{
		/// <summary>The number the var shows (not public in the game).</summary>
		private static readonly Func<DynamicVar, int> Shown = AccessTools.MethodDelegate<Func<DynamicVar, int>>(
			AccessTools.PropertyGetter(typeof(DynamicVar), "ShownValue")
		);

		private static bool Prefix(DynamicVar __instance, ref string __result)
		{
			bool unchangedByCombat = Shown(__instance) == (int)__instance.EnchantedValue;
			if (__instance.WasJustUpgraded || !unchangedByCombat || !UpgradedByTinker(__instance))
			{
				return true;
			}
			string shown = Shown(__instance).ToString(CultureInfo.InvariantCulture);
			__result = StsTextUtilities.HighlightChangeText(shown, 1);
			return false;
		}
	}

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
