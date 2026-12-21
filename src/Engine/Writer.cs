using System;
using System.Collections.Generic;
using System.Linq;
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

	/// <summary>A line under the text with a calculated number's part: "Lightning per count: 2".</summary>
	Calculation,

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
		string title = v.Feeds.EndsWith("Power", StringComparison.Ordinal) ? w.PowerTitle(v.Feeds) : null;
		return title != null ? new[] { title } : Array.Empty<string>();
	}

	/// <summary>The text has a placeholder for the value (its own name, or the display var paired with it).</summary>
	private static bool HasPlaceholder(string raw, ValueDef v) =>
		raw.Contains("{" + v.Key) || v.PairedVar != null && raw.Contains("{" + v.PairedVar);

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
	/// The item's one simple placeholder ({Rooms}, {Combats:diff()}) for a number the code also writes as a constant:
	/// the var shows the same number but only for the text (Winged Boots's 3 rooms). Null when it isn't exactly one.
	/// </summary>
	private static string SameNumberVar(
		string raw,
		ValueDef v,
		IReadOnlyDictionary<string, decimal> vars,
		IReadOnlyList<ValueDef> values
	)
	{
		List<string> names = vars.Where(x =>
				x.Value == v.Base + v.Shift
				&& Regex.IsMatch(raw, @"\{" + Regex.Escape(x.Key) + @"(:diff\(\))?\}")
				&& !values.Any(o => o.Key == x.Key || o.PairedVar == x.Key)
			)
			.Select(x => x.Key)
			.ToList();
		return names.Count == 1 ? names[0] : null;
	}

	/// <summary>
	/// The description template with the item's upgraded values written in: hard-coded numbers edited in place (named
	/// values show through the game's own placeholders), the rest as green lines under it. Also says how each upgraded
	/// value is shown. <paramref name="vars"/>: the item's DynamicVars and their base values. <paramref name="green"/>:
	/// which values show in the game's upgrade green (null: all); the game shows green only in an upgrade preview.
	/// </summary>
	public static (string Text, List<(ValueDef Value, Shown How)> Shown) Write(
		string raw,
		IReadOnlyList<ValueDef> values,
		IReadOnlyDictionary<string, int> units,
		IReadOnlyDictionary<string, decimal> vars,
		Words w,
		Func<ValueDef, bool> green = null
	)
	{
		bool G(ValueDef v) => green?.Invoke(v) ?? true;
		List<ValueDef> upgraded = values.Where(v => units.ContainsKey(v.Key)).ToList();
		bool IsCalculation(ValueDef v) =>
			v.Key is "CalculationBase" or "CalculationExtra"
			&& vars.Keys.Any(k => k.StartsWith("Calculated", StringComparison.Ordinal));
		// Hard-coded numbers, and a named value the text writes out instead of a placeholder ("Draw 2 cards").
		List<(ValueDef, decimal)> changes = upgraded
			.Where(v =>
				v.Sites.Count > 0 && v.PairedVar == null
				|| v.Row != null
				|| !HasPlaceholder(raw, v) && !IsCalculation(v)
			)
			.Select(v => (v, v.After(units[v.Key]) + v.Shift))
			.ToList();
		// A calculated number's part the text doesn't print (Voltaic's Lightning per count): a line with its new value.
		List<ValueDef> calculations = upgraded.Where(v => IsCalculation(v) && !raw.Contains("{" + v.Key)).ToList();
		(string text, List<ValueDef> unplaced) =
			changes.Count == 0
				? (raw, new List<ValueDef>())
				: TextEdit.Apply(raw, changes, w.Phrases, v => Anchors(v, w), green);
		// A constant whose number the text shows through a var of its own (an enchantment's strength never is).
		foreach (ValueDef v in unplaced.Where(v => v.Feeds != "Enchant").ToList())
		{
			if (SameNumberVar(text, v, vars, values) is string name)
			{
				string now = TextEdit.Format(v.After(units[v.Key]) + v.Shift);
				text = Regex.Replace(text, @"\{" + Regex.Escape(name) + @"(:diff\(\))?\}", TextEdit.Green(now, G(v)));
				unplaced.Remove(v);
			}
		}
		text +=
			string.Concat(unplaced.Select(v => "\n" + TextEdit.Green(Line(v, units[v.Key], raw, vars.Keys, w), G(v))))
			+ string.Concat(
				calculations.Select(v =>
					"\n" + TextEdit.Green($"{Label(v, vars.Keys, w)}: {TextEdit.Format(v.After(units[v.Key]))}", G(v))
				)
			);
		Shown HowShown(ValueDef v)
		{
			if (unplaced.Contains(v))
			{
				return Shown.Line;
			}
			if (changes.Any(c => c.Item1 == v))
			{
				return Shown.Edited;
			}
			if (calculations.Contains(v))
			{
				return Shown.Calculation;
			}
			return HasPlaceholder(raw, v) ? Shown.Placeholder : Shown.Hidden;
		}
		return (text, upgraded.Select(v => (v, HowShown(v))).ToList());
	}
}
