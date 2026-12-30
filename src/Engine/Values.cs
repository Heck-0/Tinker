using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tinker.Engine;

/// <summary>One upgradable value of an item.</summary>
public sealed class ValueDef
{
	/// <summary>Saved key: a var's name, "c:Method:n" for a constant, or "m:n" for a multiplier row.</summary>
	public string Key = "";
	public int Sign;

	/// <summary>The value before any upgrade.</summary>
	public decimal Base;

	/// <summary>
	/// Added to the value wherever the player sees it (the Workshop, the description), not to what's stored or priced:
	/// an evoke value counts the evokes that leave the orb in place, the card's text counts the last one too ("twice").
	/// </summary>
	public decimal Shift;

	/// <summary>How much one unit moves the value (1, or 0.1 / 0.01 for fractions).</summary>
	public decimal Step = 1m;
	public string Kind = "generic";

	/// <summary>For a constant: every place in the code it's written (the same number with the same meaning moves together).</summary>
	public List<Site> Sites = new List<Site>();

	/// <summary>
	/// For a quantity (<see cref="Values"/>' Quantify): what its places work on ("f:_attacksPlayed"). Its places may
	/// hold the number right below <see cref="Base"/> (a counter's last count): each keeps its distance from it.
	/// </summary>
	public string Subject;

	/// <summary>A power's vars only its tooltip shows, holding this number: set to the bought value when the card applies it.</summary>
	public List<string> ShownVars = new List<string>();

	/// <summary>A display-only var that moves with this constant, and how (1: X, 100: X / 100, -100: 1 + X / 100).</summary>
	public string PairedVar;
	public int PairMode;

	/// <summary>
	/// For a multiplier row: the class whose code makes the call, the call ("CreatureCmd.GainBlock"), its argument, and
	/// which such call (1st, 2nd...).
	/// </summary>
	public MultiplierRow Row;

	/// <summary>What the number feeds, for labels: a power class, "draw", "block"...</summary>
	public string Feeds = "";
	public string Why = "";

	/// <summary>The power a plain named value is the amount of (Loop's "Loop"), or null.</summary>
	public string Applies;

	/// <summary>Limits from the directions table: the value never goes below Min or above Max.</summary>
	public decimal? Min,
		Max;

	/// <summary>The value that has no effect, for prices (from the directions table); otherwise 0, or 1 for a fraction.</summary>
	public decimal? Neutral;

	/// <summary>Run the method that holds this constant again after a purchase (it rebuilds a value from it).</summary>
	public bool Refresh;

	/// <summary>Shown as a line under the description when the text has no placeholder for it (directions table "label").</summary>
	public bool Line;

	/// <summary>
	/// Can be bought either way: the count of cards you pick to discard, Exhaust or put on your draw pile (more is a
	/// cost, and fuels discard / Exhaust / draw-pile synergies). Units below 0 move it the other way; Sign is the usual way.
	/// </summary>
	public bool TwoWay;

	/// <summary>
	/// A creation value (key "g:..."): the item's code makes one card or potion with one call, at Call (Index unused).
	/// Make says how Tinker makes more: "copy" (another copy of what was made), "random", "random:turn" or
	/// "random:combat" (another random card of the same type and pool, free this turn / combat like the first),
	/// "potion" or "potion:out" (another random potion), or "status" (a status or curse: lowering it to 0 skips it).
	/// </summary>
	public string Make;

	/// <summary>The method bodies holding the calls a call value works on (creation, and <see cref="Hooks"/>).</summary>
	public List<Site> Calls = new List<Site>();

	/// <summary>The card form whose code uses the value (True Grit's random Exhaust: only before the game's upgrade).</summary>
	public Form Form;

	/// <summary>How many cards you pick, where the code uses only the first (see <see cref="PickBlock"/>): the patch makes it use them all.</summary>
	public bool FirstPickOnly;

	/// <summary>For "autoplay:pick": the PileType number the extra cards are picked from.</summary>
	public int Pile;

	/// <summary>
	/// "Power.Var": the value is also that power's own DynamicVar, set when the item first applies it (a counter's
	/// start, Colossus's damage taken).
	/// </summary>
	public string PowerVar;

	/// <summary>
	/// For a random creation: the card's own filter on what it picks from (the lambda passed to Where: Blot Out the
	/// Sky's "has the Shoot tag"), as its class and method name, so extras pass it too. Null: it picks from the whole pool.
	/// </summary>
	public string FilterClass,
		FilterMethod;

	/// <summary>The value after <paramref name="units"/> bought; each unit moves it one step the good way (a negative count, the other way).</summary>
	public decimal After(int units) => Base + units * Step * Sign;

	/// <summary>
	/// How many more units fit after <paramref name="have"/>: the usual way (<paramref name="direction"/> 1) or, for a
	/// two-way value, the other way (-1). A value stops at its limits; a positive one never goes below 0 (a threshold,
	/// below 1). int.MaxValue when nothing stops it.
	/// </summary>
	public int Room(int have, int direction = 1)
	{
		if (direction < 0 && !TwoWay)
		{
			return 0;
		}
		decimal now = After(have);
		bool growing = Sign * direction > 0;
		decimal? limit = growing ? Max : Min ?? (Base > 0 ? (Kind == "threshold" ? 1m : 0m) : null);
		if (limit is not decimal end)
		{
			return int.MaxValue;
		}
		decimal room = growing ? (end - now) / Step : (now - end) / Step;
		return Math.Max(0, (int)Math.Floor(room + 0.0001m));
	}
}

/// <summary>
/// A directions.jsonc row. A number is just the direction (+1, -1, or 0 for never). An object can also give limits
/// (min, max), the value with no effect for prices (neutral), the Tinker word that labels it (label: also shown as a
/// line under the description when the text has no placeholder for it), the named value that shows a hard-coded
/// number (shows), and whether to run the method that holds the number again after a purchase (refresh). A row
/// whose key is a constant's ("Item.c:...") brings in, turns around or turns off a hard-coded number.
/// </summary>
public sealed record Direction(
	int Sign,
	decimal? Min = null,
	decimal? Max = null,
	decimal? Neutral = null,
	string Label = null,
	string Shows = null,
	bool Refresh = false
)
{
	public static Dictionary<string, Direction> Table(string jsonc)
	{
		JsonDocumentOptions options = new JsonDocumentOptions
		{
			CommentHandling = JsonCommentHandling.Skip,
			AllowTrailingCommas = true,
		};
		JsonObject root = JsonNode.Parse(jsonc ?? "{}", null, options) as JsonObject ?? new JsonObject();
		return root.ToDictionary(p => p.Key, p => Row(p.Value));
	}

	private static Direction Row(JsonNode node)
	{
		if (node is not JsonObject o)
		{
			return new Direction((int)node);
		}
		return new Direction(
			(int)o["sign"],
			(decimal?)o["min"],
			(decimal?)o["max"],
			(decimal?)o["neutral"],
			(string)o["label"],
			(string)o["shows"],
			(bool?)o["refresh"] ?? false
		);
	}

	/// <summary>Copies the row's limits, label and refresh onto a value.</summary>
	public ValueDef Apply(ValueDef v)
	{
		v.Min = Min;
		v.Max = Max;
		v.Neutral = Neutral;
		v.Refresh = Refresh;
		if (Label != null)
		{
			v.Feeds = Label;
			v.Line = true;
		}
		return v;
	}
}

