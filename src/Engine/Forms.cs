using System;
using System.Collections.Generic;
using System.Linq;

namespace Tinker.Engine;

/// <summary>Which form of a card, upgraded or not, some of its code runs on.</summary>
public enum Form
{
	Both,
	Unupgraded,
	Upgraded,
}

/// <summary>Reads "if (IsUpgraded) { ... } else { ... }" in a card's code.</summary>
public static class Forms
{
	/// <summary>The form of the card that runs the instruction at <paramref name="at"/>.</summary>
	public static Form Of(List<Instr> body, int at)
	{
		for (int i = 1; i + 1 < body.Count && i < at; i++)
		{
			Instr branch = body[i + 1];
			bool whenNot = branch.Op.StartsWith("brfalse", StringComparison.Ordinal),
				when = branch.Op.StartsWith("brtrue", StringComparison.Ordinal);
			if (!body[i].Calls("get_IsUpgraded") || !(when || whenNot) || !Il.IsThis(body, i - 1))
			{
				continue;
			}
			if (branch.Target is not int other || other <= i + 1)
			{
				continue;
			}
			if (at > i + 1 && at < other)
			{
				return whenNot ? Form.Upgraded : Form.Unupgraded;
			}
			// The rest of the method, when the first part leaves it; or an "else", when the first part jumps past it.
			Instr last = body[other - 1];
			bool inRest = Il.Exits(last) || last.Op.StartsWith("br", StringComparison.Ordinal) && last.Target > at;
			if (at >= other && inRest)
			{
				return whenNot ? Form.Unupgraded : Form.Upgraded;
			}
		}
		return Form.Both;
	}

	/// <summary>The one form that runs every one of these places, or Both.</summary>
	public static Form Of(IEnumerable<Form> places)
	{
		List<Form> forms = places.Distinct().ToList();
		return forms.Count == 1 ? forms[0] : Form.Both;
	}
}
