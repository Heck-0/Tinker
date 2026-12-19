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
	/// <summary>How much one unit moves the value (1, or 0.1 / 0.01 for fractions).</summary>
	public decimal Step = 1m;
	public string Kind = "generic";
	/// <summary>For a constant: every place in the code it's written (the same number with the same meaning moves together).</summary>
	public List<Site> Sites = new List<Site>();
	/// <summary>A display-only var that moves with this constant, and how (1: X, 100: X / 100, -100: 1 + X / 100).</summary>
	public string PairedVar;
	public int PairMode;
	/// <summary>For a multiplier row: the class whose code makes the call, the call ("CreatureCmd.GainBlock"), its argument, and which such call (1st, 2nd...).</summary>
	public MultiplierRow Row;
	/// <summary>What the number feeds, for labels: a power class, "draw", "block"...</summary>
	public string Feeds = "";
	public string Why = "";
	/// <summary>Limits from the directions table: the value never goes below Min or above Max.</summary>
	public decimal? Min, Max;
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
	public string FilterClass, FilterMethod;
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
		decimal? floor = Min ?? (Base > 0 ? (Kind == "threshold" ? 1m : 0m) : null);
		decimal? room = Sign * direction > 0 ? (Max is decimal max ? (max - now) / Step : null) : floor is decimal f ? (now - f) / Step : null;
		return room is decimal r ? Math.Max(0, (int)Math.Floor(r + 0.0001m)) : int.MaxValue;
	}
}

