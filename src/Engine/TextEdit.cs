using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Tinker.Engine;

/// <summary>A phrase that stands for a number (text.&lt;lang&gt;.jsonc): Find means Value; Replace writes the new one ({n}, or {p} for percent).</summary>
/// <summary>
/// Words that stand for a number. <paramref name="For"/> names what a value feeds (autoPlays) when the phrase is only for
/// those values: such a value is written only through its own phrases, never as a bare number or a general phrase.
/// </summary>
public sealed record Phrase(string Find, decimal Value, string Replace, string For = null);

/// <summary>
/// Edits an item's description template for its upgraded hard-coded numbers: a digit is swapped in place (any
/// language), a phrase through its pattern, and anything else becomes a line under the description.
/// </summary>
public static class TextEdit
{
	/// <summary>Placeholders ({Damage:diff()}, {IfUpgraded:show:a|b}) and tags are left alone; only plain text is searched.</summary>
	/// <summary>
	/// A number stands alone: no letter or digit touches it (12 isn't a 2, x2 isn't a 2), nor a % or a decimal point (1.5).
	/// A full stop after it (by 1.) and Chinese characters around it (减少1。, 生成1个) don't count: Chinese writes numbers
	/// right against its words.
	/// </summary>
	private const string NotInWord = @"(?<![^\W\u3400-\u9FFF]|[.%])",
		NotInWordAfter = @"(?![^\W\u3400-\u9FFF]|%|\.\d)";

	/// <summary>A number right before an energy icon (增加1{Energy:energyIcons()}) is an energy amount: only an energy or cost value takes it.</summary>
	private const string BeforeNoEnergy = @"(?!\s?\{[^{}]*energyIcons)";

	private static bool AboutEnergy(ValueDef v) =>
		v.Kind == "cost" || v.Feeds is "energy" or "EnergyVar" or "cost" or "costCut" or "costRise" or "targetCost";

	private static readonly Regex Protected = new Regex(@"\{[^{}]*(\{[^{}]*\}[^{}]*)*\}|\[[^\]]*\]");

	/// <summary>1st, 2nd, 3rd, 4th, 11th...</summary>
	public static string Ordinal(decimal n)
	{
		int i = (int)n;
		string suffix =
			i % 100 is >= 11 and <= 13 ? "th"
			: i % 10 == 1 ? "st"
			: i % 10 == 2 ? "nd"
			: i % 10 == 3 ? "rd"
			: "th";
		return i + suffix;
	}

	public static string Format(decimal n) =>
		n.ToString(n == Math.Truncate(n) ? "0" : "0.##", CultureInfo.InvariantCulture);

	/// <summary>
	/// Applies every change to <paramref name="raw"/>. <paramref name="anchors"/> gives each value words that sit next to
	/// its number (a power's name), to pick between several of the same number. <paramref name="green"/> says which
	/// values' new numbers are green (null: all). Returns the edited text and the changes it couldn't place.
	/// </summary>
	public static (string Text, List<ValueDef> Unplaced) Apply(
		string raw,
		IEnumerable<(ValueDef Value, decimal Now)> changes,
		IReadOnlyList<Phrase> phrases,
		Func<ValueDef, IEnumerable<string>> anchors,
		Func<ValueDef, bool> green = null
	)
	{
		string text = raw ?? "";
		List<ValueDef> unplaced = new List<ValueDef>();
		foreach ((ValueDef v, decimal now) in changes)
		{
			bool g = green?.Invoke(v) ?? true;
			string replaced;
			List<Phrase> own = phrases.Where(p => p.For != null && p.For == v.Feeds).ToList();
			if (own.Count > 0)
			{
				// Plays per automatic play: "play it" → "play it twice", never a digit that counts something else.
				replaced = Phrased(text, own.Where(p => p.Value == v.Base + v.Shift), now, g);
			}
			else if (v.Row != null)
			{
				// A multiplier row: a phrase for ×1 that takes the new percent ({p}) or the new total times ({t}: "Double" → "2.25×").
				replaced = Phrased(text, phrases.Where(p => p.For == null && p.Value == 1 && ForMultiplier(p)), now, g);
			}
			else
			{
				// The number itself, as a whole word (not before an energy icon unless it's about energy), else a phrase for it.
				string number =
					NotInWord
					+ Regex.Escape(Format(v.Base + v.Shift))
					+ NotInWordAfter
					+ (AboutEnergy(v) ? "" : BeforeNoEnergy);
				// An English ordinal ("your 2nd turn") takes the new one.
				string ordinal =
					NotInWord + Regex.Escape(Format(v.Base + v.Shift)) + "(?:st|nd|rd|th)" + NotInWordAfter;
				replaced =
					ReplaceOnce(text, number, Format(now), anchors(v), g)
					?? Phrased(
						text,
						phrases.Where(p =>
							p.For == null && p.Value == v.Base + v.Shift && (v.Kind == "multiplier") == ForMultiplier(p)
						),
						now,
						g
					)
					?? (
						now == Math.Truncate(now) && now > 0
							? ReplaceOnce(text, ordinal, Ordinal(now), anchors(v), g)
							: null
					);
			}
			if (replaced == null)
			{
				unplaced.Add(v);
			}
			else
			{
				text = replaced;
			}
		}
		return (text, unplaced);
	}

