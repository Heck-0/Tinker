using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Tinker.Engine;

/// <summary>A phrase that stands for a number (text.&lt;lang&gt;.jsonc): Find means Value; Replace writes the new one ({n}, or {p} for percent).</summary>
public sealed record Phrase(string Find, decimal Value, string Replace);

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

	public static string Format(decimal n) =>
		n.ToString(n == Math.Truncate(n) ? "0" : "0.##", CultureInfo.InvariantCulture);

	/// <summary>
	/// Applies every change to <paramref name="raw"/>. <paramref name="anchors"/> gives each value words that sit next to
	/// its number (a power's name), to pick between several of the same number. Returns the edited text and the
	/// changes it couldn't place.
	/// </summary>
	public static (string Text, List<ValueDef> Unplaced) Apply(
		string raw,
		IEnumerable<(ValueDef Value, decimal Now)> changes,
		IReadOnlyList<Phrase> phrases,
		Func<ValueDef, IEnumerable<string>> anchors
	)
	{
		string text = raw ?? "";
		List<ValueDef> unplaced = new List<ValueDef>();
		foreach ((ValueDef v, decimal now) in changes)
		{
			string replaced;
			if (v.Row != null)
			{
				// A multiplier row: a phrase for "100%" that takes the new percent.
				replaced = Phrased(text, phrases.Where(p => p.Value == 1 && p.Replace.Contains("{p}")), now);
			}
			else
			{
				// The number itself, as a whole word (not before an energy icon unless it's about energy), else a phrase for it.
				string number =
					NotInWord
					+ Regex.Escape(Format(v.Base + v.Shift))
					+ NotInWordAfter
					+ (AboutEnergy(v) ? "" : BeforeNoEnergy);
				replaced =
					ReplaceOnce(text, number, Format(now), anchors(v))
					?? Phrased(text, phrases.Where(p => p.Value == v.Base + v.Shift), now);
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
	private static string ReplaceOnce(string text, string pattern, string with, IEnumerable<string> anchors)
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
			: text.Substring(0, pick.Index) + "[green]" + with + "[/green]" + text.Substring(pick.Index + pick.Length);
	}

	private static string Phrased(string text, IEnumerable<Phrase> candidates, decimal now)
	{
		foreach (Phrase p in candidates)
		{
			string with = p.Replace.Replace("{n}", Format(now)).Replace("{p}", Format(now * 100));
			string done = ReplaceOnce(text, Regex.Escape(p.Find), with, null);
			if (done != null)
			{
				return done;
			}
		}
		return null;
	}
}
