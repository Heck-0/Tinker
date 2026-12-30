using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Tinker.Engine;

/// <summary>The words the writer takes from the game and Tinker's text files, in one language.</summary>
public sealed class Words
{
	/// <summary>Tinker's string for a key (text.&lt;lang&gt;.jsonc "strings"), or null.</summary>
	public Func<string, string> Tinker = _ => null;

	/// <summary>The game's name for a power ("StrengthPower" → "Strength"), or null.</summary>
	public Func<string, string> PowerTitle = _ => null;

	/// <summary>The game's description template for a power, with its {Amount} placeholders ("smartDescription"), or null.</summary>
	public Func<string, string> PowerText = _ => null;

	/// <summary>Tinker's words that sit next to a value's number, by what it feeds (text.&lt;lang&gt;.jsonc "anchors"), or null.</summary>
	public Func<string, IEnumerable<string>> AnchorsFor = _ => null;

	public IReadOnlyList<Phrase> Phrases = Array.Empty<Phrase>();

	public Grammar Grammar = new Grammar();

	/// <summary>
	/// The words of one of Tinker's text files (<paramref name="lang"/>, English where it has none) and the game's own
	/// text for a power's key ("LOOP_POWER.title"; null if it has none).
	/// </summary>
	public static Words Read(JsonNode lang, JsonNode eng, Func<string, string> powerText)
	{
		string Of(string feeds, string part) =>
			powerText(
				Regex.Replace(feeds, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", "_").ToUpperInvariant() + part
			);
		JsonNode g = lang?["grammar"];
		string Pattern(string key) => (string)g?[key] ?? "(?!)";
		return new Words
		{
			Tinker = key => (string)lang?["strings"]?[key] ?? (string)eng?["strings"]?[key],
			PowerTitle = feeds => Of(feeds, ".title"),
			// The one of the game's two texts that says the amount (Tag Team's is in its description).
			PowerText = feeds =>
				Of(feeds, ".smartDescription") is string smart && smart.Contains("{Amount") ? smart
				: Of(feeds, ".description") is string text && text.Contains("{Amount") ? text
				: null,
			AnchorsFor = feeds => (lang?["anchors"]?[feeds] as JsonArray)?.Select(a => (string)a),
			Phrases =
				(lang?["phrases"] as JsonArray)
					?.Select(p => new Phrase(
						(string)p["find"],
						(decimal)p["value"],
						(string)p["replace"],
						(string)p["for"]
					))
					.ToList() ?? new List<Phrase>(),
			Grammar = new Grammar
			{
				One = Pattern("one"),
				Trigger = Pattern("trigger"),
				Counts = Pattern("counts"),
				Less = Pattern("less"),
				NounEnd = Pattern("nounEnd"),
				Plus = (string)g?["plus"],
				PlusTimes = (string)g?["plusTimes"],
				Also = Pattern("also"),
				AlsoNumber = (string)g?["alsoNumber"] ?? "{n} ",
				Plurals =
					(g?["plurals"] as JsonObject)?.ToDictionary(p => p.Key, p => (string)p.Value)
					?? new Dictionary<string, string>(),
				Repeats =
					(g?["repeats"] as JsonObject)?.ToDictionary(
						r => r.Key,
						r => new RepeatForm((string)r.Value["in"], (string)r.Value["before"], (string)r.Value["add"])
					) ?? new Dictionary<string, RepeatForm>(),
			},
		};
	}

	public string Format(string key, params object[] args) => string.Format(Tinker(key) ?? key, args);
}

/// <summary>How the player sees an upgraded value in its item's text.</summary>
public enum Shown
{
	/// <summary>The game prints it through its own placeholder.</summary>
	Placeholder,

	/// <summary>Tinker wrote the new number into the text (a digit or a phrase).</summary>
	Edited,

	/// <summary>A line under the text: "Strength +1".</summary>
	Line,

	/// <summary>The card's cost orb shows it.</summary>
	Orb,

