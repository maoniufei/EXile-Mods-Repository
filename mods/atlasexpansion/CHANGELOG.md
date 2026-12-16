# Changelog

All notable changes to **Atlas Tree Expansion** are documented in this file.

## [2.0.1] - 2026-12-16

- Added customizable `keybinds.toggle` setting in Waypoint (`Ctrl+Shift+G` by default), synced live to the LECE client UI and toggle-hint footer.
- Updated player-focused Overview (`README.md`) and added Waypoint Advanced Modding UI metadata (`commands`, `recommended`).

## [2.0.0] - 2026-12-14

- Targeted official LocalExile `0.8.0-beta` and aligned release versioning across the mod collection.

## [1.0.8] - 2026-12-14

- Updated compatibility and metadata for official LocalExile `main` (`0.8.0-beta+`).
- Fixed Crucible branch fallback behaviour when optional companion mods are absent.

## [1.0.7] - 2026-12-10

- Fixed Crucible league override fallback and cross-league Forge gating.
- Added character-scoped expansion lookup helpers (`HasNodeForCharacter` / `StatTotalForCharacter`) to `AtlasExpansionApi`.

## [1.0.6] - 2026-12-08

- Upgraded client UI plugin to LECE SDK `1.6.11`, improved panel lifecycle handling, and added `0.7.3-beta` compatibility.

## [1.0.5] - 2026-12-03

- Added `atlasexpansion.Client.csproj` and updated LECE SDK targeting to `1.3.0`.
- Polished Waypoint overview and command documentation.

## [1.0.4] - 2026-12-03

- Configured `nativeClient.payloadDir` to `client-assets` to prevent release packaging collisions.

## [1.0.3] - 2026-12-03

- Fixed radial node and edge-dot placement using centered canvas `SetPosition` coordinates.

## [1.0.2] - 2026-12-02

- Ported server hooks onto the `GameHooks` / `GameEvents` modding API.

## [1.0.1] - 2026-12-02

- Reused a persistent radial tree window and updated controls in place to eliminate UI FPS leaks.

## [1.0.0] - 2026-12-02

- Initial release with shared per-preset Atlas Passive Points, Orb of Unmaking respecs, the 12-node Crucible branch (including **Crucible of Excitement**), LECE radial UI, and `AtlasExpansionApi`.