/// <summary>
/// A multiplier the game doesn't have (multipliers.jsonc): multiply argument Arg of the Nth Call in class In's code,
/// for Item; Phrase is the text it rewrites.
/// </summary>
public sealed record MultiplierRow(string Item, string In, string Call, string Arg, int Nth, string Phrase);

/// <summary>
/// A constant's place: the class that holds it (the item or a power), the method body, and its index among that
/// body's constants.
/// </summary>
public readonly record struct Site(string Code, string Method, string Owner, int Index);

/// <summary>Finds an item's values: named values, hard-coded constants, and display-only vars paired with a constant.</summary>
public static partial class Values
{
	/// <summary>Effect calls whose argument, by parameter name, is a number the player sees. Value: what it feeds.</summary>
	private static readonly Dictionary<string, string> Feeds = new Dictionary<string, string>
	{
		["amount"] = "amount",
		["count"] = "count",
		["damagePerHit"] = "damage",
		["hitCount"] = "hits",
		["selectCount"] = "choose",
		["maxCount"] = "choose",
		["minCount"] = "choose",
	};

	/// <summary>Methods that are never play logic: constructors, the value list, the game's own upgrade, visuals.</summary>
	private static bool Skipped(MethodCode m) =>
		m.Owner is ".ctor" or ".cctor" or "OnUpgrade" or "get_CanonicalVars" or "get_ExtraHoverTips"
		|| m.Owner.Contains("Vfx")
		|| m.Owner.Contains("Anim")
		|| m.Owner.Contains("Sfx")
		|| m.Owner.StartsWith("get_Portrait", StringComparison.Ordinal);

	/// <summary>The directions row for one of the item's values, or null.</summary>
	private static Direction RowFor(IReadOnlyDictionary<string, Direction> directions, ItemCode item, string key) =>
		directions != null && directions.TryGetValue(item.Name + "." + key, out Direction row) ? row : null;

	private static ValueDef WithRow(ValueDef v, Direction row) => row == null ? v : row.Apply(v);

	public static List<ValueDef> Discover(
		ItemCode item,
		Func<string, int> powerType,
		Func<string, ItemCode> powerCode,
		IReadOnlyDictionary<string, string> exceptions = null,
		IEnumerable<MultiplierRow> multipliers = null,
		IReadOnlyDictionary<string, Direction> directions = null,
		Func<string, int> cardType = null,
		List<string> rejected = null
	)
	{
		List<Read> reads = Rules.Reads(item).ToList();
		List<ValueDef> values = NamedValues(item, powerType, directions);

		// Hard-coded numbers, in the item and in the powers it applies (when both are the game's, or both a mod's).
		bool AmountMatters(string power) => Rules.AmountMatters(powerCode(power), powerCode);
		// More of a power that has no amount (Corruption's is on or off) does nothing; none of a bad one does.
		values.RemoveAll(v =>
			v.Sign > 0
			&& Writer.PowerOf(v) is string power
			&& powerCode(power) is ItemCode applied
			&& Rules.OnOrOff(applied)
			&& !AmountMatters(power)
		);
		List<ValueDef> constants = Constants(item, item.Name, powerType, AmountMatters, rejected).ToList();
		List<ItemCode> appliedCode = new List<ItemCode>();
		IEnumerable<string> appliedPowers = item
			.Methods.SelectMany(m => m.Body)
			.Where(x => x.IsCall && Rules.IsApplyPower(x) && x.GenericArgs.Length == 1)
			.Select(x => x.GenericArgs[0])
			.Distinct();
		foreach (string power in appliedPowers)
		{
			ItemCode code = powerCode(power);
			if (code != null && code.Modded == item.Modded)
			{
				appliedCode.Add(code);
				// A power's multiplier is offered where the card uses the power the good way (see Returned).
				string goodTarget = powerType(power) == 1 ? "self" : "enemy";
				bool usedWell = Rules.PowerTarget(item, power) == goodTarget;
				constants.AddRange(
					Constants(code, power, powerType, AmountMatters, rejected).Where(c => usedWell || !IsMultiplier(c))
				);
			}
		}
		constants = MergeSameConstants(constants);
		HashSet<string> readVars = new HashSet<string>(
			reads.Where(r => r.Method.Name != "OnUpgrade").Select(r => r.Var)
		);
		PairDisplayVars(item, readVars, values, constants);
		ApplyDirections(item, appliedCode, constants, directions);
		MergeEnchantPreviews(constants, rejected);
		PairWrittenVars(item, values, constants);
		values.AddRange(constants);

		foreach (
			MultiplierRow row in (multipliers ?? Enumerable.Empty<MultiplierRow>()).Where(r => r.Item == item.Name)
		)
		{
			values.Add(
				new ValueDef
				{
					Key = "m:" + row.Call + "#" + row.Nth,
					Sign = 1,
					Base = 1,
					Step = 0.25m,
					Kind = "multiplier",
					Row = row,
					Feeds = row.Call,
					Why = "multiplier table",
				}
			);
		}

		AddCreation(item, cardType, values, directions);

		bool Counted(string method, string owner) =>
			values.Any(c =>
				c.Kind == "repeat" && c.Sites.Any(s => s.Code == item.Name && s.Method == method && s.Owner == owner)
			);
		// Self HP loss inside a power counts only for buffs on yourself: in a debuff (Poison) the "owner" is the enemy.
		IEnumerable<ItemCode> buffs = appliedCode.Where(p => powerType(p.Name) == 1);
		// A channel whose orb count is already a named value (Cracked Core's Lightning) is left to that value.
		bool OrbCounted(string orb) =>
			values.Any(x => x.Sites.Count == 0 && x.Row == null && x.Key == orb.Replace("Orb", ""));
		foreach (ValueDef hook in Hooks.Find(item, buffs, Skipped, Counted, OrbCounted).ToList())
		{
			Direction row = RowFor(directions, item, hook.Key);
			if (row?.Sign != 0)
			{
				values.Add(WithRow(hook, row));
			}
		}

		values.AddRange(PowerVars(item, appliedCode, values, powerType, directions));
		values.RemoveAll(v => IsPerStack(v, values, appliedCode));
		Kinds.Assign(item, values, powerCode, exceptions);

		foreach (ValueDef v in values.ToList())
		{
			List<(MethodCode Method, int At)> places = Places(item, reads, v).ToList();
			v.Form = Forms.Of(places.Select(p => Forms.Of(p.Method.Body, p.At)));
			// "Choose 2 cards" where the code takes only the first: offered when the patch can use the others too.
			foreach ((MethodCode method, int at) in places)
			{
				int use = Il.Consumer(method.Body, at);
				if (use < 0 || method.Body[use].Type != "CardSelectorPrefs")
				{
					continue;
				}
				(bool firstOnly, PickBlock block) = PickBlock.After(method.Body, use);
				v.FirstPickOnly |= firstOnly;
				if (firstOnly && block == null && values.Remove(v))
				{
					rejected?.Add(v.Key + "\t" + v.Base + "\tonly the first card picked is used");
				}
			}
		}

		// Two-way: a count of cards you pick that are then discarded, Exhausted or put on your draw pile.
		foreach (ValueDef v in values)
		{
			if (v.Sites.Count == 0 && v.Row == null)
			{
				v.TwoWay = reads.Any(r =>
					r.Var == v.Key && r.Method.Name != "OnUpgrade" && GivesUpCards(r.Method.Body, r.End)
				);
			}
			else
			{
				v.TwoWay = v.Sites.Any(s =>
					s.Code == item.Name && ConstAt(item, s) is (MethodCode m, int at) && GivesUpCards(m.Body, at)
				);
			}
		}
		return values;
	}