	/// <summary>Replaces the one match of <paramref name="pattern"/> in plain text, or the one nearest before an anchor word; null if neither is clear.</summary>
	private static string ReplaceOnce(string text, string pattern, string with, IEnumerable<string> anchors, bool green)
	{
		HashSet<int> inside = new HashSet<int>(
			Protected.Matches(text).SelectMany(m => Enumerable.Range(m.Index, m.Length))
		);
		List<Match> found = Regex.Matches(text, pattern).Where(m => !inside.Contains(m.Index)).ToList();
		Match pick = found.Count == 1 ? found[0] : null;
		if (pick == null && found.Count > 1 && anchors != null)
		{
			// The anchor word right before the number (Draw 1, 抽1张) or shortly after it (1 Weak).
			bool Near(Match m, string a)
			{
				int from = Math.Max(0, m.Index - a.Length - 3),
					after = m.Index + m.Length;
				return text.IndexOf(a, from, m.Index - from, StringComparison.OrdinalIgnoreCase) >= 0
					|| text.IndexOf(a, after, Math.Min(25, text.Length - after), StringComparison.OrdinalIgnoreCase)
						>= 0;
			}
			List<Match> near = found.Where(m => anchors.Any(a => a.Length > 0 && Near(m, a))).ToList();
			pick = near.Count == 1 ? near[0] : null;
		}
		return pick == null
			? null
			: text.Substring(0, pick.Index) + Green(with, green) + text.Substring(pick.Index + pick.Length);
	}

	/// <summary>The text in the game's upgrade green, or as it is.</summary>
	public static string Green(string text, bool green) => green ? "[green]" + text + "[/green]" : text;

	/// <summary>A phrase for a multiplier (a row, or a value of kind multiplier): a percent, a total times or a factor, not a count.</summary>
	private static bool ForMultiplier(Phrase p) => Regex.IsMatch(p.Replace, @"\{(p|t|x|w|times)\}");

	/// <summary>English for a whole factor: "twice", "three times"... ("{times}" in a phrase).</summary>
	public static string Times(decimal n) =>
		n switch
		{
			1 => "once",
			2 => "twice",
			>= 3 and <= 10 => new[] { "three", "four", "five", "six", "seven", "eight", "nine", "ten" }[(int)n - 3]
				+ " times",
			_ => Format(n) + " times",
		};

	private static string Phrased(string text, IEnumerable<Phrase> candidates, decimal now, bool green)
	{
		foreach (Phrase p in candidates)
		{
			// {w} and {times} need a whole factor (×2, not ×1.25): otherwise a later phrase writes it as a percent.
			bool whole = now == Math.Truncate(now);
			if (!whole && (p.Replace.Contains("{w}") || p.Replace.Contains("{times}")))
			{
				continue;
			}
			string with = p
				.Replace.Replace("{n}", Format(now))
				.Replace("{p}", Format(now * 100))
				.Replace("{t}", Format(1 + now))
				.Replace("{x}", Format(now))
				.Replace("{w}", Format(now))
				.Replace("{times}", whole ? Times(now) : "");
			string done = ReplaceOnce(text, Regex.Escape(p.Find), with, null, green);
			if (done != null)
			{
				return done;
			}
		}
		return null;
	}
}
