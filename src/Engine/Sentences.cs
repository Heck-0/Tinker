using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Tinker.Engine;

/// <summary>A language's grammar the writer needs (text.&lt;lang&gt;.jsonc "grammar"): patterns, no item's own words.</summary>
public sealed class Grammar
{
	/// <summary>A word for one thing, as group 1: "a" in "Add a Soul", 一 in 一张.</summary>
	public string One = "(?!)";

	/// <summary>A clause that says when something happens ("Whenever you play a Skill"): what it counts is never what you get.</summary>
	public string Trigger = "(?!)";

	/// <summary>A sentence that counts something ("for each", "equal to").</summary>
	public string Counts = "(?!)";

	/// <summary>A percent is a reduction ("50% less", 降低50%): it matches the text around the number, with the number as #.</summary>
	public string Less = "(?!)";

	/// <summary>Words that end the noun after a number ("2 random Attacks | from your Draw Pile").</summary>
	public string NounEnd = "(?!)";

	/// <summary>One and many ("card": "cards"). Words not here don't change ("2 Dazed").</summary>
	public IReadOnlyDictionary<string, string> Plurals = new Dictionary<string, string>();

	/// <summary>A sentence that does something several times, by what the value feeds: which sentence, and what goes at its end.</summary>
	public IReadOnlyDictionary<string, RepeatForm> Repeats = new Dictionary<string, RepeatForm>();

	/// <summary>The end of a sentence that counts, for a flat amount on top (", plus {n}").</summary>
	public string Plus;

	/// <summary>The same when what's counted is times ("Hits": ", plus {times} more").</summary>
	public string PlusTimes;

	/// <summary>A second power that shares the first one's number ("2 Weak and Vulnerable"), as group 1; {title} is its name.</summary>
	public string Also = "(?!)";

	/// <summary>The second power's own number.</summary>
	public string AlsoNumber = "{n} ";
}

/// <summary>The sentence does its thing N times: <paramref name="In"/> finds it, <paramref name="Before"/> is where in it (else its end), <paramref name="Add"/> is what's written.</summary>
public sealed record RepeatForm(string In, string Before, string Add);

/// <summary>
/// Writes a value into the sentence that already states it, when there is no digit to swap: "Add a Soul" → "Add 2 Souls",
/// "50% less" → "60% less", "Play a random Attack" → "Play a random Attack twice", or a power's own sentence at its new amount.
/// </summary>
public static class Sentences
{
	private const string UpgradedOpen = "{IfUpgraded:show:";

	/// <summary>The index after the placeholder that opens at <paramref name="at"/>.</summary>
	public static int PlaceholderEnd(string text, int at)
	{
		int depth = 0,
			end = at;
		do
		{
			depth +=
				text[end] == '{' ? 1
				: text[end] == '}' ? -1
				: 0;
			end++;
		} while (depth > 0 && end < text.Length);
		return end;
	}

	/// <summary>
	/// The characters that aren't plain text: placeholders and tags. What {IfUpgraded:show:ALL cards|a card} shows is
	/// plain text.
	/// </summary>
	public static bool[] Masked(string text)
	{
		bool[] masked = new bool[text.Length];
		void Mask(int from, int to)
		{
			for (int i = from; i < to; i++)
			{
				masked[i] = true;
			}
		}
		void Scan(int from, int to)
		{
			for (int i = from; i < to; )
			{
				if (text[i] == '[' && text.IndexOf(']', i) is int close && close > i && close < to)
				{
					Mask(i, close + 1);
					i = close + 1;
				}
				else if (text[i] == '{')
				{
					int end = PlaceholderEnd(text, i);
					if (string.CompareOrdinal(text, i, UpgradedOpen, 0, UpgradedOpen.Length) == 0)
					{
						Mask(i, i + UpgradedOpen.Length);
						Scan(i + UpgradedOpen.Length, end - 1);
						Mask(end - 1, end);
					}
					else
					{
						Mask(i, end);
					}
					i = end;
				}
				else
				{
					masked[i] = text[i] == '|' && from > 0;
					i++;
				}
			}
		}
		Scan(0, text.Length);
		return masked;
	}