	/// <summary>Where the item's own code uses the value: its constants, its calls, or the reads of a named value.</summary>
	private static IEnumerable<(MethodCode Method, int At)> Places(ItemCode item, List<Read> reads, ValueDef v)
	{
		if (v.Sites.Count > 0)
		{
			return v
				.Sites.Select(s => s.Code == item.Name ? ConstAt(item, s) : null)
				.Where(p => p != null)
				.Select(p => p.Value);
		}
		if (v.Calls.Count > 0)
		{
			return item
				.Methods.Where(m => v.Calls.Any(c => c.Code == item.Name && c.Method == m.Name && c.Owner == m.Owner))
				.SelectMany(m =>
					Enumerable.Range(0, m.Body.Count).Where(i => Hooks.Matches(m.Body, i, v.Make)).Select(i => (m, i))
				);
		}
		return reads.Where(r => r.Var == v.Key && !Skipped(r.Method) && v.Row == null).Select(r => (r.Method, r.End));
	}

	/// <summary>
	/// A power that gives one thing for each of its amount (Subroutine: 1 energy, Amount times): one more of either is
	/// the same upgrade, so only the amount is sold.
	/// </summary>
	private static bool IsPerStack(ValueDef v, List<ValueDef> values, List<ItemCode> applied)
	{
		if (v.Base != 1 || v.Kind == "threshold" || v.Sites.Count == 0)
		{
			return false;
		}
		ItemCode power = applied.FirstOrDefault(p => v.Sites.All(s => s.Code == p.Name));
		return power != null
			&& values.Any(o => o != v && o.Base == 1 && Writer.PowerOf(o) == power.Name)
			&& power.Methods.Any(m => m.Body.Any(x => x.Calls("get_Amount")))
			&& v.Sites.All(s => ConstAt(power, s) is (MethodCode m, int at) && Hooks.InCountedLoop(m.Body, at));
	}

	/// <summary>
	/// Body Slam's damage is all your Block: it has no base of its own, and +1 on top isn't worth offering. A base for
	/// how many times or how many cards (Barrage's hits) is, and so is one the game's own upgrade gives (Stack).
	/// </summary>
	private static bool IsEmptyBase(ItemCode item, VarInfo v) =>
		v.Name == "CalculationBase"
		&& v.Base == 0
		&& item.Vars.Any(x => x.Name is "CalculatedDamage" or "CalculatedBlock");

	/// <summary>
	/// The item's code works the value out from its other values and writes it over (Flying Kick's ExecutePercent = its
	/// base + a share of your max HP): what's added to it is gone the next time.
	/// </summary>
	private static bool IsTotal(ItemCode item, string var)
	{
		bool FromOthers(List<Instr> body, int set)
		{
			bool readsOther = Enumerable
				.Range(0, set)
				.Any(i => VarName(body, i, "get_BaseValue") is string other && other != var);
			// "+=" takes the old value from the var it has just loaded (Kingly Punch's Damage grows).
			bool addsTo = Enumerable
				.Range(Math.Max(1, set - 12), Math.Min(12, set - 1))
				.Any(i => body[i].Calls("get_BaseValue") && body[i - 1].Op == "dup");
			return readsOther && !addsTo && !AnyVarCall(body, "get_BaseValue", var);
		}
		return item
			.Methods.Where(m => !Skipped(m))
			.Any(m =>
				Enumerable
					.Range(0, m.Body.Count)
					.Any(i => VarCall(m.Body, i, "set_BaseValue", var) && FromOthers(m.Body, i))
			);
	}

	/// <summary>The DynamicVar the instruction at <paramref name="i"/> calls <paramref name="method"/> on, or null.</summary>
	private static string VarName(List<Instr> body, int i, string method) =>
		body[i].Calls(method) ? VarName(body, i) : null;

	/// <summary>The item's named values (its CanonicalVars) that the rules or the directions table give a direction.</summary>
	private static List<ValueDef> NamedValues(
		ItemCode item,
		Func<string, int> powerType,
		IReadOnlyDictionary<string, Direction> directions
	)
	{
		List<ValueDef> values = new List<ValueDef>();
		foreach (VarInfo v in item.Vars)
		{
			Direction row = RowFor(directions, item, v.Name);
			Verdict verdict =
				row != null ? new Verdict(row.Sign, "directions table") : Rules.Decide(item, v, powerType);
			bool pointless = verdict.Why != "upgrade" && IsEmptyBase(item, v) || IsTotal(item, v.Name);
			if (verdict.Sign == 0 || row == null && pointless)
			{
				continue;
			}
			ValueDef value = new ValueDef
			{
				Key = v.Name,
				Sign = verdict.Sign,
				Base = v.Base,
				Step = StepOf(v.Base),
				Why = verdict.Why,
				Feeds = v.Power ?? v.Class,
				// "Every N turns / cards": the game divides by N (Happy Flower: turns % N), so N stops at 1.
				Min = verdict.Why == "every N / threshold" && v.Base > 0 ? 1m : null,
			};
			value = WithRow(value, row);
			if (value.Sign < 0 && value.Min == null && v.Base >= 1 && Rules.StopsAtOne(item, v.Name))
			{
				value.Min = 1;
			}
			values.Add(value);
		}
		return values;
	}

