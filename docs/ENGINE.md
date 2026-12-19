# Tinker engine

How Tinker decides what can be upgraded, what it costs, and how the change shows. Every rule here applies the
same way to the game's own cards, relics and enchantments and to any mod's: there is no code that names a mod.

> Status: rewrite on the `rewrite` branch; builds, tests pass, not yet played in game.
> Size: 5,929 lines of C# plus data under `src/` and `content/`, formatted by CSharpier (before: 13,523; budget was 2,400).

## Items

An **item** is a card, a relic, or an enchantment on a card. Each item has **values**; a value is one number
the Workshop can move up or down by whole **units**. Everything bought is saved as one BaseLib saved string per
item: `name:units,name:units`. Entries the engine no longer recognizes are dropped on load.

## Where values come from

1. **Named values**: the item's own `DynamicVar`s. Their direction (is higher better?) comes from reading the
   item's compiled code: where the value flows (damage, Block, a power applied to you or to an enemy, a cost,
   a threshold, a loop bound...).
2. **Hard-coded numbers**: number constants in the item's code, or in the code of a power it applies, that feed
   something the player sees (an amount, a count of cards, choices, turns, a threshold). Each becomes a value
   named `const:<method>:<index>`, and the constant is patched to read the upgraded number.
3. **Display-only values paired with their constant**: a named value the code never reads (it's only shown in
   the text), paired with a constant `c` in the code where `c = X`, `c = X / 100` or `c = 1 + X / 100`. The two
   move together, so the code changes and the text follows through the named value.
4. **Multipliers the game doesn't have** ("equal to the damage dealt"): rows in
   `content/multipliers.jsonc`, each naming the item, the game call, and the argument to multiply. One shared
   mechanism applies every row.
5. **Energy cost**: every card whose cost isn't X or 0 (on the unupgraded card) gets a `cost` value; each unit
   lowers the cost by 1, down to 0. It isn't read from the code: the card's own cost is set. The game's own
   upgrade takes the discount off and puts it back after, no more than the new cost.

Where the code can't say, `content/directions.jsonc` decides. A row `"Item.value": +1 / -1 / 0` fixes a named
value's direction (0: never offered). A row can also be an object that adds limits (`min`, `max`), the value with
no effect for pricing (`neutral`), a label (and a line under the description when the text writes the number
itself), the named value that shows a hard-coded number (`shows`), and `refresh`, which runs the method holding the
number again after a purchase. A key `"Item.c:Owner.Method:n"` names a hard-coded number, which brings it in even
when the rules can't tell what it feeds. Examples: Paper Phrog's +25% (up to +100%), Bowler Hat's ×1.25 gold (up to
×3), and Genetic Algorithm's base Block, which feeds the Block it rebuilds when played.

**Two-way values**: how many cards you pick when the picked cards are then discarded, Exhausted or put on your draw
pile (Acrobatics, Brand, Glimmer, Headbutt, Purity...). Fewer is cheaper to play, but more feeds discard, Exhaust and
draw-pile synergies, so these can be bought either way: in the popup, ← goes past 1 unit to the other way. They're
found from the code (a `CardSelectorPrefs` count, then `CardSelectCmd`, then `CardCmd.Discard` / `Exhaust` or
`CardPileCmd.Add` to the draw pile), not listed. Units are saved signed; going back toward the unbought number costs
the minimum (no refund), and past it is priced from there.

**Hidden power amounts**: a card that puts a power on you with an amount it doesn't show ("your next Skill is free",
"Retain your hand this turn") can have that amount raised. A power's amount counts when the power reads it (`Amount`,
`AmountOnTurnStart`) or counts it down (`PowerCmd.Decrement`: uses or turns left). A plain named value passed as a power's
amount takes its direction from the power's type and target (reversed when the code negates it first). A power that
counts down at the start or end of a turn is priced as a **duration**.