	/// <summary>
	/// A value the text prints only once the card is smithed ({IfUpgraded:show:{Cards} copies|a copy}) prints always
	/// after an upgrade of it.
	/// </summary>
	public static string ShowUpgradedForm(string text, string key)
	{
		for (int at = text.IndexOf(UpgradedOpen); at >= 0; at = text.IndexOf(UpgradedOpen, at + 1))
		{
			int end = PlaceholderEnd(text, at);
			string inside = text.Substring(at + UpgradedOpen.Length, end - 1 - at - UpgradedOpen.Length);
			int bar = 0;
			while (bar < inside.Length && inside[bar] != '|')
			{
				bar = inside[bar] == '{' ? PlaceholderEnd(inside, bar) : bar + 1;
			}
			string smithed = inside.Substring(0, bar);
			if (Regex.IsMatch(smithed, @"\{" + Regex.Escape(key) + @"\b"))
			{
				return text.Substring(0, at) + smithed + text.Substring(end);
			}
		}
		return text;
	}

	/// <summary>The sentences: where each starts and ends (its full stop not included).</summary>
	public static List<(int Start, int End)> Split(string text)
	{
		bool[] masked = Masked(text);
		List<(int, int)> found = new List<(int, int)>();
		int start = 0;
		for (int i = 0; i <= text.Length; i++)
		{
			if (i < text.Length && text[i] == '{')
			{
				int end = PlaceholderEnd(text, i);
				// A placeholder with its own line break holds whole sentences ({InCombat:...}): not part of this one.
				if (text.IndexOf('\n', i, end - i) >= 0)
				{
					if (start < i)
					{
						found.Add((start, i));
					}
					start = end;
				}
				i = end - 1;
				continue;
			}
			bool stop =
				i == text.Length
				|| !masked[i]
					&& (
						text[i] == '。'
						|| text[i] == '.' && (i + 1 == text.Length || !char.IsLetterOrDigit(text[i + 1]))
						// A line break ends a sentence, not one after a comma.
						|| text[i] == '\n' && !Regex.IsMatch(text.Substring(start, i - start), @"[,，]\s*$")
					);
			if (!stop)
			{
				continue;
			}
			while (start < i && char.IsWhiteSpace(text[start]))
			{
				start++;
			}
			if (start < i)
			{
				found.Add((start, i));
			}
			start = i + 1;
		}
		return found;
	}

	// ---------------------------------------------------------------- one → N

	/// <summary>"Add a Soul" → "Add 2 Souls": the one thing the sentence gives, not one a trigger counts; null if none or several are as likely.</summary>
	public static string OneToMany(string text, decimal now, IEnumerable<string> anchors, Grammar g, bool green)
	{
		bool[] masked = Masked(text);
		// Triggers read past placeholders, but not past the end of the sentence.
		List<Match> triggers = Regex.Matches(text, g.Trigger).ToList();
		List<Group> found = Regex
			.Matches(text, g.One)
			.Select(m => m.Groups[1])
			.Where(m => !masked[m.Index] && !triggers.Any(t => t.Index <= m.Index && m.Index < t.Index + t.Length))
			.ToList();
		Group pick = found.Count == 1 ? found[0] : Closest(text, found, anchors);
		return pick == null ? null : Agree(text, pick.Index, pick.Length, now, g, green);
	}