	/// <summary>
	/// The same number with the same meaning in one class (a display and its logic, or one quantity found from two of
	/// its places) is one value.
	/// </summary>
	private static List<ValueDef> MergeSameConstants(List<ValueDef> constants)
	{
		List<ValueDef> merged = constants
			.GroupBy(c => (c.Sites[0].Code, c.Base, c.Feeds, c.Sign, c.Subject))
			.Select(group =>
			{
				ValueDef first = group.First();
				first.Sites = group.SelectMany(c => c.Sites).Distinct().ToList();
				return first;
			})
			.ToList();
		// "Did the loop run all 13 times?" (Whispering Earring) asks about the loop's own limit: they move together.
		foreach (ValueDef asked in merged.Where(c => c.Kind == "threshold").ToList())
		{
			bool SameMethod(Site a) => asked.Sites.All(b => (a.Code, a.Method, a.Owner) == (b.Code, b.Method, b.Owner));
			ValueDef limit = merged.FirstOrDefault(c =>
				c.Kind == "repeat" && c.Base == asked.Base && c.Sites.All(SameMethod)
			);
			if (limit != null)
			{
				limit.Sites.AddRange(asked.Sites);
				merged.Remove(asked);
			}
		}
		return merged;
	}

	/// <summary>
	/// A display-only var (never read) and the constant(s) it shows (c = X, X / 100 or 1 + X / 100) move together.
	/// Its name says which way is better; the others stay out.
	/// </summary>
	private static void PairDisplayVars(
		ItemCode item,
		HashSet<string> readVars,
		List<ValueDef> values,
		List<ValueDef> constants
	)
	{
		IEnumerable<VarInfo> displayOnly = item.Vars.Where(v =>
			!readVars.Contains(v.Name) && v.Base != 0 && values.All(x => x.Key != v.Name)
		);
		foreach (VarInfo v in displayOnly)
		{
			int sign = Rules.NameSign(v.Name);
			foreach (int mode in new[] { 1, 100, -100 })
			{
				decimal want = mode switch
				{
					1 => v.Base,
					100 => v.Base / 100,
					_ => 1 + v.Base / 100,
				};
				// A named value the code reads (DamageMultiplier 1.2) that this one shows (DamageBonusPercent 20): it follows.
				ValueDef shown = mode != 1 ? values.FirstOrDefault(x => x.Base == want && x.PairedVar == null) : null;
				if (shown != null)
				{
					shown.PairedVar = v.Name;
					shown.PairMode = mode;
					shown.Step = 0.01m;
					break;
				}
				// Constants that feed an effect pair alone; otherwise only a distinctive number, written at most 3 times.
				// A percent's multiplier found by its hook isn't alone: every place with that number moves (All For You's 1.25s).
				List<Site> sites = constants
					.Where(c =>
						c.Base == want
						&& !IsMultiplier(c)
						&& (c.Sites[0].Code == item.Name || (mode == 1 && c.Subject != null))
					)
					.SelectMany(c => c.Sites)
					.ToList();
				// A power's counter the card shows (Cacophony's "every {Cards} cards"): the counter's direction, and its start.
				ValueDef shownCounter = null;
				if (mode == 1)
				{
					shownCounter = constants.FirstOrDefault(c =>
						c.Base == want && c.Subject != null && c.Sites[0].Code != item.Name
					);
				}
				if (shownCounter != null)
				{
					sign = shownCounter.Sign;
				}
				if (sites.Count == 0 && !IsCommonNumber(want))
				{
					sites = AllConstants(item).Where(c => c.Value == want).Select(c => c.Site).ToList();
					sites = sites.Count <= 3 ? sites : new List<Site>();
				}
				if (sign == 0 || sites.Count == 0)
				{
					continue;
				}
				constants.RemoveAll(c => c.Sites.Any(sites.Contains));
				constants.Add(
					new ValueDef
					{
						Key = v.Name,
						Sign = sign,
						Base = want,
						Step = mode == 1 ? StepOf(v.Base) : 0.01m,
						PairedVar = v.Name,
						PairMode = mode,
						Sites = sites,
						Feeds = shownCounter?.Feeds ?? v.Name,
						Kind = shownCounter?.Kind ?? "generic",
						PowerVar = shownCounter?.PowerVar,
						Subject = shownCounter?.Subject,
						ShownVars = shownCounter?.ShownVars ?? new List<string>(),
						Min = shownCounter?.Min,
						Why = "shown by " + v.Name,
					}
				);
				break;
			}
		}
	}

	/// <summary>Numbers too common to tell apart by value alone: -1, 0, 1 and 2.</summary>
	private static bool IsCommonNumber(decimal value) => value is -1m or 0m or 1m or 2m;

	/// <summary>Hard-coded numbers the directions table brings in (the rules can't tell what they feed), turns around or turns off.</summary>
	private static void ApplyDirections(
		ItemCode item,
		List<ItemCode> appliedCode,
		List<ValueDef> constants,
		IReadOnlyDictionary<string, Direction> directions
	)
	{
		if (directions == null)
		{
			return;
		}
		var all = AllConstants(item).Concat(appliedCode.SelectMany(AllConstants));
		foreach ((Site site, decimal number, string key, _, _) in all)
		{
			Direction row = RowFor(directions, item, key);
			if (row == null)
			{
				continue;
			}
			ValueDef found = constants.FirstOrDefault(c => c.Sites.Contains(site));
			if (row.Sign == 0)
			{
				constants.Remove(found);
				continue;
			}
			ValueDef d =
				found
				?? new ValueDef
				{
					Key = key,
					Base = number,
					Step = StepOf(number),
					Sites = { site },
					Feeds = "amount",
				};
			d.Sign = row.Sign;
			d.Why = "directions table";
			if (row.Shows != null)
			{
				d.PairedVar = row.Shows;
				d.PairMode = 1;
			}
			row.Apply(d);
			if (found == null)
			{
				constants.Add(d);
			}
		}
	}

	/// <summary>
	/// The item's one creation call, as a value. Made in a loop the engine already counts (Fight Through's 2 Wounds):
	/// that count is how many are made instead, and for a status it goes down.
	/// </summary>
	private static void AddCreation(
		ItemCode item,
		Func<string, int> cardType,
		List<ValueDef> values,
		IReadOnlyDictionary<string, Direction> directions
	)
	{
		ValueDef made = Creation(item, cardType);
		if (made == null)
		{
			return;
		}
		Site call = made.Calls[0];
		// Made in a loop over one of the item's named values (Funerary Mask's Souls): that value is how many. In a loop
		// until something is full (Delicate Frond's potion slots) one more each time changes nothing.
		MethodCode method = item.Methods.First(m => m.Name == call.Method && m.Owner == call.Owner);
		int at = method.Body.FindIndex(IsCreation);
		if (Hooks.InLoop(method.Body, at) && !ConstantLoop(item, values, call))
		{
			ValueDef count = values.FirstOrDefault(v =>
				v.Sites.Count == 0
				&& Rules.Reads(item).Any(r => r.Var == v.Key && r.Method == method && LoopBound(method.Body, r.End, at))
			);
			if (count != null && made.Make == "status" && RowFor(directions, item, count.Key) == null)
			{
				count.Sign = -1;
				count.Kind = "drawback";
				count.Feeds = "statuses";
				count.Why = "statuses made in a loop";
			}
			if (count != null || made.Feeds == "potions")
			{
				return;
			}
		}
		ValueDef loop = values.FirstOrDefault(c =>
			c.Kind == "repeat"
			&& c.Sites.Any(s => s.Code == item.Name && s.Method == call.Method && s.Owner == call.Owner)
		);
		if (loop == null)
		{
			Direction row = RowFor(directions, item, made.Key);
			if (row?.Sign != 0)
			{
				values.Add(WithRow(made, row));
			}
		}
		else if (made.Make == "status" && RowFor(directions, item, loop.Key) == null)
		{
			loop.Sign = -1;
			loop.Kind = "drawback";
			loop.Feeds = "statuses";
			loop.Why = "constant (statuses made in a loop)";
		}
	}