/// <summary>
/// A directions.jsonc row. A number is just the direction (+1, -1, or 0 for never). An object can also give limits
/// (min, max), the value with no effect for prices (neutral), the Tinker word that labels it (label: also shown as a
/// line under the description when the text has no placeholder for it), the named value that shows a hard-coded
/// number (shows), and whether to run the method that holds the number again after a purchase (refresh). A row
/// whose key is a constant's ("Item.c:...") brings in, turns around or turns off a hard-coded number.
/// </summary>
public sealed record Direction(int Sign, decimal? Min = null, decimal? Max = null, decimal? Neutral = null, string Label = null, string Shows = null, bool Refresh = false)
{
	public static Dictionary<string, Direction> Table(string jsonc)
	{
		JsonObject root = JsonNode.Parse(jsonc ?? "{}", null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject ?? new JsonObject();
		return root.ToDictionary(p => p.Key, p => p.Value is JsonObject o
			? new Direction((int)o["sign"], (decimal?)o["min"], (decimal?)o["max"], (decimal?)o["neutral"], (string)o["label"], (string)o["shows"], (bool?)o["refresh"] ?? false)
			: new Direction((int)p.Value));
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

/// <summary>A multiplier the game doesn't have (multipliers.jsonc): multiply argument Arg of the Nth Call in class In's code, for Item; Phrase is the text it rewrites.</summary>
public sealed record MultiplierRow(string Item, string In, string Call, string Arg, int Nth, string Phrase);

/// <summary>A constant's place: the class that holds it (the item or a power), the method body, and its index among that body's constants.</summary>
public readonly record struct Site(string Code, string Method, string Owner, int Index);

/// <summary>Finds an item's values: named values, hard-coded constants, and display-only vars paired with a constant.</summary>
public static class Values
{
	/// <summary>Effect calls whose argument, by parameter name, is a number the player sees. Value: what it feeds.</summary>
	private static readonly Dictionary<string, string> Feeds = new Dictionary<string, string>
	{
		["amount"] = "amount", ["count"] = "count", ["damagePerHit"] = "damage", ["hitCount"] = "hits",
		["selectCount"] = "choose", ["maxCount"] = "choose", ["minCount"] = "choose"
	};

	/// <summary>Methods that are never play logic: constructors, the value list, the game's own upgrade, visuals.</summary>
	private static bool Skipped(MethodCode m) => m.Owner is ".ctor" or ".cctor" or "OnUpgrade" or "get_CanonicalVars" or "get_ExtraHoverTips"
		|| m.Owner.Contains("Vfx") || m.Owner.Contains("Anim") || m.Owner.Contains("Sfx") || m.Owner.StartsWith("get_Portrait", StringComparison.Ordinal);

	public static List<ValueDef> Discover(ItemCode item, Func<string, int> powerType, Func<string, ItemCode> powerCode, IReadOnlyDictionary<string, string> exceptions = null, IEnumerable<MultiplierRow> multipliers = null, IReadOnlyDictionary<string, Direction> directions = null,
		Func<string, int> cardType = null)
	{
		List<ValueDef> values = new List<ValueDef>();
		List<Read> reads = Rules.Reads(item).ToList();
		HashSet<string> readVars = new HashSet<string>(reads.Where(r => r.Method.Name != "OnUpgrade").Select(r => r.Var));
		foreach (VarInfo v in item.Vars)
		{
			Verdict verdict = Rules.Decide(item, v, powerType);
			Direction row = null;
			if (directions != null && directions.TryGetValue(item.Name + "." + v.Name, out row))
			{
				verdict = new Verdict(row.Sign, "directions table");
			}
			if (verdict.Sign != 0)
			{
				ValueDef value = new ValueDef { Key = v.Name, Sign = verdict.Sign, Base = v.Base, Step = StepOf(v.Base), Why = verdict.Why, Feeds = v.Power ?? v.Class };
				values.Add(row == null ? value : row.Apply(value));
			}
		}
		bool AmountMatters(string power) => Rules.AmountMatters(powerCode(power));
		List<ValueDef> constants = Constants(item, item.Name, powerType, AmountMatters).ToList();
		List<ItemCode> appliedCode = new List<ItemCode>();
		foreach (string power in item.Methods.SelectMany(m => m.Body).Where(x => x.IsCall && Rules.IsApplyPower(x) && x.GenericArgs.Length == 1).Select(x => x.GenericArgs[0]).Distinct())
		{
			ItemCode code = powerCode(power);
			if (code != null && code.Modded == item.Modded)
			{
				appliedCode.Add(code);
				constants.AddRange(Constants(code, power, powerType, AmountMatters));
			}
		}
		// The same number with the same meaning in one class (a display and its logic) is one value.
		constants = constants.GroupBy(c => (c.Sites[0].Code, c.Base, c.Feeds, c.Sign)).Select(g =>
		{
			ValueDef first = g.First();
			first.Sites = g.SelectMany(c => c.Sites).ToList();
			return first;
		}).ToList();
		// A display-only var (never read) and the constant(s) it shows (c = X, X / 100 or 1 + X / 100) move together.
		// Its name says which way is better; the others stay out.
		foreach (VarInfo v in item.Vars.Where(v => !readVars.Contains(v.Name) && v.Base != 0 && values.All(x => x.Key != v.Name)))
		{
			int sign = Rules.NameSign(v.Name);
			foreach (int mode in new[] { 1, 100, -100 })
			{
				decimal want = mode == 1 ? v.Base : mode == 100 ? v.Base / 100 : 1 + v.Base / 100;
				// A named value the code reads (DamageMultiplier 1.2) that this one shows (DamageBonusPercent 20): it follows.
				if (mode != 1 && values.FirstOrDefault(x => x.Base == want && x.PairedVar == null) is ValueDef shown)
				{
					shown.PairedVar = v.Name;
					shown.PairMode = mode;
					shown.Step = 0.01m;
					break;
				}
				// Constants that feed an effect pair alone; otherwise only a distinctive number, written at most 3 times.
				List<Site> sites = constants.Where(c => c.Base == want && (c.Sites[0].Code == item.Name || mode == 1 && c.Why == "constant (counter)")).SelectMany(c => c.Sites).ToList();
				// A power's counter the card shows (Cacophony's "every {Cards} cards"): the counter's direction, and its start.
				ValueDef shownCounter = mode == 1 ? constants.FirstOrDefault(c => c.Base == want && c.Why == "constant (counter)" && c.Sites[0].Code != item.Name) : null;
				if (shownCounter != null)
				{
					sign = shownCounter.Sign;
				}
				if (sites.Count == 0 && want is not (-1m or 0m or 1m or 2m))
				{
					sites = AllConstants(item).Where(c => c.Value == want).Select(c => c.Site).ToList();
					sites = sites.Count <= 3 ? sites : new List<Site>();
				}
				if (sign != 0 && sites.Count > 0)
				{
					constants.RemoveAll(c => c.Sites.Any(sites.Contains));
					constants.Add(new ValueDef { Key = v.Name, Sign = sign, Base = want, Step = mode == 1 ? StepOf(v.Base) : 0.01m, PairedVar = v.Name, PairMode = mode,
						Sites = sites, Feeds = shownCounter?.Feeds ?? v.Name, Kind = shownCounter?.Kind ?? "generic", PowerVar = shownCounter?.PowerVar, Why = "shown by " + v.Name });
					break;
				}
			}
		}
		// Hard-coded numbers the directions table brings in (the rules can't tell what they feed), turns around or turns off.
		foreach ((Site site, decimal number, string key) in directions == null ? Enumerable.Empty<(Site, decimal, string)>() : AllConstants(item).Concat(appliedCode.SelectMany(AllConstants)))
		{
			if (!directions.TryGetValue(item.Name + "." + key, out Direction row))
			{
				continue;
			}
			ValueDef found = constants.FirstOrDefault(c => c.Sites.Contains(site));
			if (row.Sign == 0)
			{
				constants.Remove(found);
				continue;
			}
			ValueDef d = found ?? new ValueDef { Key = key, Base = number, Step = StepOf(number), Sites = { site }, Feeds = "amount" };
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
		values.AddRange(constants);
		foreach (MultiplierRow row in (multipliers ?? Enumerable.Empty<MultiplierRow>()).Where(r => r.Item == item.Name))
		{
			values.Add(new ValueDef { Key = "m:" + row.Call + "#" + row.Nth, Sign = 1, Base = 1, Step = 0.25m, Kind = "multiplier", Row = row, Feeds = row.Call, Why = "multiplier table" });
		}
		if (Creation(item, cardType) is ValueDef made)
		{
			// Made in a loop the engine already counts (Fight Through's 2 Wounds): that count is how many are made, and
			// for a status it goes down.
			ValueDef loop = values.FirstOrDefault(c => c.Kind == "repeat" && c.Sites.Any(s => s.Code == item.Name && s.Method == made.Calls[0].Method && s.Owner == made.Calls[0].Owner));
			Direction row = null;
			if (loop != null)
			{
				if (made.Make == "status" && !(directions?.ContainsKey(item.Name + "." + loop.Key) ?? false))
				{
					loop.Sign = -1;
					loop.Kind = "drawback";
					loop.Feeds = "statuses";
					loop.Why = "constant (statuses made in a loop)";
				}
			}
			else if (directions?.TryGetValue(item.Name + "." + made.Key, out row) != true || row.Sign != 0)
			{
				values.Add(row == null ? made : row.Apply(made));
			}
		}
		bool Counted(string method, string owner) => values.Any(c => c.Kind == "repeat" && c.Sites.Any(s => s.Code == item.Name && s.Method == method && s.Owner == owner));
		// Self HP loss inside a power counts only for buffs on yourself: in a debuff (Poison) the "owner" is the enemy.
		IEnumerable<ItemCode> buffs = appliedCode.Where(p => powerType(p.Name) == 1);
		// A channel whose orb count is already a named value (Cracked Core's Lightning) is left to that value.
		bool OrbCounted(string orb) => values.Any(x => x.Sites.Count == 0 && x.Row == null && x.Key == orb.Replace("Orb", ""));
		foreach (ValueDef hook in Hooks.Find(item, buffs, Skipped, Counted, OrbCounted).ToList())
		{
			Direction row = null;
			if (directions?.TryGetValue(item.Name + "." + hook.Key, out row) != true || row.Sign != 0)
			{
				values.Add(row == null ? hook : row.Apply(hook));
			}
		}
		values.AddRange(PowerVars(item, appliedCode, values, powerType, directions));
		Kinds.Assign(item, values, powerCode, exceptions);
		// Two-way: a count of cards you pick that are then discarded, Exhausted or put on your draw pile.
		foreach (ValueDef v in values)
		{
			v.TwoWay = v.Sites.Count == 0 && v.Row == null
				? reads.Any(r => r.Var == v.Key && r.Method.Name != "OnUpgrade" && GivesUpCards(r.Method.Body, r.End))
				: v.Sites.Any(s => s.Code == item.Name && ConstAt(item, s) is (MethodCode m, int at) && GivesUpCards(m.Body, at));
		}
		return values;
	}

	/// <summary>The game's CardType numbers for a status and a curse.</summary>
	private const int StatusCard = 4, CurseCard = 5;

	private static bool IsCreation(Instr x) => x.IsCall && (x.Type == "CardPileCmd" && x.Method == "AddGeneratedCardToCombat"
		|| x.Type == "PotionCmd" && x.Method == "TryToProcure" && x.ParamTypes.Length == 3);

	/// <summary>
	/// "Make more" (or, for a status, "make none"): the item's code creates one card or potion through exactly one call,
	/// and what it adds is a copy, a single random card or potion, or a set card. Choices (a pick screen before the
	/// call) and cards made in a loop over a count are left out. <paramref name="cardType"/>: a card class's CardType
	/// number (0 if unknown), to tell statuses and curses.
	/// </summary>
	private static ValueDef Creation(ItemCode item, Func<string, int> cardType)
	{
		var calls = item.Methods.Where(m => !Skipped(m)).SelectMany(m => m.Body.Select((x, i) => (m, x, i))).Where(t => IsCreation(t.x)).ToList();
		if (calls.Count != 1)
		{
			return null;
		}
		(MethodCode method, Instr call, int at) = calls[0];
		bool potion = call.Type == "PotionCmd";
		string make = null, free = "";
		(string Class, string Method)? filter = null;
		bool picked = false;
		for (int i = at - 1; i >= Math.Max(0, at - 120) && make == null; i--)
		{
			Instr x = method.Body[i];
			if (!x.IsCall || x.Method == null)
			{
				continue;
			}
			if (x.Type == "CardSelectCmd" || x.Method is "GetEnumerator" or "get_Current" or "MoveNext" || IsCreation(x))
			{
				return null;
			}
			if (potion)
			{
				make = x.Type == "PotionFactory" ? x.Method switch { "CreateRandomPotionInCombat" => "potion", "CreateRandomPotionOutOfCombat" => "potion:out", _ => null } : null;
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
				int where = Enumerable.Range(Math.Max(0, i - 30), Math.Min(30, i)).Reverse().FirstOrDefault(k => method.Body[k].IsCall && method.Body[k].Method == "Where" && method.Body[k].GenericArgs.FirstOrDefault() == "CardModel", -1);
				Instr lambda = where < 0 ? null : method.Body.Skip(Math.Max(0, where - 12)).Take(Math.Min(12, where)).LastOrDefault(y => y.Op == "ldftn");
				filter = lambda == null ? null : (lambda.Type, lambda.Method);
			}
			else if (x.Method == "CreateCard")
			{
				// A set card: CreateCard<Burn>(), or CreateCard(ModelDb.Card<Soul>()).
				string card = x.GenericArgs.FirstOrDefault() ?? method.Body.Take(i).Reverse().Take(10).FirstOrDefault(y => y.IsCall && y.Method == "Card" && y.Type == "ModelDb")?.GenericArgs.FirstOrDefault();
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
		return new ValueDef { Key = "g:" + item.Name + "." + method.Owner, Sign = status ? -1 : 1, Base = 1, Step = 1, Kind = status ? "drawback" : "generation",
			Make = make, Calls = { new Site(item.Name, method.Name, method.Owner, 0) }, Line = true, FilterClass = filter?.Class, FilterMethod = filter?.Method,
			Feeds = potion ? "potions" : status ? "statuses" : "cardsMade", Why = "creates one (" + make + (filter != null ? ", filter " + filter.Value.Method : "") + ")" };
	}

	/// <summary>The PileType the game numbers the draw pile with.</summary>
	private const decimal DrawPile = 1;

	/// <summary>
	/// The value pushed at <paramref name="at"/> is how many cards you pick (a CardSelectorPrefs count, then a
	/// CardSelectCmd), and the cards picked are then discarded, Exhausted or put on your draw pile.
	/// </summary>
	public static bool GivesUpCards(List<Instr> b, int at)
	{
		int use = Il.Consumer(b, at);
		if (use < 0 || b[use].Type != "CardSelectorPrefs")
		{
			return false;
		}
		int Next(int from, int span, Func<Instr, bool> match) => Enumerable.Range(from, Math.Max(0, Math.Min(b.Count, from + span) - from)).FirstOrDefault(k => match(b[k]), -1);
		int select = Next(use + 1, 40, x => x.IsCall && x.Type == "CardSelectCmd");
		int move = select < 0 ? -1 : Next(select + 1, 160, x => x.IsCall && x.Type is "CardCmd" or "CardPileCmd" && x.Method is not ("Draw" or "Preview"));
		if (move < 0)
		{
			return false;
		}
		Instr m = b[move];
		if (m.Type == "CardCmd" && m.Method is "Discard" or "Exhaust")
		{
			return true;
		}
		(int start, int end) pile = m.Type == "CardPileCmd" && m.Method == "Add" ? Il.ArgSpan(b, move, 1) : (-1, -1);
		return pile.start >= 0 && Il.ConstValue(b, pile.end) == DrawPile;
	}

	/// <summary>Where a constant's site is: its method and the instruction that ends it.</summary>
	private static (MethodCode, int)? ConstAt(ItemCode item, Site s)
	{
		MethodCode m = item.Methods.FirstOrDefault(x => x.Name == s.Method && x.Owner == s.Owner);
		for (int i = 0, n = 0; m != null && i < m.Body.Count; i++)
		{
			if (Il.ConstValue(m.Body, i) != null && !(i + 1 < m.Body.Count && Il.ConstValue(m.Body, i + 1) != null && Il.ConstStart(m.Body, i + 1) <= i) && n++ == s.Index)
			{
				return (m, i);
			}
		}
		return null;
	}

	/// <summary>Every constant in the item's play code, with its site and its value key.</summary>
	public static IEnumerable<(Site Site, decimal Value, string Key)> AllConstants(ItemCode item)
	{
		foreach (MethodCode m in item.Methods.Where(m => !Skipped(m)))
		{
			int index = 0;
			for (int i = 0; i < m.Body.Count; i++)
			{
				if (Il.ConstValue(m.Body, i) is decimal d && !(i + 1 < m.Body.Count && Il.ConstValue(m.Body, i + 1) != null && Il.ConstStart(m.Body, i + 1) <= i))
				{
					int at = index++;
					yield return (new Site(item.Name, m.Name, m.Owner, at), d, ConstKey(item.Name, m, at));
				}
			}
		}
	}

	/// <summary>A constant's value key: "c:Owner.Method[/body]:index".</summary>
	public static string ConstKey(string owner, MethodCode m, int at) => "c:" + owner + "." + m.Owner + (m.Name == m.Owner || m.Name == "MoveNext" ? "" : "/" + m.Name) + ":" + at;

	public static decimal StepOf(decimal v) => v == Math.Truncate(v) ? 1m : v * 10 == Math.Truncate(v * 10) ? 0.1m : 0.01m;

	/// <summary>
	/// Hard-coded numbers in an item's (or power's) code that feed something the player sees. A counter's size (a
	/// divisor, or a countdown's start) also takes the other copies of that number in the class: the display and the
	/// start (Orbit's 4s, Automation's 10s), when there are few and the number is distinctive.
	/// </summary>
	public static IEnumerable<ValueDef> Constants(ItemCode item, string owner, Func<string, int> powerType, Func<string, bool> amountMatters)
	{
		List<ValueDef> found = ConstantsAt(item, owner, powerType, amountMatters).ToList();
		foreach (ValueDef c in found.Where(c => c.Why == "constant (counter)"))
		{
			List<Site> same = AllConstants(item).Where(k => k.Value == c.Base).Select(k => new Site(owner, k.Site.Method, k.Site.Owner, k.Site.Index)).ToList();
			if (same.Count <= 3 && c.Base is not (-1m or 0m or 1m or 2m))
			{
				c.Sites = same;
			}
		}
		return found;
	}

	private static IEnumerable<ValueDef> ConstantsAt(ItemCode item, string owner, Func<string, int> powerType, Func<string, bool> amountMatters)
	{
		foreach (MethodCode m in item.Methods.Where(m => !Skipped(m)))
		{
			List<Instr> b = m.Body;
			int index = 0;
			for (int i = 0; i < b.Count; i++)
			{
				decimal? value = Il.ConstValue(b, i);
				if (value == null || (i + 1 < b.Count && Il.ConstValue(b, i + 1) != null && Il.ConstStart(b, i + 1) <= i))
				{
					continue;
				}
				int at = index++;
				if (value.Value == 0 || Math.Abs(value.Value) > 99)
				{
					continue;
				}
				(int sign, string feeds, string kind) = Meaning(item, b, i, value.Value, powerType, amountMatters);
				string why = "constant (" + feeds + ")";
				string counter = sign == 0 ? Counter(item, b, i, value.Value) : null;
				if (counter != null)
				{
					(sign, feeds, kind, why) = (-1, "threshold", "threshold", "constant (counter)");
				}
				if (sign != 0)
				{
					yield return new ValueDef { Key = ConstKey(owner, m, at), Sign = sign, Base = value.Value, Step = StepOf(value.Value),
						Kind = kind, Sites = { new Site(owner, m.Name, m.Owner, at) }, Feeds = feeds, Why = why, PowerVar = counter == "" ? null : counter };
				}
			}
		}
	}

	/// <summary>What the constant ending at <paramref name="at"/> does: (sign, what it feeds, price kind), sign 0 if nothing the player sees.</summary>
	private static (int, string, string) Meaning(ItemCode item, List<Instr> b, int at, decimal value, Func<string, int> powerType, Func<string, bool> amountMatters)
	{
		int use = Il.Consumer(b, at);
		if (use < 0)
		{
			return (0, "", "");
		}
		Instr x = b[use];
		// A loop bound around an effect: how many times it repeats (Tesla Coil's "twice").
		if (Il.CompareOps.Contains(x.Op) && x.Target is int back && back <= use && value >= 2)
		{
			return b.Skip(back).Take(use - back).Any(IsEffect) ? (1, "repeat", "repeat") : (0, "", "");
		}
		// A count compared against a threshold (Juggling's "third Attack"): fewer is better.
		if ((Il.CompareOps.Contains(x.Op) || (x.IsCall && x.Type == "Decimal" && Il.CompareMethods.Contains(x.Method))) && value >= 2 && value == Math.Truncate(value))
		{
			int pops = x.IsCall ? 2 : x.Pops;
			bool counted = Enumerable.Range(0, pops).Select(k => Il.OperandSpan(b, use, k, pops)).Where(s => s.Start >= 0 && !(s.Start <= at && at <= s.End))
				.Any(s => Enumerable.Range(s.Start, s.End - s.Start + 1).Any(k => IsCount(b[k])));
			return counted ? (-1, "threshold", "threshold") : (0, "", "");
		}
		if (!x.IsCall || x.Method == null)
		{
			return (0, "", "");
		}
		// A share of an amount, multiplied in before an effect (Beacon of Hope's "half that much Block").
		if (x.Type == "Decimal" && x.Method == "op_Multiply" && value > 0 && value < 1 && b.Skip(use).Any(y => y.IsCall && y.Method is "GainBlock" or "Damage" or "Heal"))
		{
			return (1, "share", "multiplier");
		}
		int arg = Enumerable.Range(0, x.ParamTypes.Length).FirstOrDefault(a => Il.ArgSpan(b, use, a) is var s && s.Start <= Il.ConstStart(b, at) && at <= s.End && s.Start >= 0, -1);
		if (arg >= 0 && arg < x.ParamNames.Length && x.Type == "CardEnergyCost" && x.Method.StartsWith("Set", StringComparison.Ordinal) && x.ParamNames[arg] == "cost")
		{
			// Enlightenment's "reduce the cost of ALL cards to 1": lower is better.
			return (-1, "targetCost", "cost");
		}
		if (arg >= 0 && arg < x.ParamNames.Length && x.Type == "CardFactory" && x.ParamNames[arg] == "count"
			&& b.Skip(use).Take(60).Any(y => y.IsCall && y.Type == "CardSelectCmd" && y.Method == "FromChooseACardScreen"))
		{
			// Discovery's "choose 1 of 3": more cards to choose from.
			return (1, "options", "selection");
		}
		if (arg < 0 || arg >= x.ParamNames.Length || !Feeds.TryGetValue(x.ParamNames[arg], out string feeds))
		{
			return (0, "", "");
		}
		bool isCmd = x.Type != null && (x.Type.EndsWith("Cmd", StringComparison.Ordinal) || x.Type.Contains("PowerCmd") || x.Type == "AttackCommand" || x.Type == "CardSelectorPrefs");
		if (!isCmd)
		{
			return (0, "", "");
		}
		if (Rules.IsApplyPower(x) && x.GenericArgs.Length == 1)
		{
			int type = powerType(x.GenericArgs[0]);
			string target = Rules.ApplyTarget(b, use);
			return (type == 0 || target == "?" || !amountMatters(x.GenericArgs[0])) ? (0, "", "") : ((type == 1) == (target == "self") ? 1 : -1, x.GenericArgs[0], "power");
		}
		if (x.Method.StartsWith("Lose", StringComparison.Ordinal))
		{
			return (-1, x.Method.Substring(4).ToLowerInvariant(), "drawback");
		}
		if (x.Type == "CreatureCmd" && x.Method == "Damage")
		{
			(int s, int e) target = Il.ArgSpan(b, use, 1);
			bool self = target.s >= 0 && Enumerable.Range(target.s, target.e - target.s + 1).Any(k => b[k].IsCall && b[k].Method == "get_Owner");
			return self ? (-1, "self damage", "drawback") : (1, "damage", "damage");
		}
		if (x.Type == "CardSelectorPrefs")
		{
			int next = Enumerable.Range(use + 1, Math.Max(0, Math.Min(b.Count, use + 40) - use - 1)).FirstOrDefault(k => b[k].IsCall && b[k].Type == "CardSelectCmd", -1);
			bool discard = next >= 0 && b[next].Method.Contains("Discard");
			return discard ? (-1, "discard", "drawback") : (1, "choose", "selection");
		}
		string kindOf = x.Method switch
		{
			"Draw" => "draw", "GainBlock" => "block", "Attack" => "damage", "WithHitCount" => "repeat", "GainEnergy" => "energy",
			"AutoPlayFromDrawPile" => "repeat", _ => "generic"
		};
		return (1, kindOf == "generic" ? x.Method : kindOf, kindOf);
	}

	/// <summary>
	/// A counter's size: the divisor of a running total (Orbit's "every 4 energy"), or the number a countdown starts
	/// from or resets to, in a field (Automation's cardsLeft) or a DynamicVar (Panache's CardsLeft) that's lowered by
	/// one elsewhere. Lower is sooner. Only in powers (the cards' "every N" effects). Returns "Power.Var" for a DynamicVar countdown (its start comes from that var),
	/// "" for the others, null if it isn't one.
	/// </summary>
	private static string Counter(ItemCode item, List<Instr> b, int at, decimal value)
	{
		if (value < 2 || value != Math.Truncate(value) || !item.Name.EndsWith("Power", StringComparison.Ordinal))
		{
			return null;
		}
		int use = Il.Consumer(b, at);
		if (use < 0)
		{
			return null;
		}
		Instr x = b[use];
		if (Il.IsDivide(x) && Il.OperandSpan(b, use, 1, 2) is var d && d.Start >= 0 && d.Start <= Il.ConstStart(b, at) && at <= d.End)
		{
			return "";
		}
		if (x.Op == "stfld" && item.Methods.Any(m => Decremented(m.Body, k => m.Body[k].Op == "stfld" && m.Body[k].Str == x.Str)))
		{
			return "";
		}
		if (x.IsCall && x.Method == "set_BaseValue" && VarName(b, use) is string name
			&& item.Methods.Any(m => Enumerable.Range(0, m.Body.Count).Any(k => m.Body[k].IsCall && m.Body[k].Method == "op_Decrement" && k + 1 < m.Body.Count && m.Body[k + 1].IsCall && m.Body[k + 1].Method == "set_BaseValue" && VarName(m.Body, k + 1) == name)))
		{
			return item.Vars.Any(v => v.Name == name) ? item.Name + "." + name : "";
		}
		return null;
	}

	/// <summary>A field lowered by one: ldfld F, 1, sub, stfld F.</summary>
	private static bool Decremented(List<Instr> b, Func<int, bool> isStore) => Enumerable.Range(2, Math.Max(0, b.Count - 2))
		.Any(k => isStore(k) && Il.IsSubtract(b[k - 1]) && Il.ConstValue(b, k - 2) == 1);

	/// <summary>The DynamicVar a get/set on a var works on: DynamicVars["Name"] or DynamicVars.Name.</summary>
	private static string VarName(List<Instr> b, int call)
	{
		(int s, int e) = Il.OperandSpan(b, call, 0, b[call].ParamTypes.Length + 1);
		if (s < 0)
		{
			return null;
		}
		Instr get = Enumerable.Range(s, e - s + 1).Select(k => b[k]).LastOrDefault(y => y.IsCall && y.Type == "DynamicVarSet");
		if (get == null)
		{
			return null;
		}
		return get.Method == "get_Item" ? Enumerable.Range(s, e - s + 1).Select(k => b[k]).LastOrDefault(y => y.Op == "ldstr")?.Str : get.Method.StartsWith("get_", StringComparison.Ordinal) ? get.Method.Substring(4) : null;
	}

	/// <summary>
	/// A power's own fraction var that changes what it does (Colossus's 50% damage taken), read in one of its Modify
	/// hooks and never written: a value on the item that applies it, set on the power when the item applies it.
	/// Countdown vars come with their reset constants instead (<see cref="Counter"/>).
	/// </summary>
	private static IEnumerable<ValueDef> PowerVars(ItemCode item, List<ItemCode> applied, List<ValueDef> values, Func<string, int> powerType, IReadOnlyDictionary<string, Direction> directions)
	{
		// Only a buff on yourself: a debuff's vars (Weak's ×0.75) are the enemy's, shared by everything that applies it.
		foreach (ItemCode power in applied.Where(p => powerType(p.Name) == 1))
		{
			foreach (VarInfo v in power.Vars.Where(v => v.Base > 0 && v.Base < 1 && v.Power == null))
			{
				bool read = power.Methods.Any(m => m.Owner.StartsWith("Modify", StringComparison.Ordinal) && Enumerable.Range(0, m.Body.Count).Any(k => m.Body[k].IsCall && m.Body[k].Method == "get_BaseValue" && VarName(m.Body, k) == v.Name));
				bool written = power.Methods.Any(m => Enumerable.Range(0, m.Body.Count).Any(k => m.Body[k].IsCall && m.Body[k].Method == "set_BaseValue" && VarName(m.Body, k) == v.Name));
				// A fraction named "…Decrease" (Colossus's ×0.5 damage taken) is stronger lower.
				int sign = Rules.Decide(power, v, powerType).Sign is int d && d != 0 ? d : v.Name.Contains("Decrease") ? -1 : 0;
				string key = "pv:" + power.Name + "." + v.Name;
				if (!read || written || sign == 0 || values.Any(x => x.PowerVar == power.Name + "." + v.Name) || directions?.TryGetValue(item.Name + "." + key, out Direction off) == true && off.Sign == 0)
				{
					continue;
				}
				yield return new ValueDef { Key = key, Sign = sign, Base = v.Base, Step = StepOf(v.Base), Kind = "multiplier", PowerVar = power.Name + "." + v.Name,
					Line = true, Feeds = v.Name, Why = "power var (" + power.Name + ")" };
			}
		}
	}

	private static readonly string[] CountWords = { "Count", "Played", "Times", "Turn", "Number", "Seen", "Sum", "Total", "Counter" };

	/// <summary>Pushes a count: Count / Sum / a turn number, or a field or property named like one.</summary>
	private static bool IsCount(Instr x) => (x.Method ?? (x.Op is "ldfld" or "ldsfld" ? x.Str : null)) is string n && CountWords.Any(w => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

	private static bool IsEffect(Instr x) => x.IsCall && x.Type != null && (x.Type.EndsWith("Cmd", StringComparison.Ordinal) || x.Type == "AttackCommand");
}