	/// <summary>The number whose anchor word is the nearest: right before it ("Draw 1"), or shortly after it ("1 Weak"); null for a tie or none.</summary>
	public static T Closest<T>(string text, IReadOnlyList<T> found, IEnumerable<string> anchors)
		where T : Capture
	{
		string[] words = (anchors ?? Array.Empty<string>()).Where(a => a.Length > 0).ToArray();
		int Distance(T m)
		{
			int best = int.MaxValue;
			string before = Regex.Replace(text.Substring(0, m.Index), @"\[[^\]]*\]", ""),
				after = Regex.Replace(text.Substring(m.Index + m.Length), @"\[[^\]]*\]", "");
			after = Regex.Match(after, @"^([^.。\n]|\.(?=\d))*").Value;
			foreach (string word in words)
			{
				int b = before.LastIndexOf(word, StringComparison.OrdinalIgnoreCase),
					a = after.IndexOf(word, StringComparison.OrdinalIgnoreCase);
				int gap = b < 0 ? int.MaxValue : before.Length - b - word.Length;
				if (gap <= 3)
				{
					best = Math.Min(best, gap);
				}
				if (a >= 0 && a <= 25)
				{
					best = Math.Min(best, a);
				}
			}
			return best;
		}
		var near = found.Select(m => (Match: m, Distance: Distance(m))).OrderBy(x => x.Distance).ToList();
		if (near.Count > 0 && near[0].Distance < int.MaxValue)
		{
			return near.Count == 1 || near[1].Distance > near[0].Distance ? near[0].Match : null;
		}
		// Else the only one whose sentence has the word ("Increase the cost of this card by 1").
		List<(int Start, int End)> sentences = Split(text);
		List<T> same = found
			.Where(m =>
				sentences.Any(s =>
					s.Start <= m.Index
					&& m.Index < s.End
					&& words.Any(w =>
						text.Substring(s.Start, s.End - s.Start).Contains(w, StringComparison.OrdinalIgnoreCase)
					)
				)
			)
			.ToList();
		return same.Count == 1 ? same[0] : null;
	}

	/// <summary>Writes a number over the span, and puts the noun after it in the plural or singular that goes with it ("1 card" → "2 cards").</summary>
	public static string Agree(string text, int at, int length, decimal now, Grammar g, bool green)
	{
		string rest = text.Substring(at + length);
		List<(int At, string Word)> nouns = new List<(int, string)>();
		bool either = false;
		foreach (Match t in Regex.Matches(rest, @"\[[^\]]*\]|\{|[A-Za-z’'-]+|\S"))
		{
			string word = t.Value;
			if (word == "{")
			{
				int end = PlaceholderEnd(rest, t.Index);
				string placeholder = rest.Substring(t.Index, end - t.Index);
				// The game's own noun after its own number.
				if (placeholder.Contains(":plural:"))
				{
					break;
				}
				if (!placeholder.StartsWith(UpgradedOpen, StringComparison.Ordinal))
				{
					rest = rest.Substring(0, t.Index) + new string('\u0001', end - t.Index) + rest.Substring(end);
				}
				continue;
			}
			if (word.StartsWith("[") || rest[t.Index] == '\u0001')
			{
				continue;
			}
			if (
				Regex.IsMatch(word, "^(" + g.NounEnd + ")$")
				|| !char.IsLetterOrDigit(word[0]) && word is not ("|" or "}" or "+" or ":")
			)
			{
				break;
			}
			if (word == "or")
			{
				either = true;
			}
			else if (g.Plurals.ContainsKey(word) || g.Plurals.Values.Contains(word))
			{
				if (nouns.Count > 0 && !either)
				{
					nouns.RemoveAt(nouns.Count - 1);
				}
				nouns.Add((t.Index, word));
				either = false;
			}
		}
		string tail = text.Substring(at + length);
		// "an Attack or Skill" → "2 Attacks or Skills", but "an Attack or Power card" → "2 Attack or Power cards".
		if (nouns.Count > 1 && nouns[^1].Word is "card" or "cards")
		{
			nouns.RemoveRange(0, nouns.Count - 1);
		}
		foreach ((int where, string word) in Enumerable.Reverse(nouns))
		{
			string one = g.Plurals.ContainsKey(word) ? word : g.Plurals.First(p => p.Value == word).Key;
			tail = tail.Substring(0, where) + (now == 1 ? one : g.Plurals[one]) + tail.Substring(where + word.Length);
		}
		return text.Substring(0, at) + TextEdit.Green(TextEdit.Format(now), green) + tail;
	}

	// ---------------------------------------------------------------- percents and energy icons