	/// <summary>Nowhere: the text has no number or placeholder for it.</summary>
	Hidden,
}

/// <summary>Writes an item's description with its upgraded values in it, from the game's template and Tinker's words.</summary>
public static class Writer
{
	private static string Spaced(string name) => Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");

	/// <summary>The power a value is the amount of: what it feeds, or for a var, the power its code applies with it.</summary>
	public static string PowerOf(ValueDef v)
	{
		if (v.Feeds.EndsWith("Power", StringComparison.Ordinal))
		{
			return v.Feeds;
		}
		if (v.Applies != null)
		{
			return v.Applies;
		}
		Match applied = Regex.Match(v.Why, @"^power amount \((\w+Power) ");
		return applied.Success ? applied.Groups[1].Value : null;
	}

	/// <summary>
	/// A value's label: for a calculated number's part, what it calculates ("Base Damage"); else the game's name for its
	/// power; else Tinker's word for what it feeds or its kind; else its name spaced out (never a constant's key).
	/// <paramref name="varNames"/> are the item's DynamicVars.
	/// </summary>
	public static string Label(ValueDef v, IEnumerable<string> varNames, Words w)
	{
		if (v.Key is "CalculationBase" or "CalculationExtra")
		{
			string calculated = varNames.FirstOrDefault(k => k.StartsWith("Calculated", StringComparison.Ordinal));
			if (calculated != null)
			{
				string noun = w.Tinker(calculated) ?? Spaced(calculated.Substring("Calculated".Length));
				return w.Format(v.Key == "CalculationBase" ? "calculationBase" : "calculationExtra", noun);
			}
		}
		string title = PowerOf(v) is string power ? w.PowerTitle(power) : null;
		string name = (v.PairedVar ?? v.Key).Contains(':') ? v.Feeds : v.PairedVar ?? v.Key;
		return title ?? w.Tinker(v.Feeds) ?? w.Tinker(v.Kind) ?? Spaced(name.Replace("Var", ""));
	}

	/// <summary>Words a value's number sits next to in the text, to find it when the number appears more than once.</summary>
	public static IEnumerable<string> Anchors(ValueDef v, Words w)
	{
		if (w.AnchorsFor(v.Feeds) is IEnumerable<string> words)
		{
			return words;
		}
		string title = PowerOf(v) is string power ? w.PowerTitle(power) : null;
		return title != null ? new[] { title } : Array.Empty<string>();
	}

	/// <summary>The text has a placeholder for the value (its own name, or the display var paired with it).</summary>
	private static bool HasPlaceholder(string raw, ValueDef v) =>
		raw.Contains("{" + v.Key) || v.PairedVar != null && raw.Contains("{" + v.PairedVar);

	private const string Star = "{singleStarIcon}";

	/// <summary>The text without what only shows in combat ({InCombat:...}, {IsTargeting:...}).</summary>
	private static string AlwaysShown(string raw)
	{
		foreach (string open in new[] { "{InCombat:", "{IsTargeting:" })
		{
			for (int at = raw.IndexOf(open); at >= 0; at = raw.IndexOf(open))
			{
				raw = raw.Remove(at, Sentences.PlaceholderEnd(raw, at) - at);
			}
		}
		return raw;
	}

