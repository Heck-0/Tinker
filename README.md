# Tinker

A Slay the Spire 2 mod for upgrading cards, relics and enchantments with gold. Mod id `tinker`.

Open a card from your deck view, or click one of your relics: the game's inspect screen has a **Tinker** button.
It opens a popup with every value of that card or relic you can raise or lower, the price of each, and the
enchantments that fit a card. Works in and out of combat, solo and co-op.

What can be upgraded, which way, how it shows and what it costs is worked out from the game's own code, the same
way for the game's cards and for any mod's: see [docs/ENGINE.md](docs/ENGINE.md).

## Build, test, install

Needs the .NET 8 SDK, the game, and BaseLib (Workshop). Paths are set at the top of `Tinker.csproj`.

    dotnet build -c Release              # bin\Release\
    dotnet build -c Release -t:Install   # also copies to <game>\mods\tinker\ (close the game first)
    dotnet test tools/tests              # the engine on the installed game's and Hextech Runes' code

Every build first formats the C# with CSharpier (a local tool, `.config/dotnet-tools.json`; settings in
`.csharpierrc.json`); skip it with `-p:Format=false`.

Tests compare everything the engine finds against `tools/tests/data/values*.tsv`; accept an intended change with
`TINKER_UPDATE_BASELINE=1 dotnet test tools/tests`.

Steam Workshop upload: see [workshop/README.md](workshop/README.md).

## Layout

- `src/Engine/` - the engine, with no game references (the tests compile it directly): `Il` (the instruction
  model), `Rules` (which way a named value goes), `Values` (named values, constants, pairing, multiplier
  rows), `Kinds` (price kinds and trigger tiers), `Price`, `TextEdit`.
- `src/Game/` - the game side: `Catalog` (reads the game's code through Harmony), `Store` (what's bought, saves),
  `Patch` (rewrites the game's code for constants), `Text` (descriptions and Tinker's words), `Shop` (buying,
  the synced purchase command, settings and co-op host sync), `Popup` (the Tinker button and popup).
- `content/` - data built into the DLL: `balance.jsonc` (prices; a copy next to the DLL overrides it),
  `multipliers.jsonc`, `text.eng.jsonc`, `text.zhs.jsonc`.

## Saves

Everything bought on a card, relic or enchantment is one BaseLib saved value per item (`tinker`): `key:units,...`.
Entries the engine no longer offers are dropped on load.

## History

- **2.1.1** - Upgraded text is written by general rules instead of per-item labels, and a number that covers several
  effects is one upgrade. New: star costs, damage / Block / healing multipliers, extra card costs, and choosing more
  cards uses every card picked. Upgrades that did nothing or broke at 0 are gone or stop at 1.
- **2.0.1** - Tinkering shows the game's smith sparks on the Workshop card and on the buyer's character (in
  combat and at rest sites); in co-op, teammates see the card or relic slide out of the buyer's portrait.
- **2.0.0** - Rewritten from scratch around one engine (see docs/ENGINE.md). No Dial: a Tinker button on the
  game's inspect screens. Energy cost can be lowered on every card that doesn't cost X or 0. The paper relics, Bowler Hat, Undying Sigil, Genetic Algorithm and The Scythe are back, with 1.9's limits. Card counts you discard, Exhaust or put back can be bought either way, found from the code. Hidden power amounts ("your next Skill is free") can be raised. Cards that create one card or potion can create more; statuses they add can be removed. Also from the code: cost discounts per trigger, auto-plays, orbs channeled, evokes and passives, self HP loss, choice counts, power counters and a few multipliers (1.9's "double" cards are in the multiplier table). Hard-coded numbers and display-only values are found from the code instead of
  hand-written per card. Upgraded card text is written by one writer (labels, lines, "equal to twice your
  Block"), in English and Chinese. Upgrades bought in 1.x runs don't carry over.