	/// <summary>The loop around the creation call counts to a hard-coded number that is already a value.</summary>
	private static bool ConstantLoop(ItemCode item, List<ValueDef> values, Site call) =>
		values.Any(c =>
			c.Kind == "repeat"
			&& c.Sites.Any(s => s.Code == item.Name && s.Method == call.Method && s.Owner == call.Owner)
		);

	/// <summary>The value read at <paramref name="at"/> is compared to go back over the instruction at <paramref name="over"/>.</summary>
	private static bool LoopBound(List<Instr> body, int at, int over) =>
		at > over && body.Skip(at + 1).Take(6).Any(y => y.Target is int back && back <= over);

	/// <summary>The game's CardType numbers for a status and a curse.</summary>
	private const int StatusCard = 4,
		CurseCard = 5;

	private static bool IsCreation(Instr x) =>
		x.Calls("AddGeneratedCardToCombat", "CardPileCmd")
		|| (x.Calls("TryToProcure", "PotionCmd") && x.ParamTypes.Length == 3);

	/// <summary>
	/// "Make more" (or, for a status, "make none"): the item's code creates one card or potion through exactly one call,
	/// and what it adds is a copy, a single random card or potion, or a set card. Choices (a pick screen before the
	/// call) and cards made in a loop over a count are left out. <paramref name="cardType"/>: a card class's CardType
	/// number (0 if unknown), to tell statuses and curses.
	/// </summary>
	private static ValueDef Creation(ItemCode item, Func<string, int> cardType)
	{
		var calls = item
			.Methods.Where(m => !Skipped(m))
			.SelectMany(m => m.Body.Select((x, i) => (m, x, i)))
			.Where(t => IsCreation(t.x))
			.ToList();
		if (calls.Count != 1)
		{
			return null;
		}
		(MethodCode method, Instr call, int at) = calls[0];
		List<Instr> body = method.Body;
		bool potion = call.Type == "PotionCmd";
		string make = null;
		string free = "";
		(string Class, string Method)? filter = null;
		bool picked = false;
		// Walk back from the call to what made the card or potion.
		for (int i = at - 1; i >= Math.Max(0, at - 120) && make == null; i--)
		{
			Instr x = body[i];
			if (!x.IsCall || x.Method == null)
			{
				continue;
			}
			if (
				x.Type == "CardSelectCmd"
				|| x.Method is "GetEnumerator" or "get_Current" or "MoveNext"
				|| IsCreation(x)
			)
			{
				return null;
			}
			if (potion)
			{
				if (x.Type == "PotionFactory")
				{
					make = x.Method switch
					{
						"CreateRandomPotionInCombat" => "potion",
						"CreateRandomPotionOutOfCombat" => "potion:out",
						_ => null,
					};
				}
				continue;
			}
			if (x.Method is "SetToFreeThisTurn" or "SetToFreeThisCombat")
			{
				free = x.Method == "SetToFreeThisTurn" ? ":turn" : ":combat";
			}
			else if (x.Method is "CreateClone" or "CreateCloneForPlayer" or "CreateDupe")
			{
				make = "copy";
			}
			else if (x.Method is "First" or "FirstOrDefault" && x.GenericArgs.FirstOrDefault() == "CardModel")
			{
				picked = true;
			}
			else if (picked && x.Type == "CardFactory")
			{
				make = "random" + free;
				// The filter the candidates went through: Where(cards, new Func(lambda)) before the pick.
				int where = Il.FindBack(
					body,
					i,
					30,
					y => y.Calls("Where") && y.GenericArgs.FirstOrDefault() == "CardModel"
				);
				Instr lambda = where < 0 ? null : Il.Before(body, where, 12).LastOrDefault(y => y.Op == "ldftn");
				filter = lambda == null ? null : (lambda.Type, lambda.Method);
			}
			else if (x.Method == "CreateCard")
			{
				// A set card: CreateCard<Burn>(), or CreateCard(ModelDb.Card<Soul>()).
				Instr modelDbCard = Il.Before(body, i, 10).LastOrDefault(y => y.Calls("Card", "ModelDb"));
				string card = x.GenericArgs.FirstOrDefault() ?? modelDbCard?.GenericArgs.FirstOrDefault();
				int type = card == null || cardType == null ? 0 : cardType(card);
				if (type == 0)
				{
					return null;
				}
				make = type is StatusCard or CurseCard ? "status" : "copy";
			}
		}
		if (make == null)
		{
			return null;
		}
		bool status = make == "status";
		string why = "creates one (" + make + (filter != null ? ", filter " + filter.Value.Method : "") + ")";
		return new ValueDef
		{
			Key = "g:" + item.Name + "." + method.Owner,
			Sign = status ? -1 : 1,
			Base = 1,
			Step = 1,
			Kind = status ? "drawback" : "generation",
			Make = make,
			Calls = { new Site(item.Name, method.Name, method.Owner, 0) },
			Line = true,
			FilterClass = filter?.Class,
			FilterMethod = filter?.Method,
			Feeds =
				potion ? "potions"
				: status ? "statuses"
				: "cardsMade",
			Why = why,
		};
	}

	/// <summary>The PileType the game numbers the draw pile with.</summary>
	private const decimal DrawPile = 1;

	/// <summary>
	/// The value pushed at <paramref name="at"/> is how many cards you pick (a CardSelectorPrefs count, then a
	/// CardSelectCmd), and the cards picked are then discarded, Exhausted or put on your draw pile.
	/// </summary>
	public static bool GivesUpCards(List<Instr> body, int at)
	{
		int use = Il.Consumer(body, at);
		if (use < 0 || body[use].Type != "CardSelectorPrefs")
		{
			return false;
		}
		int select = Il.Find(body, use + 1, 40, x => x.IsCall && x.Type == "CardSelectCmd");
		if (select < 0)
		{
			return false;
		}
		bool IsMove(Instr x) =>
			x.IsCall && x.Type is "CardCmd" or "CardPileCmd" && x.Method is not ("Draw" or "Preview");
		int move = Il.Find(body, select + 1, 160, IsMove);
		if (move < 0)
		{
			return false;
		}
		Instr moved = body[move];
		if (moved.Type == "CardCmd" && moved.Method is "Discard" or "Exhaust")
		{
			return true;
		}
		if (!moved.Calls("Add", "CardPileCmd"))
		{
			return false;
		}
		(int start, int end) = Il.ArgSpan(body, move, 1);
		return start >= 0 && Il.ConstValue(body, end) == DrawPile;
	}