	/// <summary>
	/// The percent that shows a fraction: 0.5 as "50%", or "50% less" as what's left; or, in "40% less rather than 25%",
	/// the first one for a value that is the difference.
	/// </summary>
	public static string Percent(string text, decimal was, decimal now, Grammar g, bool green)
	{
		bool[] masked = Masked(text);
		List<(Match M, decimal P, bool Less)> found = Regex
			.Matches(text, @"(?<![\d.])\d+(?=%)")
			.Where(m => !masked[m.Index])
			.Select(m =>
			{
				string around =
					text.Substring(Math.Max(0, m.Index - 24), Math.Min(24, m.Index))
					+ "#"
					+ text.Substring(m.Index + m.Length, Math.Min(24, text.Length - m.Index - m.Length));
				return (m, decimal.Parse(m.Value), Regex.IsMatch(Regex.Replace(around, @"\[[^\]]*\]", ""), g.Less));
			})
			.ToList();
		decimal? After((Match M, decimal P, bool Less) x)
		{
			if (was >= 2 && was == Math.Truncate(was))
			{
				return x.P == was ? now : null;
			}
			return x.Less && x.P == (1 - was) * 100 ? (1 - now) * 100
				: !x.Less && x.P == was * 100 ? now * 100
				: !x.Less && x.P == (was - 1) * 100 ? (now - 1) * 100
				: null;
		}
		var fits = found.Select(x => (x.M, To: After(x))).Where(x => x.To != null).ToList();
		if (fits.Count == 0 && found.Count == 2 && found[0].P - found[1].P == was * 100)
		{
			fits.Add((found[0].M, found[0].P + (now - was) * 100));
		}
		if (fits.Count != 1)
		{
			return null;
		}
		(Match m, decimal? to) = fits[0];
		return text.Substring(0, m.Index)
			+ TextEdit.Green(TextEdit.Format(to.Value) + "%", green)
			+ text.Substring(m.Index + m.Length + 1);
	}

	/// <summary>An amount the text draws as energy icons ({energyPrefix:energyIcons(1)}), not the unit after a number ("costs 0 [icon]").</summary>
	public static string EnergyIcons(string text, decimal was, decimal now, bool green)
	{
		List<Match> found = Regex
			.Matches(text, @"(?<!\d(\[/?\w+\])*\s?)\{energyPrefix:energyIcons\((\d+)\)\}")
			.Where(m => m.Groups[2].Value == TextEdit.Format(was))
			.ToList();
		return found.Count == 1 && now == Math.Truncate(now)
			? text.Substring(0, found[0].Index)
				+ TextEdit.Green(Icons(now), green)
				+ text.Substring(found[0].Index + found[0].Length)
			: null;
	}

	/// <summary>N energy, as the game writes it: icons, or "0 [icon]".</summary>
	private static string Icons(decimal n) =>
		n >= 1 ? "{energyPrefix:energyIcons(" + TextEdit.Format(n) + ")}" : "0 {energyPrefix:energyIcons(1)}";

	// ---------------------------------------------------------------- the sentence done N times, and a flat amount on top

	/// <summary>"Play a random Attack from your Draw Pile" → "... twice"; null when no sentence does it, or it already says how many times.</summary>
	public static string Repeat(string text, RepeatForm form, decimal now, bool green)
	{
		// A number of times the smithed card has already ({IfUpgraded:show: twice|}): both of its forms go up.
		foreach ((int start, int end) in Split(text))
		{
			string sentence = text.Substring(start, end - start);
			if (!Regex.IsMatch(sentence, form.In))
			{
				continue;
			}
			Match smithed = Regex.Match(sentence, @"\{IfUpgraded:show:\s?(twice|两次)\|\}");
			if (smithed.Success)
			{
				string both =
					UpgradedOpen + TimesText(form.Add, now * 2, green) + "|" + TimesText(form.Add, now, green) + "}";
				return text.Substring(0, start + smithed.Index)
					+ both
					+ text.Substring(start + smithed.Index + smithed.Length);
			}
			int at = sentence.Length;
			if (
				form.Before != null
				&& Regex.Match(sentence, form.Before) is { Success: true } before
				&& before.Index > 0
			)
			{
				at = before.Index;
			}
			return text.Substring(0, start + at) + TimesText(form.Add, now, green) + text.Substring(start + at);
		}
		return null;
	}