	/// <summary>
	/// A power's description template with its amount filled in ({Amount}, {Amount:plural:card|{} cards}), colour tags
	/// dropped; null when it has anything else to fill that the item's own text (<paramref name="raw"/>) doesn't have.
	/// </summary>
	public static string FillAmount(string template, decimal amount, string raw = "")
	{
		if (template == null)
		{
			return null;
		}
		string n = TextEdit.Format(amount);
		System.Text.StringBuilder done = new System.Text.StringBuilder();
		for (int i = 0; i < template.Length; )
		{
			if (template[i] != '{')
			{
				done.Append(template[i++]);
				continue;
			}
			int depth = 0,
				end = i;
			do
			{
				depth +=
					template[end] == '{' ? 1
					: template[end] == '}' ? -1
					: 0;
				end++;
			} while (depth > 0 && end < template.Length);
			string inside = template.Substring(i + 1, end - i - 2);
			if (inside is "Amount" or "Amount:diff()")
			{
				done.Append(n);
			}
			else if (inside.StartsWith("Amount:plural:", StringComparison.Ordinal))
			{
				string[] forms = inside.Substring("Amount:plural:".Length).Split('|');
				string form = amount == 1 || forms.Length == 1 ? forms[0] : forms[1];
				done.Append(form.Replace("{}", n).Replace("{Amount}", n));
			}
			else if (Regex.Match(inside, @"^Amount:choose\(1\):([^|]*)\|(.*)$") is { Success: true } choose)
			{
				done.Append(choose.Groups[amount == 1 ? 1 : 2].Value.Replace("{}", n).Replace("{Amount}", n));
			}
			else if (inside == "Amount:energyIcons()")
			{
				done.Append("{energyPrefix:energyIcons(" + n + ")}");
			}
			else if (inside == "Amount:starIcons()" && amount == Math.Truncate(amount) && raw.Contains(Star))
			{
				done.Append(amount is >= 1 and <= 3 ? string.Concat(Enumerable.Repeat(Star, (int)amount)) : n + Star);
			}
			else if (raw.Contains("{" + inside + "}"))
			{
				// The item's own text has it too ({energyPrefix:energyIcons(1)}): the game fills it there as well.
				done.Append("{" + inside + "}");
			}
			else
			{
				return null;
			}
			i = end;
		}
		return Regex.Replace(done.ToString(), @"\[/?blue\]", "").Replace("\n", " ");
	}

	/// <summary>
	/// The line under the text for a value it couldn't write in: the power's own description at the new amount
	/// ("Echo Form: The first 2 cards you play each turn are played an extra time."), else Tinker's sentence for what
	/// it feeds or its kind ("line:autoPlays": {0} the new value, {1} the change, {2} the label, {3} the change's size,
	/// {4} the new value in English words: "twice"),
	/// else "Label +1".
	/// </summary>
	public static string Line(ValueDef v, int units, string raw, IEnumerable<string> varNames, Words w)
	{
		decimal now = v.After(units) + v.Shift,
			moved = v.After(units) - v.Base,
			by = Math.Abs(moved);
		string label = Label(v, varNames, w);
		if (
			v.Key == "CalculationExtra"
			&& varNames.FirstOrDefault(k => k.StartsWith("Calculated")) is string calculated
		)
		{
			// How much each thing counted gives, for a text that doesn't say what's counted: the total goes up as many times.
			string noun = w.Tinker(calculated) ?? Spaced(calculated.Substring("Calculated".Length));
			return w.Format("line:multiplier", TextEdit.Format(now), "", noun);
		}
		if (PowerOf(v) is string power && v.Step >= 1 && FillAmount(w.PowerText(power), now, raw) is string described)
		{
			return w.Format("powerLine", label, described);
		}
		// A fraction's change reads as percentage points ("+5%").
		string size = v.Step < 1 ? TextEdit.Format(by * 100) + "%" : TextEdit.Format(by);
		string change = (moved > 0 ? "+" : "−") + size;
		// A fraction other than a multiplier row keeps its change in percentage points.
		string template =
			v.Step >= 1 || v.Row != null ? w.Tinker("line:" + v.Feeds) ?? w.Tinker("line:" + v.Kind) : null;
		return template != null
			? string.Format(template, TextEdit.Format(now), change, label, size, TextEdit.Times(now))
			: $"{label} {change}";
	}