	/// <summary>Where a constant's site is: its method and the instruction that ends it.</summary>
	private static (MethodCode, int)? ConstAt(ItemCode item, Site s) =>
		AllConstants(item).Where(c => c.Site == s).Select(c => ((MethodCode, int)?)(c.Method, c.At)).FirstOrDefault();

	/// <summary>
	/// Every constant in the item's play code: its site, value and value key, and its method and the instruction that
	/// ends it.
	/// </summary>
	public static IEnumerable<(Site Site, decimal Value, string Key, MethodCode Method, int At)> AllConstants(
		ItemCode item
	)
	{
		foreach (MethodCode m in item.Methods.Where(m => !Skipped(m)))
		{
			int index = 0;
			for (int i = 0; i < m.Body.Count; i++)
			{
				if (Il.IsConstEnd(m.Body, i) && Il.ConstValue(m.Body, i) is decimal value)
				{
					int at = index++;
					yield return (new Site(item.Name, m.Name, m.Owner, at), value, ConstKey(item.Name, m, at), m, i);
				}
			}
		}
	}

	/// <summary>A constant's value key: "c:Owner.Method[/body]:index".</summary>
	public static string ConstKey(string owner, MethodCode m, int at)
	{
		string body = m.Name == m.Owner || m.Name == "MoveNext" ? "" : "/" + m.Name;
		return "c:" + owner + "." + m.Owner + body + ":" + at;
	}

	/// <summary>
	/// One unit's step. A whole number moves by a twentieth of its size, at least 1: by 1 below 40, by 5 for Fortune
	/// Forge's 100 Gold (so each unit, which costs at least the first one, is worth buying). A fraction moves by 0.1 or 0.01.
	/// </summary>
	public static decimal StepOf(decimal v)
	{
		if (v == Math.Truncate(v))
		{
			return Math.Max(1m, Math.Floor(Math.Abs(v) / 20));
		}
		return v * 10 == Math.Truncate(v * 10) ? 0.1m : 0.01m;
	}

	/// <summary>
	/// Hard-coded numbers in an item's (or power's) code that feed something the player sees, each made the whole
	/// quantity it belongs to (see Quantities.cs). One that can't be offered is left out, and why goes into
	/// <paramref name="rejected"/>.
	/// </summary>
	public static IEnumerable<ValueDef> Constants(
		ItemCode item,
		string owner,
		Func<string, int> powerType,
		Func<string, bool> amountMatters,
		List<string> rejected = null
	)
	{
		bool power = item.Name.EndsWith("Power", StringComparison.Ordinal);
		foreach ((ValueDef v, MethodCode m, int at) in ConstantsAt(item, owner, powerType, amountMatters).ToList())
		{
			string why = Quantify(item, owner, v, m, at);
			if (why != null)
			{
				rejected?.Add(v.Key + "\t" + v.Base + "\t" + why);
				continue;
			}
			if (power)
			{
				v.ShownVars = ShownVars(item, v.Base);
			}
			yield return v;
		}
	}

	private static IEnumerable<(ValueDef, MethodCode, int)> ConstantsAt(
		ItemCode item,
		string owner,
		Func<string, int> powerType,
		Func<string, bool> amountMatters
	)
	{
		var candidates = AllConstants(item).Where(c => c.Value != 0 && Math.Abs(c.Value) <= 99);
		foreach ((Site site, decimal value, _, MethodCode m, int i) in candidates)
		{
			(int sign, string feeds, string kind) =
				Returned(item, m, i, value, powerType)
				?? CostChange(m, i)
				?? Meaning(item, m.Body, i, value, powerType, amountMatters);
			string why = "constant (" + feeds + ")";
			string counter = sign == 0 ? Counter(item, m.Body, i, value) : null;
			if (counter != null)
			{
				// Every N: the game divides or counts down by it (Orbit's energySpent / 4), so N stops at 1.
				(sign, feeds, kind, why) = (-1, "threshold", "threshold", "constant (counter)");
			}
			if (sign == 0)
			{
				continue;
			}
			ValueDef v = new ValueDef
			{
				Key = ConstKey(owner, m, site.Index),
				Sign = sign,
				Base = value,
				// A multiplier moves by tenths, a whole one too (×2 → ×2.1).
				Step = Multipliers.ContainsValue(feeds) ? Math.Min(0.1m, StepOf(value)) : StepOf(value),
				Kind = kind,
				Sites = { site with { Code = owner } },
				Feeds = feeds,
				Why = why,
				PowerVar = counter == "" ? null : counter,
				Min = counter != null ? 1m : null,
			};
			yield return (v, m, i);
		}
	}

	/// <summary>The hooks that return what an amount is multiplied by, and what their number feeds.</summary>
	private static readonly Dictionary<string, string> Multipliers = new Dictionary<string, string>
	{
		["ModifyDamageMultiplicative"] = "damageMultiplier",
		["ModifyBlockMultiplicative"] = "blockMultiplier",
		["ModifyHealingMultiplicative"] = "healingMultiplier",
		["ModifyPowerAmountGivenMultiplicative"] = "powerMultiplier",
	};

	/// <summary>A number the player reads as "times": what a multiplier hook returns.</summary>
	public static bool IsMultiplier(ValueDef v) => Multipliers.ContainsValue(v.Feeds);

	/// <summary>
	/// A number a multiplier hook returns as it is (Pen Nib's 2, Overflow's 2): damage, Block, healing or power amounts
	/// times it. More is better, except for damage enemies deal. In a power, further from ×1 is better: a buff on you
	/// or a debuff on an enemy gets stronger. Null when it isn't one, or whose damage it is can't be told.
	/// </summary>
	private static (int, string, string)? Returned(
		ItemCode item,
		MethodCode m,
		int at,
		decimal value,
		Func<string, int> powerType
	)
	{
		int next = at + 1;
		if (
			value <= 0
			|| value == 1
			|| next >= m.Body.Count
			|| m.Body[next].Op != "ret"
			|| !Multipliers.TryGetValue(Rules.Hook(m.Owner), out string feeds)
		)
		{
			return null;
		}
		if (item.Name.EndsWith("Power", StringComparison.Ordinal))
		{
			return powerType(item.Name) == 0 ? null : (value > 1 ? 1 : -1, feeds, "generic");
		}
		if (feeds != "damageMultiplier")
		{
			return (1, feeds, "generic");
		}
		if (
			Rules.IsDamageTaken(
				item,
				new Read
				{
					Method = m,
					Start = Il.ConstStart(m.Body, at),
					End = at,
				}
			)
		)
		{
			return (-1, feeds, "generic");
		}
		// Damage you deal: the hook looks at who dealt it, or with which card.
		bool dealt = m.Body.Any(x =>
			x.Op.StartsWith("ldarg", StringComparison.Ordinal) && x.Str is "dealer" or "cardSource"
		);
		return dealt ? (1, feeds, "generic") : null;
	}