	private static string TimesText(string add, decimal n, bool green)
	{
		string written = add.Replace("{times}", TextEdit.Times(n)).Replace("{n}", TextEdit.Format(n));
		string space = Regex.Match(written, @"^\s*").Value;
		return space + TextEdit.Green(written.Substring(space.Length), green);
	}

	/// <summary>"Deal damage equal to your Block" → "..., plus 1": a flat amount on top of what the sentence counts.</summary>
	public static string Plus(string text, decimal more, bool times, Grammar g, bool green)
	{
		string add = times ? g.PlusTimes : g.Plus;
		foreach ((int start, int end) in Split(text))
		{
			if (add != null && Regex.IsMatch(text.Substring(start, end - start), g.Counts))
			{
				string written = add.Replace("{times}", TextEdit.Times(more)).Replace("{n}", TextEdit.Format(more));
				return text.Substring(0, end) + TextEdit.Green(written, green) + text.Substring(end);
			}
		}
		return null;
	}

	// ---------------------------------------------------------------- powers

	/// <summary>"2 Weak and Vulnerable" → "2 Weak and 3 Vulnerable": a power with no number of its own.</summary>
	public static string Also(string text, string title, decimal now, Grammar g, bool green)
	{
		List<Match> found = Regex.Matches(text, g.Also.Replace("{title}", Regex.Escape(title))).ToList();
		if (found.Count != 1)
		{
			return null;
		}
		int at = found[0].Groups[1].Index + found[0].Groups[1].Length;
		string number = g.AlsoNumber.Replace("{n}", TextEdit.Format(now));
		return text.Substring(0, at)
			+ TextEdit.Green(number.TrimEnd(), green)
			+ number.Substring(number.TrimEnd().Length)
			+ text.Substring(at);
	}

	/// <summary>How much of the item's sentence a power's own must share to take its place.</summary>
	private const double SameSentence = 0.6;

	/// <summary>
	/// The item's sentence that says what the power does, in the power's own words at its new amount: "Your next Skill
	/// costs 0" → "The next 2 Skills you play cost 0". <paramref name="was"/> is the power's text at the amount the item
	/// gives now, to find the sentence by. Only the words that changed are green. Null when no sentence is close enough.
	/// </summary>
	public static string PowerSentence(string text, string was, string now, bool green)
	{
		if (was == null || now == null || was == now)
		{
			return null;
		}
		was = was.Trim().TrimEnd('.', '。');
		now = now.Trim().TrimEnd('.', '。');
		// Only a power that is one sentence.
		if (Split(now).Count != 1)
		{
			return null;
		}
		List<string> want = Tokens(was);
		var best = Split(text)
			.Select(s =>
			{
				List<string> has = Tokens(text.Substring(s.Start, s.End - s.Start));
				return (
					s.Start,
					s.End,
					Has: has,
					Like: (double)Common(has, want).Count / Math.Max(has.Count, want.Count)
				);
			})
			.OrderByDescending(s => s.Like)
			.FirstOrDefault();
		if (best.Has == null || best.Like < SameSentence)
		{
			return null;
		}
		// The unit the power's text leaves out ("costs 0" for "costs 0 [icon]") stays.
		if (best.Has[^1] is string unit && unit.Contains("energyIcons") && !now.Contains("energyIcons"))
		{
			now += (Regex.IsMatch(now, "[A-Za-z0-9]$") ? " " : "") + unit;
		}
		List<string> tokens = Tokens(now);
		HashSet<int> kept = Common(tokens, best.Has).ToHashSet();
		System.Text.StringBuilder written = new System.Text.StringBuilder();
		int at = 0;
		for (int i = 0; i < tokens.Count; i++)
		{
			int where = now.IndexOf(tokens[i], at, StringComparison.Ordinal);
			string gap = now.Substring(at, where - at);
			bool opens = green && !kept.Contains(i) && (i == 0 || kept.Contains(i - 1));
			bool closes = green && !kept.Contains(i) && (i == tokens.Count - 1 || kept.Contains(i + 1));
			written.Append(gap).Append(opens ? "[green]" : "").Append(tokens[i]).Append(closes ? "[/green]" : "");
			at = where + tokens[i].Length;
		}
		written.Append(now.Substring(at));
		return text.Substring(0, best.Start) + written + text.Substring(best.End);
	}