	/// <summary>
	/// The values that share one number in the text: "20% more damage, Block, and healing" is a damage multiplier and
	/// another one for Block and healing (and "are doubled" can be three). Changing it for one would say all of them changed, so they're sold together.
	/// They start equal, move alike, and the text with either upgraded is the same.
	/// </summary>
	public static List<List<ValueDef>> Shared(
		string raw,
		IReadOnlyList<ValueDef> values,
		IReadOnlyDictionary<string, decimal> vars,
		Words w
	)
	{
		string With(ValueDef v)
		{
			(string text, var shown) = Write(raw, values, new Dictionary<string, int> { [v.Key] = 1 }, vars, w);
			return shown[0].How == Shown.Edited ? text : null;
		}
		return values
			.Where(v => v.Kind != "cost")
			.GroupBy(v => (v.Base, v.Step, v.Sign, v.Min, v.Max, v.Form))
			.Where(g => g.Count() > 1)
			.SelectMany(g => g.Select(v => (Value: v, Text: With(v))).Where(x => x.Text != null).GroupBy(x => x.Text))
			.Where(g => g.Count() > 1)
			.Select(g => g.Select(x => x.Value).ToList())
			.ToList();
	}

	/// <summary>
	/// How a fraction reads where the text writes it as a percent: ×1.2 as "20% more", ×0.5 as "50% less" or "50%".
	/// Null when the text doesn't: then it's a plain number.
	/// </summary>
	public static Func<decimal, decimal> AsPercent(
		string raw,
		IReadOnlyList<ValueDef> values,
		ValueDef v,
		IReadOnlyDictionary<string, decimal> vars,
		Words w
	)
	{
		if (v.Step >= 1 || v.PairedVar != null)
		{
			return null;
		}
		decimal? Written(int units)
		{
			string text = Write(raw, values, new Dictionary<string, int> { [v.Key] = units }, vars, w).Text;
			Match m = Regex.Match(text, @"\[green\]([\d.]+)%\[/green\]");
			return m.Success
				? decimal.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
				: null;
		}
		// Two amounts, since at 0.5 "50%" and "50% less" read the same.
		return new Func<decimal, decimal>[] { x => (x - 1) * 100, x => (1 - x) * 100, x => x * 100 }.FirstOrDefault(
			read => Enumerable.Range(1, 2).All(n => Written(n) == read(v.After(n)))
		);
	}