	/// <summary>
	/// What a relic adds to your cards' costs (Spiked Gauntlets' "cost 1 more", Overflow's "+1", passed to a helper as
	/// its "increase"): lower is better, priced as energy every turn. Null when it isn't one.
	/// </summary>
	private static (int, string, string)? CostChange(MethodCode m, int at)
	{
		int use = Il.Consumer(m.Body, at);
		if (use < 0 || !Rules.Hook(m.Owner).StartsWith("TryModifyEnergyCostInCombat", StringComparison.Ordinal))
		{
			return null;
		}
		Instr x = m.Body[use];
		int arg = x.IsCall ? ArgHolding(m.Body, use, at) : -1;
		bool added =
			x.Calls("op_Addition", "Decimal")
			&& Il.ArgSpan(m.Body, use, 0) is var cost
			&& Il.Slice(m.Body, cost.Start, cost.End).Any(y => y.Str == "originalCost");
		bool increase = arg >= 0 && arg < x.ParamNames.Length && x.ParamNames[arg] == "increase";
		return added || increase ? (-1, "costMore", "persistentEnergy") : null;
	}

	/// <summary>A constant that means nothing the player sees.</summary>
	private static readonly (int, string, string) Nothing = (0, "", "");

	/// <summary>
	/// What the constant ending at <paramref name="at"/> does: (sign, what it feeds, price kind), sign 0 if nothing
	/// the player sees.
	/// </summary>
	private static (int, string, string) Meaning(
		ItemCode item,
		List<Instr> body,
		int at,
		decimal value,
		Func<string, int> powerType,
		Func<string, bool> amountMatters
	)
	{
		int use = Il.Consumer(body, at);
		if (use < 0)
		{
			return Nothing;
		}
		Instr x = body[use];
		// A loop bound around an effect: how many times it repeats (Tesla Coil's "twice").
		if (Il.CompareOps.Contains(x.Op) && x.Target is int back && back <= use && value >= 2)
		{
			List<Instr> repeated = body.Skip(back).Take(use - back).ToList();
			return !repeated.Any(IsEffect) ? Nothing
				: repeated.Any(y => y.Calls("AutoPlay", "CardCmd")) ? (1, "plays", "repeat")
				: (1, "repeat", "repeat");
		}
		// A count compared against a threshold (Juggling's "third Attack"): fewer is better.
		bool decimalCompare = x.IsCall && x.Type == "Decimal" && Il.CompareMethods.Contains(x.Method);
		if ((Il.CompareOps.Contains(x.Op) || decimalCompare) && value >= 2 && value == Math.Truncate(value))
		{
			int pops = x.IsCall ? 2 : x.Pops;
			bool againstCount = Enumerable
				.Range(0, pops)
				.Select(k => Il.OperandSpan(body, use, k, pops))
				.Where(other => other.Start >= 0 && !(other.Start <= at && at <= other.End))
				.Any(other => Il.Slice(body, other.Start, other.End).Any(IsCount));
			return againstCount ? (-1, "threshold", "threshold") : Nothing;
		}
		if (!x.IsCall || x.Method == null)
		{
			return Nothing;
		}
		// A share of an amount, multiplied in before an effect (Beacon of Hope's "half that much Block").
		bool beforeEffect = body.Skip(use).Any(y => y.IsCall && y.Method is "GainBlock" or "Damage" or "Heal");
		if (x.Calls("op_Multiply", "Decimal") && value > 0 && value < 1 && beforeEffect)
		{
			return (1, "share", "multiplier");
		}
		int arg = ArgHolding(body, use, at);
		string param = arg >= 0 && arg < x.ParamNames.Length ? x.ParamNames[arg] : null;
		if (x.Type == "CardEnergyCost" && x.Method.StartsWith("Set", StringComparison.Ordinal) && param == "cost")
		{
			// Enlightenment's "reduce the cost of ALL cards to 1": lower is better.
			return (-1, "targetCost", "cost");
		}
		bool choiceScreen = body.Skip(use).Take(60).Any(y => y.Calls("FromChooseACardScreen", "CardSelectCmd"));
		if (x.Type == "CardFactory" && param == "count" && choiceScreen)
		{
			// Discovery's "choose 1 of 3": more cards to choose from.
			return (1, "options", "selection");
		}
		if (param == null || !Feeds.TryGetValue(param, out string feeds) || !IsCommand(x))
		{
			return Nothing;
		}
		if (Rules.IsApplyPower(x) && x.GenericArgs.Length == 1)
		{
			string power = x.GenericArgs[0];
			int type = powerType(power);
			string target = Rules.ApplyTarget(body, use);
			if (target == "enemy" && Rules.AimsAtAlly(item))
			{
				target = "self";
			}
			if (type == 0 || target == "?" || !amountMatters(power))
			{
				return Nothing;
			}
			// More of a buff on yourself, or of a debuff on the enemy, is better.
			bool better = (type == 1) == (target == "self");
			return (better ? 1 : -1, power, "power");
		}
		if (x.Method.StartsWith("Lose", StringComparison.Ordinal))
		{
			return (-1, x.Method.Substring(4).ToLowerInvariant(), "drawback");
		}
		if (x.Calls("Damage", "CreatureCmd"))
		{
			(int start, int end) = Il.ArgSpan(body, use, 1);
			bool self = Il.Slice(body, start, end).Any(y => y.Calls("get_Owner"));
			return self ? (-1, "self damage", "drawback") : (1, "damage", "damage");
		}
		if (x.Type == "CardSelectorPrefs")
		{
			int next = Il.Find(body, use + 1, 39, y => y.IsCall && y.Type == "CardSelectCmd");
			bool discard = next >= 0 && body[next].Method.Contains("Discard");
			return discard ? (-1, "discard", "drawback") : (1, "choose", "selection");
		}
		string kind = x.Method switch
		{
			"Draw" => "draw",
			"GainBlock" => "block",
			"Attack" => "damage",
			"WithHitCount" => "repeat",
			"GainEnergy" => "energy",
			"AutoPlayFromDrawPile" => "repeat",
			_ => "generic",
		};
		string what =
			kind == "generic" ? x.Method
			: x.Method == "AutoPlayFromDrawPile" ? "plays"
			: kind;
		return (1, what, kind);
	}

	/// <summary>Which argument of the call at <paramref name="use"/> the constant ending at <paramref name="at"/> is part of, or -1.</summary>
	private static int ArgHolding(List<Instr> body, int use, int at)
	{
		int constStart = Il.ConstStart(body, at);
		for (int arg = 0; arg < body[use].ParamTypes.Length; arg++)
		{
			(int start, int end) = Il.ArgSpan(body, use, arg);
			if (start >= 0 && start <= constStart && at <= end)
			{
				return arg;
			}
		}
		return -1;
	}