	/// <summary>
	/// Two edits count the same thing: the green number of one is before the same word in the other ("remove 2 cards").
	/// </summary>
	public static bool SameCount(string edited, string power, decimal n)
	{
		string Next(string text)
		{
			string plain = Regex.Replace(text, @"\[[^\]]*\]", "");
			Match m = Regex.Match(plain, @"(?<![\d.])" + Regex.Escape(TextEdit.Format(n)) + @"\s*([A-Za-z]+|.)");
			return m.Success ? m.Groups[1].Value : null;
		}
		return Next(edited) is string word && word == Next(power);
	}

	/// <summary>
	/// "Discard {Cards} cards" where the discard is <paramref name="fewer"/> less than the count it shares with the draw.
	/// </summary>
	public static string FewerThanShown(
		string text,
		IEnumerable<string> anchors,
		IReadOnlyDictionary<string, decimal> vars,
		decimal fewer,
		Grammar g,
		bool green
	)
	{
		foreach (string anchor in anchors ?? Array.Empty<string>())
		{
			Match m = Regex.Match(
				text,
				Regex.Escape(anchor) + @"\s?(\{(\w+)(:diff\(\))?\}(\s\{\2:plural:([^|{}]+)\|[^{}]+\})?)"
			);
			if (m.Success && vars.TryGetValue(m.Groups[2].Value, out decimal count))
			{
				Group shown = m.Groups[1];
				string noun = m.Groups[5].Success ? " " + m.Groups[5].Value : "";
				text = text.Substring(0, shown.Index) + noun + text.Substring(shown.Index + shown.Length);
				return Agree(text, shown.Index, 0, Math.Max(0, count - fewer), g, green);
			}
		}
		return null;
	}

	/// <summary>Words (a tagged name is one, a Chinese character is one), placeholders and marks.</summary>
	private static List<string> Tokens(string text)
	{
		List<string> tokens = new List<string>();
		for (int i = 0; i < text.Length; )
		{
			if (char.IsWhiteSpace(text[i]))
			{
				i++;
				continue;
			}
			int end =
				text[i] == '{'
					? PlaceholderEnd(text, i)
					: i
						+ Regex
							.Match(
								text.Substring(i),
								@"^(\[(\w+)\][^\[\]{}]*\[/\2\]|\[[^\]]*\]|[A-Za-z0-9’'%]+|.)",
								RegexOptions.Singleline
							)
							.Length;
			tokens.Add(text.Substring(i, end - i));
			i = end;
		}
		return tokens;
	}

	/// <summary>The indexes in <paramref name="a"/> of the longest run of tokens both have in the same order.</summary>
	private static List<int> Common(List<string> a, List<string> b)
	{
		static string Plain(string t) => Regex.Replace(t, @"\[[^\]]*\]", "").ToLowerInvariant();
		string[] x = a.Select(Plain).ToArray(),
			y = b.Select(Plain).ToArray();
		int[,] length = new int[x.Length + 1, y.Length + 1];
		for (int i = x.Length - 1; i >= 0; i--)
		{
			for (int j = y.Length - 1; j >= 0; j--)
			{
				length[i, j] = x[i] == y[j] ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
			}
		}
		List<int> shared = new List<int>();
		for (int i = 0, j = 0; i < x.Length && j < y.Length; )
		{
			if (x[i] == y[j])
			{
				shared.Add(i++);
				j++;
			}
			else if (length[i + 1, j] >= length[i, j + 1])
			{
				i++;
			}
			else
			{
				j++;
			}
		}
		return shared;
	}
}
