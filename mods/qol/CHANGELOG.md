# Changelog

## [2.4.0] - 2026-12-22

- Added the `赏金宝藏` category to Autoloot pickup for Heist targets (`HeistObjective`). It is enabled by default and always keeps these non-stackable rewards in the main inventory; it has no stash switch and never attempts to deposit them.
- `/qol autoloot 赏金宝藏|赏金目标|bounty on|off` toggles the new category. An attempted stash switch reports that bounty treasures stay in the backpack.

## [2.3.0] - 2026-12-22

- Added `deposit.includeRucksack` to the **Deposit All** settings. When checked, F7 and `/qol deposit` also deposit items from the 20-slot Rucksack; when unchecked, only the main inventory is deposited and Rucksack items are left untouched.
- Migrates an existing explicit `rucksack.deposit: false` to the new setting and keeps the old key only as a hidden compatibility setting.

## [2.2.0] - 2026-12-22

- Added one QoL pickup-mode setting: **None**, **QoL pickup**, or **Autoloot pickup**. Only the selected engine runs; the other engine's settings are kept and ignored.
- Added the built-in Autoloot pickup: radius and per-item speed, independent 拾取／入仓 switches for equipment, flasks, gems, currency, maps, cards, fragments and other items plus gold, optional filter/All-Uniques rules, and per-character command profiles.
- Added `/qol autoloot` for the mode, current-character rules, nearby classification, and reset. Existing `/qol autostash`, `/qol autogold` and `/qol autohide` remain QoL-pickup settings.
- Kept QoL pickup's full-area auto-stash, direct gold collection, hidden-item cleanup, price popups and Expanded Currencies integration. In QoL pickup mode, the new Autoloot switches are not read.

## [2.1.1] - 2026-12-20

- Fixed the stack-size pack touching currencies added by other mods. It now raises only stock currency types from `item_types`; mod-added currencies keep their owner's stack limits. This prevents Forbidden Crafting's loaded-row check from rejecting the catalog as a conflicting currency when QoL is reloaded after raising its `MaxStack` from 20 to 65,000.

## [2.1.0] - 2026-12-19

- Added a bundled Simplified Chinese (`zh-CN`) localization for player-visible QoL text: chat replies, status and error messages, LECE button captions and state labels, keybind names, pagination and selection hints, Harvest craft menu labels, panel captions, settings and Waypoint metadata.
- Localized the generated unique-copies quad tab name to `传奇副本` while keeping the legacy `Unique Copies` name recognized, so existing tabs are reused instead of duplicated. Command keywords, action and protocol values, internal stash-category matching names and Harvest craft arguments are unchanged.

## [2.0.5] - 2026-12-16

- Added stack merging to the Loot vacuum button (`BringLoot`, configurable via `loot.mergeStacks`, on by default): separate stacks of compatible currencies, scrolls, fragments, cards, shards, and gold merge into combined stacks at your feet.
- Added the shared neon bunny / golden door Waypoint mod icon (`icon.png`).

## [2.0.4] - 2026-12-16

- Fixed Heist contraband currency and items being auto-stashed, auto-picked up, or swept by Deposit All / Auto-Remove Hidden (`QolLoot.cs`, `QolStash.cs`), so contraband items remain intact in inventory until escaped.

## [2.0.3] - 2026-12-16

- Added customizable `keybinds.*` settings in Waypoint for all 12 LECE actions (`identifyGround`, `loot`, `sort`, `deposit`, `prices`, `hide`, `gems`, `identify`, `identifyTab`, `sortTab`, `vendor`, `maps`), synced live to the client.
- Moved **Price Popups** default keybind off `F8` to `F11` (with automatic `F8` -> `F11` migration on login).
- Updated companion recommendations to reference `le-trade-bridge` (`LE.trade Bridge`), rewrote the player-focused Overview (`README.md`), and added Waypoint Advanced Modding UI metadata (`commands`, `recommended`, `overlapsWith`).

## [2.0.2] - 2026-12-14

- Added full **Rucksack** support for Identify, Deposit All, and Sort (`rucksack.identify`, `rucksack.deposit`, `rucksack.sort`, and `/qol rucksack [deposit|sort|id] [on|off]`).

## [2.0.1] - 2026-12-14

- Updated the mod display name to **Quality of Life**.

## [2.0.0] - 2026-12-14

- Bumped version to `2.0.0` targeting official LocalExile `0.8.0-beta`+.

## [0.8.0] - 2026-12-14

- Wired official LocalExile `0.8.0-beta` hooks (`PR #2265`/`#2267`) and updated the LECE client bridge.
- Fixed loot filter resolution, filter-only auto-stash filtering, and hidden ground-item culling.

## [0.7.30] - 2026-12-08

- Added `ExpandedCurrencies` `tryDepositItem` integration and covered `Currency` and `CursedDucat` in QoL auto-stash.

## [0.7.29] - 2026-12-08

- Upgraded the LECE client module to SDK `1.6.11`, improved panel handling, and added `0.7.3-beta` compatibility.

## [0.7.28] - 2026-12-07

- Excluded mod-added LocalExile items from `stacks.json` so disabling other mods does not break `ContentPatch`.

## [0.7.27] - 2026-12-07

- Switched LECE state pushes to a typed `QolStatePush` DTO to prevent fault-wall disconnects.
- Prevented stash action buttons from attaching or duplicating on vendor and Faustus trade panels.
- Removed static currency price HUD lines and ported remaining helpers to public LocalExile APIs with clean unload cleanup.

## [0.7.22] - 2026-12-05

- Added a conditional **Open Map** button in the LECE UI when a non-Atlas item is placed in Map Device slots.

## [0.7.21] - 2026-12-05

- Added auto-cull exclusions for hidden Unique items and Skill/Support Gems (`autoRemoveKeepUniques`, `autoRemoveKeepGems`).

## [0.7.20] - 2026-12-05

- Eliminated auto-loot and culling combat stutter using a 1.5s batched SQLite sweep, 5s filter cache, and allocation-free filter evaluation.

## [0.7.19] - 2026-12-05

- Added opt-in automatic removal of filter-hidden ground loot (except gold) and automatic stashing of dropped currency, fragments, and scarabs.

## [0.7.18] - 2026-12-05

- Released compatibility and quality-of-life updates alongside Loot Rework and Exciting Items.

## [0.7.17] - 2026-12-04

- Shifted the **Loot** and **ID loot** HUD buttons left to stay cleanly inside the flask bar.

## [0.7.16] - 2026-12-04

- Renamed the stash identify button to **ID stash**, widened action buttons, and centered the stash button row.

## [0.7.15] - 2026-12-04

- Added one-click Identify All for inventory, the open stash tab, and filter-shown ground loot (`F4`).

## [0.7.14] - 2026-12-03

- Added Crafting Bench recipe unlocking (`/qol recipes`) and fixed `nativeClient.payloadDir` asset layout.
