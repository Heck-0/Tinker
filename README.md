# Tinker

A Slay the Spire 2 mod for upgrading cards and relics with gold. It grew out of Card Upgrader 0.9.2 and Relic
Upgrader 0.5.1 (Workshop mods), rebuilt from decompiled source as one mod, `tinker`. Formerly
*Upgrader Combined* (`upgradercombined`).

This is a personal local build. Much of the code under `src/Card` and `src/Relic`, and the files under
`content/`, come from the original mods' authors; don't redistribute it without their permission.

## How it plays

Every run starts with **Tinkerer's Dial**. Click it any time, in or out of combat, to open the **Workshop**:

- pick a card from your deck or one of your relics;
- the top selector picks the upgrade (Damage, Block, Healing…), the bottom one its size (+1, +3…);
- the price is shown under it, green if you can afford it, red if not. Nothing in the Workshop is random.

Bigger upgrades, and upgrades on cards or relics that are already upgraded, cost more (no ceiling). Each
purchase pays the difference in the value's total price, so buying +4 at once costs the same as +1 four times.
The panel
on the right sells the game's **enchantments** for cards (all 22: Instinct, Glam, Sharp…), each at its own
price from `content/balance.jsonc` (80-400 gold), one per card like in the game; a bought enchantment's amount can then be upgraded like any other value. In co-op every purchase is sent to the
other players. Design: [docs/TINKER_DESIGN.md](docs/TINKER_DESIGN.md).

## Build

Needs the .NET 8 SDK, the game, and BaseLib (Workshop). Paths are set at the top of
`Tinker.csproj` (`StsDir`, `BaseLibDir`).

    dotnet build -c Release              # output in bin\Release\
    dotnet build -c Release -t:Install   # also copies to <game>\mods\tinker\

**Disable the separate Card Upgrader and Relic Upgrader mods, and delete any old `mods\relicupgrader` or
`mods\upgradercombined` folder, before enabling this one.** Loading both would register everything twice.

## Docs and tools

- [docs/TINKER_DESIGN.md](docs/TINKER_DESIGN.md) - how the Workshop works and why.
- [docs/ADDING_CARDS_AND_RELICS.md](docs/ADDING_CARDS_AND_RELICS.md) - how to make more cards and relics upgradable, in VS Code.
- [docs/COVERAGE_GAPS.md](docs/COVERAGE_GAPS.md) - what the current game has that isn't covered yet.
- [docs/MODIFICATIONS.md](docs/MODIFICATIONS.md) - every upgrade the mod can make, by how many cards it fits.
- `tools/tests` - the tests: `dotnet test tools/tests`. They check the rule engine on the installed game against
  a baseline (`tools/tests/data/rules.tsv`: direction, rule, cost category and trigger tier for 1,269 card and
  relic values), the Chinese and Spanish tables against the code, `balance.jsonc`, saves and settings, and that no
  Spanish is left in the code, and the in-combat purchase command (`tinker-buy`: its text reads back the same, and the
  built DLL keeps it networked and not debug-only; build first). After an intended rule change (or a game update that moves values on purpose),
  accept the new results with `TINKER_UPDATE_BASELINE=1 dotnet test tools/tests`.
- `tools/rulecheck` - prints what the rule engine decides on the game's compiled code, or the IL it sees for an
  item (usage at the top of its `Program.cs`).
- `tools/coverage.ps1` - regenerates the coverage lists (VS Code task *Coverage report*).

## Layout

- `src/Entry.cs` - the mod initializer; runs each half's initializer, then registers the settings menu.
- `src/Config.cs`, `src/Text.cs` - the settings menu (`Tinker.cfg`: gold per upgrade, enchantments on or off)
  and the menu's labels. The values live in `CardSettings` (`src/Common/Settings/`).
- `src/HostSettingsMessages.cs` - co-op: the host's settings, sent to the other players.
- `src/Card/Workshop/` - the Workshop: page (`WorkshopScreen`: state and flow, `.Layout`, `.Paper` for the
  painted look, `.Enchantments` for the right-hand panel), purchases (`WorkshopFlow`), prices (`WorkshopOptions`,
  `CardCost`), the enchantments for sale (`ShopEnchantments`), co-op message, the Dial click and handing out the
  Dial.
- `src/Common/Rules/` - the rule engine: which card and relic values can be upgraded, and which way, read from
  the game's compiled code at run time (`RuleEngine` = the rules, `GameRules` = reading the game through Harmony).
