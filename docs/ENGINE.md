# Tinker engine

How Tinker decides what can be upgraded, what it costs, and how the change shows. Every rule here applies the
same way to the game's own cards, relics and enchantments and to any mod's: there is no code that names a mod.

> Status: rewrite on the `rewrite` branch; builds, tests pass, not yet played in game.
> Size: 2,644 lines of C# plus data under `src/` and `content/` (before: 13,523; budget was 2,400).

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
3. **X hits**: when X (the energy spent on an X-cost card) is the hit count of an attack, the card gets a
   `xhits` value: +N hits on top of X.
4. **Display-only values paired with their constant**: a named value the code never reads (it's only shown in
   the text), paired with a constant `c` in the code where `c = X`, `c = X / 100` or `c = 1 + X / 100`. The two
   move together, so the code changes and the text follows through the named value.
5. **Multipliers the game doesn't have** ("equal to the damage dealt"): rows in
   `content/multipliers.jsonc`, each naming the item, the game call, and the argument to multiply. One shared
   mechanism applies every row.

Left out on purpose: values used only when a relic is picked up (an upgrade bought later would do nothing),
values whose direction is still unclear after tracing their target, values that only feed visuals, and new
mechanics the item doesn't have (no "permanent upgrades" for Apotheosis, no Block growth for Barricade...).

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