**Creation values**: an item whose code makes one card or potion through one call (CardPileCmd.AddGeneratedCardToCombat,
PotionCmd.TryToProcure) gets a "make more" value: the call is pointed at Tinker's version, which makes one more per unit.
What "more" means comes from how the code builds the first one: a copy (`CreateClone`) makes more copies; a single
random pick (`CardFactory`, then `First`) makes more random cards from the same pool that pass the card's own filter
(the function it hands to `Where`, such as Blot Out the Sky's "has the Shoot tag"; none means the whole pool), upgraded
and free like the first; a random potion makes more random potions. A set status or curse (`CreateCard<Burn>`) goes the other
way: lowering it to 0 means it isn't added. Left out: a pick screen before the call (Discovery, Quasar), cards made in a
loop over a count the card already has, and anything else. A status made inside a counted loop (Fight Through's 2
Wounds) has that loop count go down instead.

**Call values** (`src/Engine/Hooks.cs`): other effects that are a game call rather than a number. Each is found by the
call and what's around it, and the patch either reroutes the call through `Create` or adjusts a number it takes:

- *Own cost change*: `CardEnergyCost.Add…` on the card's own cost (Kingly Kick, Midnight, Stomp…). A discount gets
  bigger (×2, ×3); a surcharge (Modded) shrinks to 0. Scaling the call keeps "count so far" catch-ups consistent.
- *Auto-play*: `CardCmd.AutoPlay` (Bombardment, Knife Trap, Eidolon…) plays the card once more per unit. A card picked
  at random from a pile through a filter (Uproar) picks another card the same way instead.
- *Channel*, *evoke*, *passive*: `OrbCmd.Channel<T>` (outside a counted loop, and unless the orb count is already a
  value), `OrbCmd.EvokeNext` that leaves the orb in place (Dualcast's "twice"), `OrbCmd.Passive`: once more per unit.
- *Self HP loss* from a non-value amount in the item or a buff it applies (Crimson Mantle, Inferno, Regret): ×1 → ×0.
- *Upgrade picks* (Armaments): another pick per unit. *Random Exhaust* (Cinder): down to none.
  *Discard tied to draw* (Prepared): the discard count goes down on its own.

Also from the code: a card's set cost for others (Enlightenment's "to 1") goes down; a choose-a-card screen's option
count (Discovery's 3) goes up; a share multiplied into an effect (Beacon of Hope's half) goes up; a power's counter
(a divisor, or a countdown's start and reset: Orbit's 4, Automation's 10, Panache's 5) goes down, with the power's
counter var set when the card applies it; a buff's fraction var read by its Modify hooks (Colossus's 50%) is set the
same way. Power constructors of nested classes (a power's `Data`) are read so a counter's start is found.

**Limits**: no value goes below 0 (a threshold, below 1), on top of any limits from the directions table. The popup dims an arrow that can't go further, so a lit ← on the first unit
means the value can be bought the other way.

Left out on purpose: values used only when a relic is picked up (an upgrade bought later would do nothing),
values whose direction is still unclear after tracing their target, values that only feed visuals, extra hits
on X-cost attacks, and new mechanics the item doesn't have (no "permanent upgrades" for Apotheosis, no Block growth for Barricade...).

## How the change shows

The number is edited inside the item's own description:

- **Digits** are swapped in every language when the original number appears once in the text (or once next to
  the word for what it feeds).
- **Phrases** ("the top card", "equal to", "double", "the third") are rewritten through patterns in
  `content/text.<lang>.jsonc`, for English and Chinese only.
- Anything else gets a generated line under the description ("Cards chosen +2"), labeled with the game's own
  translated words where possible.

## Prices

    total for a value = gold per upgrade × e^(weight × ratio^curve + strain)
    ratio  = units × hits / max(|base value|, floor)
    strain = what the item's other upgraded values would cost alone, summed, × strainFactor
    a purchase costs total after − total before (at least 1 gold)

`weight`, `curve` and `floor` come from the value's **kind** in `content/balance.jsonc`. The kind is worked out
automatically: a power amount or relic hook takes its **trigger tier** (how often it pays out, from the hook
that reads it); otherwise the value's type and name decide. A small exceptions table holds only values whose
automatic kind prices them more than 2× off the old engine, found by measuring.

## Buying

There is no Dial. The game's card inspect screen (from the deck view) and relic inspect screen get a **Tinker**
button, which opens one popup: − / + per value with its price, the enchantments that fit, and Buy. Every purchase, in or out of combat, solo or co-op, is one synced game action (the networked console command
`tinker-buy`). In co-op the host's settings and balance are used by everyone.

## Known limits

- "Double" effects that live inside a separate power (Shadow Step, Shadowmeld, Debilitate) aren't a call
  argument, so the multiplier table can't express them; they aren't upgradable.
- A power's hard-coded numbers follow the card that applied it; a relic can't pass its upgrades to a power.
- The popup shows each value's now → after numbers; the card picture behind it updates after buying, not before.
- Text: of the game's 84 hard-coded card numbers, 56 (English) and 42 (Chinese) are edited in the sentence;
  the rest get a line under the description.