- `src/Card/` (`Tinker.Card`) - card upgrades: how values change (`Upgrades/`; direction overrides in
  `VarDirections.cs`, fractional values in `SteppedValues.cs`; the expanded effects' IL patch in
  `ExpandedEffectPatches` with `.Transpiler`, `.Calls` and `.Text`), card state saves, card texts.
- `src/Relic/` (`Tinker.Relic`) - relic upgrades (`Upgrades/Catalog.cs`: engine + overrides, cost categories,
  fractional `Stepped` values; `PaperRelics.cs`), relic state saves and texts.
- `src/Common/` (`Tinker.Common`) - shared rules: upgrade keys (`Upgrades/UpgradeKey.cs`: "var:Damage",
  "extra:hits"...), price curve (`Upgrades/RiskCurve.cs`, `UpgradeCost.cs`), balance (`BalanceConfig`, loaded from
  `content/balance.jsonc`), the Workshop price, card state, text system, `Patching`.
- `content/` - `balance.jsonc`: built into the DLL as the defaults, and also copied next to it, where edits
  override the defaults without a rebuild (the next install overwrites that copy).

## Saves

Upgrades are stored on the cards and relics themselves:

- cards: the `CardUpgraderState` saved property, card-state format 2 (declared on `TinkerersDial` so co-op
  gives it a network id, see `Card/ModEntry.cs`);
- relics: `relicupgrader_state_v1`; per-run relic rules: `relicupgrader_roulette_v2`.

**Since 1.6.0, Tinker data from older saves isn't loaded.** Cards from older runs lose their upgrades (format 1
is rejected and the card stays normal), and a run holding Seal of Fate, Oracle's Inkwell or Ink of Fortune
may not load at all. Relic upgrades still load. The save key names stay as they are, since renaming them
removes no code.

## History

- **1.9.0** - The Workshop opens in combat too. A card upgrade or enchantment bought mid-fight also applies to
  that card's copy in the fight; in co-op the purchase is a synced game action (the hidden console command
  `tinker-buy`), so every player's game applies it at the same point (during the enemy turn it waits for your
  next turn). Prices: each purchase now pays the difference between the value's total before and after it, so
  buying +4 at once costs the same as +1 four times (before, a big purchase cost only as much as its last +1).
  The Upgrade difficulty setting and the presets are gone (prices come from Gold per upgrade and
  `balance.jsonc`), and with them the per-run relic settings (the save key stays, empty). Look: flat blue panels
  without the rolled-paper rollers, and the top bar's sharper gold icon. Game v0.115 (now the minimum): Sculpting
  Strike's own Cards value replaces Tinker's "Maximum Ethereal cards" effect (a bought one is dropped from saves,
  logged). Mods, through the rule engine only: a power applied only after checking that its target is an enemy
  goes on an enemy (Burning Interest, Shrink Ray, Serpent's Fang), a value a damage hook returns for an enemy's
  hit is damage you take, so lower is better (Hand of Baron), and a mod's multiplier is priced from ×1 and stops
  at ×0.1 when lowered. Tests: the in-combat command, the new prices, and the Hextech baseline now reads the
  mod's build for the installed game version. Every co-op player needs 1.9.0.
- **1.8.0** - Enchantments replace traits and boons. The Workshop's right-hand panel sells all 22 of the
  game's enchantments for cards, one per card, only on the cards each fits, each with its own price and amount
  (`enchantments` in `content/balance.jsonc`, the same on every preset). The mod's card traits (Inexhaustible, Echo, Awakening, Legacy, Venomous,
  Lifesteal) and relic boons are gone, with their settings. Saves: upgrades load as before; a trait or boon
  bought earlier is dropped. Enchantments are saved by the game itself. Every co-op player needs 1.8.0.
  Also: a test project (`tools/tests`), and cleanup checked against it and against the compiled code: dead code
  and the old settings-label copies removed, the two largest files split into parts, the decompiler's `goto`s
  rewritten (`FixedEffects`, `ExpandedEffectText`, `CardAttributes`, `FixedEffectPatches`,
  `AdvancedEnchantmentUpgrades`), its `num2` / `text3` names replaced in most files, one `UpgradeKey` type for the
  key format, 72 missing Chinese strings added, and the last Spanish (messages, shader comments) translated.
  Mod support: the rule engine now reads a mod's base classes, its own power-apply wrappers and generic power
  helpers, and a mod's plain named values (by name), and a mod relic's fractions are bought in 0.01 steps. For
  the Hextech Runes mod that takes upgradable values from 114 to 300 of 401 (208 of its relics, 16 of 17 cards);
  the tests check it against `tools/tests/data/rules_hextech.tsv`. Game v0.114 (now the minimum): Florescence no longer
  powers up The Shot per exhausted card, so its Workshop upgrade (`extra:shotDamage`) is gone; Recall's "put
  extra cards on top" upgrade moved to Wah Ki, which now does that; Blot Out the Sky's extra cards come from
  the Fool's pool like the card's own; Clone no longer needs Pael's Growth; stale Rapid Shot and Tune
  entries and the co-op registration that never ran removed.