	/// <summary>An effect command: a ...Cmd (PowerCmd&lt;T&gt; included), an attack, or a card choice's settings.</summary>
	private static bool IsCommand(Instr x) =>
		x.Type != null
		&& (
			x.Type.EndsWith("Cmd", StringComparison.Ordinal)
			|| x.Type.Contains("PowerCmd")
			|| x.Type == "AttackCommand"
			|| x.Type == "CardSelectorPrefs"
		);

	/// <summary>
	/// A counter's size: the divisor of a running total (Orbit's "every 4 energy"), or the number a countdown starts
	/// from or resets to, in a field (Automation's cardsLeft) or a DynamicVar (Panache's CardsLeft) that's lowered by
	/// one elsewhere. Lower is sooner. Only in powers (the cards' "every N" effects). Returns "Power.Var" for a
	/// DynamicVar countdown (its start comes from that var), "" for the others, null if it isn't one.
	/// </summary>
	private static string Counter(ItemCode item, List<Instr> body, int at, decimal value)
	{
		if (value < 2 || value != Math.Truncate(value) || !item.Name.EndsWith("Power", StringComparison.Ordinal))
		{
			return null;
		}
		int use = Il.Consumer(body, at);
		if (use < 0)
		{
			return null;
		}
		Instr x = body[use];
		if (Il.IsDivide(x))
		{
			(int start, int end) = Il.OperandSpan(body, use, 1, 2);
			if (start >= 0 && start <= Il.ConstStart(body, at) && at <= end)
			{
				return "";
			}
		}
		if (x.Op == "stfld" && item.Methods.Any(m => FieldDecremented(m.Body, x.Str)))
		{
			return "";
		}
		if (x.Calls("set_BaseValue") && VarName(body, use) is string name)
		{
			if (item.Methods.Any(m => VarDecremented(m.Body, name)))
			{
				return item.Vars.Any(v => v.Name == name) ? item.Name + "." + name : "";
			}
		}
		return null;
	}

	/// <summary>A field lowered by one: ldfld F, 1, sub, stfld F.</summary>
	private static bool FieldDecremented(List<Instr> body, string field)
	{
		for (int k = 2; k < body.Count; k++)
		{
			bool store = body[k].Op == "stfld" && body[k].Str == field;
			if (store && Il.IsSubtract(body[k - 1]) && Il.ConstValue(body, k - 2) == 1)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>A DynamicVar lowered by one: its BaseValue set right after an op_Decrement.</summary>
	private static bool VarDecremented(List<Instr> body, string var)
	{
		for (int k = 1; k < body.Count; k++)
		{
			if (body[k - 1].Calls("op_Decrement") && VarCall(body, k, "set_BaseValue", var))
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>The instruction at <paramref name="i"/> calls <paramref name="method"/> on the DynamicVar <paramref name="var"/>.</summary>
	private static bool VarCall(List<Instr> body, int i, string method, string var) =>
		body[i].Calls(method) && VarName(body, i) == var;

	/// <summary>Somewhere in the body, a call to <paramref name="method"/> on the DynamicVar <paramref name="var"/>.</summary>
	private static bool AnyVarCall(List<Instr> body, string method, string var) =>
		Enumerable.Range(0, body.Count).Any(i => VarCall(body, i, method, var));

	/// <summary>The DynamicVar a get/set on a var works on: DynamicVars["Name"] or DynamicVars.Name.</summary>
	private static string VarName(List<Instr> body, int call)
	{
		(int start, int end) = Il.OperandSpan(body, call, 0, body[call].ParamTypes.Length + 1);
		List<Instr> receiver = Il.Slice(body, start, end).ToList();
		Instr get = receiver.LastOrDefault(y => y.IsCall && y.Type == "DynamicVarSet");
		if (get == null)
		{
			return null;
		}
		if (get.Method == "get_Item")
		{
			return receiver.LastOrDefault(y => y.Op == "ldstr")?.Str;
		}
		return get.Method.StartsWith("get_", StringComparison.Ordinal) ? get.Method.Substring(4) : null;
	}

	/// <summary>
	/// A power's own fraction var that changes what it does (Colossus's 50% damage taken), read in one of its Modify
	/// hooks and never written: a value on the item that applies it, set on the power when the item applies it.
	/// Countdown vars come with their reset constants instead (<see cref="Counter"/>).
	/// </summary>
	private static IEnumerable<ValueDef> PowerVars(
		ItemCode item,
		List<ItemCode> applied,
		List<ValueDef> values,
		Func<string, int> powerType,
		IReadOnlyDictionary<string, Direction> directions
	)
	{
		// Only a buff on yourself: a debuff's vars (Weak's ×0.75) are the enemy's, shared by everything that applies it.
		foreach (ItemCode power in applied.Where(p => powerType(p.Name) == 1))
		{
			foreach (VarInfo v in power.Vars.Where(v => v.Base > 0 && v.Base < 1 && v.Power == null))
			{
				bool read = power.Methods.Any(m =>
					m.Owner.StartsWith("Modify", StringComparison.Ordinal)
					&& AnyVarCall(m.Body, "get_BaseValue", v.Name)
				);
				bool written = power.Methods.Any(m => AnyVarCall(m.Body, "set_BaseValue", v.Name));
				int sign = Rules.Decide(power, v, powerType).Sign;
				if (sign == 0)
				{
					// A fraction named "…Decrease" (Colossus's ×0.5 damage taken) is stronger lower.
					sign = v.Name.Contains("Decrease") ? -1 : 0;
				}
				string powerVar = power.Name + "." + v.Name;
				string key = "pv:" + powerVar;
				bool turnedOff = RowFor(directions, item, key)?.Sign == 0;
				if (!read || written || sign == 0 || turnedOff || values.Any(x => x.PowerVar == powerVar))
				{
					continue;
				}
				yield return new ValueDef
				{
					Key = key,
					Sign = sign,
					Base = v.Base,
					Step = StepOf(v.Base),
					Kind = "multiplier",
					PowerVar = powerVar,
					Line = true,
					Feeds = v.Name,
					Why = "power var (" + power.Name + ")",
				};
			}
		}
	}

	private static readonly string[] CountWords =
	{
		"Count",
		"Played",
		"Times",
		"Turn",
		"Number",
		"Seen",
		"Sum",
		"Total",
		"Counter",
	};

	/// <summary>Pushes a count: Count / Sum / a turn number, or a field or property named like one.</summary>
	private static bool IsCount(Instr x)
	{
		string name = x.Method ?? (x.Op is "ldfld" or "ldsfld" ? x.Str : null);
		return name != null && CountWords.Any(w => name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
	}

	private static bool IsEffect(Instr x) =>
		x.IsCall && x.Type != null && (x.Type.EndsWith("Cmd", StringComparison.Ordinal) || x.Type == "AttackCommand");
}
