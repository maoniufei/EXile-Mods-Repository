# Changelog

## [2.2.0] - 2026-12-19

- Added complete Simplified Chinese localization for excitingitems player-visible text: all 3,898 Twisted labels, 5,156 Twisted outcomes, and 954 alternate-quality templates now have detailed Chinese wording with no generic fallback. Terminology follows the CN Path of Exile client and community references (LE.trade, poedb, and the LocalExile Waypoint localization PRs), with semantic placeholder substitution and Chinese item-note state kept compatible with existing items.
- Localized the client tooltip overrides for restored legacy currencies (Orb of Horizons, Harbinger's Orb, the three Sentinel Recombinators, and Reflecting Mist) and aligned their runtime chat names with the canonical Simplified Chinese currency names.

## [2.1.4] - 2026-12-17

- Added underflow and overflow protection (`StatBounds.cs`) across all modifier-value scaling paths (Empowered affixes, Reflecting Mist, Eldritch Overclock, Orb of Usurpation, Orb of the Twin-Soul, Vial of Symbiosis, Cartographer's Pendulum, Custom Implicits, and Twisted Replicas): prevents flask charge cost underflow (`429466` / infinite flask uses), negative local defences (`4294967...`), sub-zero added weapon damage, >100% cost/requirement/damage-taken reductions, and `int32` scaling overflows while preserving stock ranges and seed/index stats.
- Added automatic login/inventory repair for existing out-of-bounds items in inventory, flask slots, jewels, and equipped gear.

## [2.1.3] - 2026-12-16

- Hardened LECE runtime overlay registration (`LeceOverlays.cs`): require valid `content-row-map.json` entries instead of fabricating synthetic rows or `FallbackHash16` values (preserving graceful fallback when LECE is disabled/unmerged), and automatically re-sync overlays when `content-row-map.json` changes on disk to prevent Radiant Orb / Exciting Marker client crashes.

## [2.1.2] - 2026-12-16

- Added a dedicated 1-in-5 drop roll (`sareshScreams`) for *Screams of the Desiccated* on Saresh, of the Weeping Black.

## [2.1.1] - 2026-12-16

- Excluded `LocalExileEmporium` mods from Exciting Items' indexed-mod scaling and `AnyUniqueAnywhere` roll hooks for seamless compatibility with Unique Emporium.

## [2.1.0] - 2026-12-14

- Added T0 crafting currencies and scarabs: *Orb of the Unwritten*, *Tears of Kalandra*, *Horned Scarab of the Apocrypha*, and *Horned Scarab of the Kaleidoscope* (plus `/exciting t0` for testing).

## [2.0.0] - 2026-12-14

- Targeted LocalExile `0.8.0-beta`+ with LECE native client support and updated manifest versioning.

## [1.28.0] - 2026-12-14

- Added full compatibility with official LocalExile `main` (`0.8.0-beta`+) via PR #2265/#2267 hooks, LECE `SunItemSymbol` item marker art, and reflection fallback.

## [1.27.18] - 2026-12-12

- Added Awakened Support Gem drops, the *Any Unique Anywhere* global unique drop pool, Strand Boss Rare drops, and `twistedrules` fixes.

## [1.27.17] - 2026-12-11

- Added formatted stat-description passive notes on Ascendant Jewels.

## [1.27.16] - 2026-12-10

- Added natural Twisted Unique drops and adjusted the *Blueprint of the Forged* drop rate.

## [1.27.15] - 2026-12-08

- Empowered gems now roll `+1..gemLevels` over cap, hooked chest drops, and added `/exciting next gem` and `/exciting gem`.

## [1.27.14] - 2026-12-08

- Redesigned the `Exciting` sun item emblem texture.

## [1.27.13] - 2026-12-08

- Replaced all 27 crafting orb textures with original custom artwork.

## [1.27.12] - 2026-12-07

- Updated *Radiant Orb*, *Limit Break Orb*, *Krangle Orb*, and *Defiled Vaal Orb* textures.

## [1.27.11] - 2026-12-07

- Aligned Expanded Currencies integration with SDK `1.3.0`.

## [1.27.10] - 2026-12-05

- Fixed *Cartographer's Pendulum* on 3.29 `MapKey` maps and allowed unique maps.

## [1.27.9] - 2026-12-05

- Fixed *The Black Barya* drops and registered Black Barya and Reliquary Keys in Expanded Currencies.

## [1.27.8] - 2026-12-05

- Tuned default drop rates for unique implicits (`1/4000`), empowered affixes (`1/2500`, `+20–100%`), extra fractured mods (`1/4500`), and *Radiant Orbs* (`1/9500`).

## [1.27.7] - 2026-12-05

- Added item-level gating for implicits and excluded Tier 1 custom implicits from dropping on ilvl 81+ rares.

## [1.27.6] - 2026-12-04

- Added map and compass orbs, gem notes/filters, top-3 fractured tiers, Act 7+ Labyrinth enchants, updated defaults, and `/exciting resetsettings`.

## [1.27.0] - 2026-12-03

- Added Twisted Replicas in Heist curios, data-driven FX rules, whole-item twist cohesion, two rare twists per unique, and rare orbs in currency curios.

## [1.26.7] - 2026-12-02

- Ported to `GameHooks`/`GameEvents` API with Expanded Currencies virtual stash registration.