- **1.7.0** - The rule engine: which values are upgradable, and which way, now comes from the game's own
  compiled code at run time (a port of `tools/divergence.py`'s rules to IL, with three new rules: not read,
  only on pickup, loop bounds aren't limits). The hand-written tables shrank to overrides: cards from
  ~1,000 lines (`VarDirections` Overrides + Generated) to 52 entries; relics from the full catalog to 61
  overrides. Every previously upgradable value keeps its exact direction, category and limits (checked
  value by value); 59 card values and 28 relic values become upgradable. Fractional values are bought in
  steps of 0.01: Bowler Hat (gold ×1.25), Undying Sigil (×0.5), Tank (×1.5 / ×0.5, now copied onto its
  powers), and Paper Phrog / Paper Krane, whose hard-coded bonus became a value. Cost categories also come
  from the code: per-turn energy / draw and max-HP growth by where a relic value is used, and **trigger
  tiers** for power amounts and relic hooks (per play / per turn / occasional / per combat / per run, from the
  151 hooks the game uses), so e.g. Afterimage (per card) is priced above Dark Embrace (per Exhaust).
  Text: the code is English only; Spanish moved into a translation table like Chinese
  (`Common/Text/Spanish.cs`, same output as before). The rewrites of the game's own Spanish card text are
  gone, so Spanish card descriptions keep the game's wording, as Chinese already did. Log and error messages
  are in English.
- **1.6.0** - Dropped old-save support: the retired item classes and their icons, the roulette's loss and
  drawback-repair bookkeeping (card state is now just units bought per value), the original Card Upgrader's
  save key, the Dial offer for runs started without it, the settings copy from `UpgraderCombined.cfg`, and
  unused Chinese translations. About 720 more lines; DLL 543 KB → 517 KB.
- **1.5.0** - The Workshop replaces the after-combat roulettes (card scrolls and the relic roulette). Removed
  with them: drawbacks, the support items, the Cardsharp and Illuminator events, the run summary screen,
  the test tools, and the menu sections for all of these. About 9,000 lines of code went; a reachability
  check on the compiled DLL confirms nothing unreachable is left. Fixed five cards whose own downside was
  upgraded upwards (Biased Cognition, Wraith Form, Neurosurge, Mind Rot, Disintegration), found by
  `tools/divergence.py` (the rule engine's Python prototype, removed in 1.8.0).
- **1.4.0** - Renamed to Tinker: mod id `tinker`, namespaces `Tinker.Card` / `Tinker.Relic` /
  `Tinker.Common`, settings file `Tinker.cfg` (copied from `UpgraderCombined.cfg`).
- **1.3.0** - The Fool's 90 cards and 6 relics (now covered by the rule engine and its overrides); no
  upgrade-size or value caps (percentages top out at 100 %); card looks and telemetry removed; Inexhaustible
  no longer on Powers; one odds engine and one text system for both halves.
- **1.2.1** - Hit counts: the game renamed `Repeat` to `HitCount`; ten multi-hit cards had lost that
  upgrade ([docs/COVERAGE_GAPS.md](docs/COVERAGE_GAPS.md)).
- **1.2.0** - Shared code between the halves: one Harmony instance, one settings menu, one co-op settings
  message, shared language detection.
- **1.1.0** - Both halves used one set of support items.

Changes from the original mods for game v0.113: `RelicModel.IsAllowed` is no longer virtual (relics override
`IsAllowedInternal`); `HoverTip.Id` / `IsDebuff` are read-only (`GameCompat113.WithIdentity`);
`CardSelectorPrefs` properties are init-only; `CreatureCmd.LoseMaxHp` takes a `CardModel? cardSource`.
