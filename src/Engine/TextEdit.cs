using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Tinker.Engine;

/// <summary>
/// Words that stand for a number (text.&lt;lang&gt;.jsonc): Find means Value; Replace writes the new one ({n}, or {p} for
/// percent). <paramref name="For"/>: only for values that feed this (autoPlays) or are of this kind (duration), and
/// tried before anything else.
/// </summary>
public sealed record Phrase(string Find, decimal Value, string Replace, string For = null);

/// <summary>
/// Edits an item's description template for its upgraded hard-coded numbers: a digit is swapped in place (any
/// language), a phrase through its pattern, and anything else becomes a line under the description.
/// </summary>
public static class TextEdit
{
	/// <summary>
	/// A number stands alone: no letter or digit touches it (12 isn't a 2, x2 isn't a 2), nor a % or a decimal point (1.5).
	/// A full stop after it (by 1.) and Chinese characters around it (减少1。, 生成1个) don't count: Chinese writes numbers
	/// right against its words.
	/// </summary>
	private const string NotInWord = @"(?<![^\W\u3400-\u9FFF]|[.%])",
		NotInWordAfter = @"(?![^\W\u3400-\u9FFF]|%|\.\d)";

	/// <summary>A number right before an energy icon (增加1{Energy:energyIcons()}) is an energy amount: only an energy or cost value takes it.</summary>
	private const string BeforeNoEnergy = @"(?!\s?\{[^{}]*energyIcons)";

	/// <summary>A multiplier's number is one the text writes as times (造成2倍伤害), never a count of something else.</summary>
	private const string TimesAfter = @"(?=\s?[×倍])";

	private static bool AboutEnergy(ValueDef v) =>
		v.Kind == "cost"
		|| v.Feeds is "energy" or "EnergyVar" or "cost" or "costCut" or "costRise" or "costMore" or "targetCost";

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

	/// <summary>What counts how often something happens: written as "twice" or "for each", never over a digit that counts something else.</summary>
	private static bool CountsTimes(string feeds) =>
		feeds is "autoPlays" or "passives" or PerCount or FlatCount or FlatTimes;

	/// <summary>What the two parts of a calculated number feed: how much each thing counted gives, and what's added on top (an amount, or a number of times).</summary>
	public const string PerCount = "perCount",
		FlatCount = "flatCount",
		FlatTimes = "flatTimes";