	/// <summary>
	/// The description template with the item's upgraded values written in: hard-coded numbers edited in place (named
	/// values show through the game's own placeholders), the rest as green lines under it. Also says how each upgraded
	/// value is shown. <paramref name="vars"/>: the item's DynamicVars and their base values. <paramref name="green"/>:
	/// which values show in the game's upgrade green (null: all); the game shows green only in an upgrade preview.
	/// <paramref name="shared"/>: the values that share a number (<see cref="Shared"/>).
	/// </summary>
	public static (string Text, List<(ValueDef Value, Shown How)> Shown) Write(
		string raw,
		IReadOnlyList<ValueDef> values,
		IReadOnlyDictionary<string, int> units,
		IReadOnlyDictionary<string, decimal> vars,
		Words w,
		Func<ValueDef, bool> green = null,
		IReadOnlyList<List<ValueDef>> shared = null
	)
	{
		bool G(ValueDef v) => green?.Invoke(v) ?? true;
		List<ValueDef> upgraded = values.Where(v => units.ContainsKey(v.Key)).ToList();
		string calculated = vars.Keys.FirstOrDefault(k => k.StartsWith("Calculated", StringComparison.Ordinal));
		bool IsCalculation(ValueDef v) => v.Key is "CalculationBase" or "CalculationExtra" && calculated != null;
		// The game prints the total ("Deal 7 damage. Deals 3 more for each..."), not only in combat: its base is in it.
		bool InTotal(ValueDef v) =>
			v.Key == "CalculationBase" && IsCalculation(v) && AlwaysShown(raw).Contains("{" + calculated);
		foreach (ValueDef v in upgraded.Where(v => HasPlaceholder(raw, v)))
		{
			raw = Sentences.ShowUpgradedForm(raw, v.Key);
		}
		// "Lose [Energy]", where the item only shows what its power takes (Amnesia): as a plain number of icons, which
		// the power's own value can change.
		if (
			vars.TryGetValue("Energy", out decimal energy)
			&& values.All(v => v.Key != "Energy")
			&& upgraded.Any(v => v.Feeds == "energy" && v.Base == energy)
		)
		{
			raw = raw.Replace("{Energy:energyIcons()}", "{energyPrefix:energyIcons(" + TextEdit.Format(energy) + ")}");
		}
		bool IsOrb(ValueDef v) => v.Kind == "cost" && v.Key == v.Feeds;
		// Hard-coded numbers, and a named value the text writes out instead of a placeholder ("Draw 2 cards").
		List<(ValueDef, decimal)> changes = upgraded
			.Where(v =>
				!IsOrb(v)
				&& !InTotal(v)
				&& (v.Sites.Count > 0 && v.PairedVar == null || v.Row != null || !HasPlaceholder(raw, v))
			)
			.Select(v => (v, v.After(units[v.Key]) + v.Shift))
			.ToList();
		// A number several values share is written once when they all moved alike. Otherwise (one was bought before they
		// were sold together) it stays, and each has a line.
		int Units(ValueDef v) => units.TryGetValue(v.Key, out int n) ? n : 0;
		List<List<ValueDef>> groups = (shared ?? Array.Empty<List<ValueDef>>())
			.Where(g => g.Any(upgraded.Contains))
			.ToList();
		bool Together(List<ValueDef> g) => g.All(v => Units(v) == Units(g[0]));
		bool Follows(ValueDef v) => groups.Any(g => Together(g) && g.IndexOf(v) > 0);
		bool Apart(ValueDef v) => groups.Any(g => !Together(g) && g.Contains(v));
		List<(ValueDef Value, decimal)> edits = changes.Where(c => !Follows(c.Item1) && !Apart(c.Item1)).ToList();
		(string text, List<ValueDef> unplaced) = TextEdit.Apply(
			raw,
			edits,
			w,
			v => Anchors(v, w),
			green,
			v =>
				!IsCalculation(v) ? v.Feeds
				: v.Key == "CalculationExtra" ? TextEdit.PerCount
				: calculated is "CalculatedHits" or "CalculatedBlockGains" ? TextEdit.FlatTimes
				: TextEdit.FlatCount
		);
		// Prepared's discard shares its count with the draw, and the text shows both with one placeholder.
		foreach (ValueDef v in unplaced.Where(v => v.Feeds == "discardLess").ToList())
		{
			string fewer = Sentences.FewerThanShown(text, Anchors(v, w), vars, units[v.Key], w.Grammar, G(v));
			if (fewer != null)
			{
				text = fewer;
				unplaced.Remove(v);
			}
		}
		unplaced.AddRange(changes.Select(c => c.Item1).Where(Apart));
		// "2 Weak and Vulnerable" with only the Weak upgraded: the other one says its own number too.
		foreach (
			ValueDef v in values.Where(v => !upgraded.Contains(v) && !HasPlaceholder(raw, v) && v.Sites.Count == 0)
		)
		{
			if (
				PowerOf(v) is string power
				&& w.PowerTitle(power) is string title
				&& upgraded.Any(o => o.Base == v.Base && HasPlaceholder(raw, o))
			)
			{
				text = Sentences.Also(text, title, v.Base, w.Grammar, false) ?? text;
			}
		}
		text += string.Concat(
			unplaced.Select(v => "\n" + TextEdit.Green(Line(v, units[v.Key], raw, vars.Keys, w), G(v)))
		);
		Shown HowShown(ValueDef v) =>
			unplaced.Contains(v) ? Shown.Line
			: IsOrb(v) ? Shown.Orb
			: changes.Any(c => c.Item1 == v) ? Shown.Edited
			: HasPlaceholder(raw, v) || InTotal(v) ? Shown.Placeholder
			: Shown.Hidden;
		return (text, upgraded.Select(v => (v, HowShown(v))).ToList());
	}
}