	/// <summary>
	/// Applies every change to <paramref name="raw"/> with the language's phrases and grammar (<paramref name="w"/>).
	/// <paramref name="anchors"/> gives each value words that sit next to its number (a power's name), to pick between
	/// several of the same number. <paramref name="green"/> says which values' new numbers are green (null: all).
	/// Returns the edited text and the changes it couldn't place.
	/// </summary>
	public static (string Text, List<ValueDef> Unplaced) Apply(
		string raw,
		IEnumerable<(ValueDef Value, decimal Now)> changes,
		Words w,
		Func<ValueDef, IEnumerable<string>> anchors,
		Func<ValueDef, bool> green = null,
		Func<ValueDef, string> feedsOf = null
	)
	{
		string text = raw ?? "";
		List<ValueDef> unplaced = new List<ValueDef>();
		foreach ((ValueDef v, decimal now) in changes)
		{
			string feeds = feedsOf?.Invoke(v) ?? v.Feeds;
			string replaced = Place(text, v, now, feeds, w, anchors(v)?.ToList(), green?.Invoke(v) ?? true);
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

	/// <summary>The text with one value written in, by the first rule that finds its place; null if none does.</summary>
	private static string Place(
		string text,
		ValueDef v,
		decimal now,
		string feeds,
		Words w,
		IReadOnlyList<string> anchors,
		bool green
	)
	{
		decimal was = v.Base + v.Shift;
		IEnumerable<Phrase> For(bool own) =>
			w.Phrases.Where(p => own ? p.For != null && (p.For == feeds || p.For == v.Kind) : p.For == null);
		if (v.Row != null)
		{
			// A multiplier row: a phrase for ×1 that takes the new percent ({p}) or the new total times ({t}: "Double" → "2.25×").
			return Phrased(text, For(own: false).Where(p => p.Value == 1 && ForMultiplier(p)), now, null, green);
		}
		if (Phrased(text, For(own: true).Where(p => p.Value == was), now, anchors, green) is string own)
		{
			return own;
		}
		if (CountsTimes(feeds))
		{
			return feeds is FlatCount or FlatTimes
					? Sentences.Plus(text, now - v.Base, feeds == FlatTimes, w.Grammar, green)
				: w.Grammar.Repeats.TryGetValue(feeds, out RepeatForm form) ? Sentences.Repeat(text, form, now, green)
				: null;
		}
		if (feeds == "Enchant")
		{
			return AfterEnchantment(text, now, green);
		}
		string power = Writer.PowerOf(v);
		string sentence =
			power != null && v.Step >= 1
				? Sentences.PowerSentence(
					text,
					Writer.FillAmount(w.PowerText(power), was, text),
					Writer.FillAmount(w.PowerText(power), now, text),
					green
				)
				: null;
		// "Draw 1 card and discard 1 card" is one amount twice: only the power's own sentence changes both.
		bool severalPlaces =
			sentence != null && Regex.Matches(w.PowerText(power), @"\{Amount(:diff\(\))?\}|\{\}").Count > 1;
		string one = was == 1 && GivesThings(v) ? Sentences.OneToMany(text, now, anchors, w.Grammar, green) : null;
		bool multiplier = Values.IsMultiplier(v);
		// The number itself, as a whole word (not before an energy icon unless it's about energy). "Lose 1 Strength" is a −1.
		string digit =
			NotInWord
			+ Regex.Escape(Format(Math.Abs(was)))
			+ NotInWordAfter
			+ (AboutEnergy(v) ? "" : BeforeNoEnergy)
			+ (multiplier ? TimesAfter : "");
		string Phrase() =>
			Phrased(
				text,
				For(own: false)
					.Where(p =>
						p.Value == was && (v.Kind == "multiplier" || v.Step < 1 && was < 1) == ForMultiplier(p)
					),
				now,
				multiplier ? anchors : null,
				green
			)
			// An English ordinal ("your 2nd turn") takes the new one.
			?? (
				now == Math.Truncate(now) && now > 0
					? Replace(
						text,
						NotInWord + Regex.Escape(Format(was)) + "(?:st|nd|rd|th)" + NotInWordAfter,
						Ordinal(now),
						anchors,
						green
					)
					: null
			);
		return (severalPlaces ? sentence : null)
			?? WholePercent(text, v, was, now, anchors, green)
			?? Replace(
				text,
				digit,
				Format(Math.Abs(now)),
				anchors,
				green,
				w.Grammar,
				Math.Abs(now),
				everyPlace: v.Feeds == "orbs",
				upgradedPart: v.Form == Form.Upgraded
			)
			?? (v.Step < 1 || power != null ? Sentences.Percent(text, was, now, w.Grammar, green) : null)
			?? (AboutEnergy(v) || v.Kind == "threshold" ? Sentences.EnergyIcons(text, was, now, green) : null)
			?? Phrase()
			// "Add a card" → "Add 2 cards", unless the power counts something else ("trigger an Orb's passive 2 times").
			?? (one != null && (sentence == null || Sentences.SameCount(one, sentence, now)) ? one : null)
			?? sentence
			?? (
				power != null && w.PowerTitle(power) is string title
					? Sentences.Also(text, title, now, w.Grammar, green)
					: null
			);
	}

	/// <summary>
	/// A percent kept as a whole number ("heal 10%" is 10), when the text has that number without a % too: the words
	/// next to it say which one it is. Null if they point at the other, or there's only one.
	/// </summary>
	private static string WholePercent(
		string text,
		ValueDef v,
		decimal was,
		decimal now,
		IReadOnlyList<string> anchors,
		bool green
	)
	{
		if (v.Step < 1 || anchors is not { Count: > 0 })
		{
			return null;
		}
		List<Match> found = Regex
			.Matches(text, NotInWord + Regex.Escape(Format(Math.Abs(was))) + @"%?(?![^\W\u3400-\u9FFF]|\.\d)")
			.ToList();
		Match near = found.Count > 1 ? Sentences.Closest(text, found, anchors) : null;
		return near?.Value.EndsWith('%') == true
			? text.Remove(near.Index, near.Length).Insert(near.Index, Green(Format(Math.Abs(now)) + "%", green))
			: null;
	}

	/// <summary>The value is how many of something you get, pick or lose: one of it can be written "a card".</summary>
	private static bool GivesThings(ValueDef v) =>
		v.Step >= 1
		&& v.Kind is not ("cost" or "threshold" or "multiplier")
		&& v.Feeds is not ("energy" or "hpLoss" or "repeat" or "plays");

	/// <summary>An enchantment's amount goes after its name, as the game writes it ("with Momentum 5").</summary>
	private static string AfterEnchantment(string text, decimal now, bool green)
	{
		MatchCollection found = Regex.Matches(text, @"\[purple\][^\[]*\[/purple\](?!\s*(\[blue\])?[\{\d])");
		if (found.Count != 1)
		{
			return null;
		}
		int end = found[0].Index + found[0].Length;
		// In front of another word ("Inky Shivs") the amount goes in brackets, so it doesn't count that word.
		bool last = Regex.IsMatch(text.Substring(end), @"^\s*([.,，。]|$)");
		return text.Insert(end, " " + (last ? Green(Format(now), green) : "(" + Green(Format(now), green) + ")"));
	}

	/// <summary>
	/// Replaces the one match of <paramref name="pattern"/> in plain text, or the one nearest an anchor word; null if
	/// neither is clear. <paramref name="count"/>: the noun after it agrees with this number. <paramref name="everyPlace"/>:
	/// one value for all of them (Rainbow's three "Channel 1"). <paramref name="upgradedPart"/>: if the text has a part only
	/// the upgraded card shows with the number in it, only there (Spinner's extra "Channel 1 Glass").
	/// </summary>
	private static string Replace(
		string text,
		string pattern,
		string with,
		IReadOnlyList<string> anchors,
		bool green,
		Grammar g = null,
		decimal? count = null,
		bool everyPlace = false,
		bool upgradedPart = false
	)
	{
		bool[] masked = Sentences.Masked(text);
		// A phrase may start with a tag of its own ("[gold]Plasma").
		List<Match> found = Regex
			.Matches(text, pattern)
			.Where(m => !masked[m.Index] || pattern.StartsWith(@"\[", StringComparison.Ordinal))
			.ToList();
		if (upgradedPart)
		{
			List<Match> parts = Regex.Matches(text, @"\{IfUpgraded:show:[^|{}]*\|").ToList();
			List<Match> inside = found
				.Where(m => parts.Any(p => p.Index < m.Index && m.Index < p.Index + p.Length))
				.ToList();
			found = inside.Count > 0 ? inside : found;
		}
		List<Match> picked =
			found.Count == 1 || everyPlace ? found
			: Sentences.Closest(text, found, anchors) is Match near ? new List<Match> { near }
			: new List<Match>();
		if (picked.Count == 0)
		{
			return null;
		}
		foreach (Match m in Enumerable.Reverse(picked))
		{
			text = count is decimal n
				? Sentences.Agree(text, m.Index, m.Length, n, g, green)
				: text.Substring(0, m.Index) + Green(with, green) + text.Substring(m.Index + m.Length);
		}
		return text;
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

	private static string Phrased(
		string text,
		IEnumerable<Phrase> candidates,
		decimal now,
		IReadOnlyList<string> anchors,
		bool green
	)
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
				.Replace("{3n}", Format(3 * now))
				.Replace("{x}", Format(now))
				.Replace("{w}", Format(now))
				.Replace("{times}", whole ? Times(now) : "");
			// Whole words only: "double" isn't the start of "doubled".
			string done = Replace(text, Regex.Escape(p.Find) + "(?![A-Za-z])", with, anchors, green);
			if (done != null)
			{
				return done;
			}
		}
		return null;
	}
}
