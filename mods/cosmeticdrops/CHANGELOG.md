# Changelog

All notable changes to **Cosmetic Drops** are documented in this file.

## [2.1.2] - 2026-12-16

- Fixed `UnlockToast.ui` and `SanctumMerchantButton.ui` parser crashes in the LECE client plugin.
- Updated UI fonts to valid Path of Exile fonts, guarded missing icon assets, and made toast plugin detection case-insensitive.

## [2.1.1] - 2026-12-16

- Fixed thread-safety by locking `player.Npcs` when checking for Divinia in Sanctum Merchant rooms.

## [2.1.0] - 2026-12-16

- Added the `cosmeticdrops.Client.dll` LECE plugin with native unlock toast popups and a Divinia Merchant purchase button in the Forbidden Sanctum.
- Expanded league drop hooks across Heist Curios, Ritual, Ultimatum, Sanctum, Bestiary, Maven's Crucible, Blight, Delve, and Hall of Grandmasters.

## [2.0.0] - 2026-12-14

- Targeted official LocalExile `0.8.0-beta` and aligned release versioning across the mod collection.

## [1.5.0] - 2026-12-14

- Updated for official LocalExile `main` (`0.8.0-beta+`), migrated assets to LECE overlays/datpatches, and updated chat filter and hook wiring.

## [1.4.12] - 2026-12-08

- Redesigned the `Sealed Cosmetic` and `Cosmetic Cache` item icons and upgraded LECE SDK support to `1.6.11`.

## [1.4.11] - 2026-12-06

- Ported to public APIs with unload cleanup, co-op loot safety, and configurable copy count defaults (`2` for cosmetics/pets/weapon effects).

## [1.4.10] - 2026-12-06

- Synced HUD and chat behavior fixes.

## [1.4.9] - 2026-12-05

- Fixed openable Mystery Boxes to drop 1 at a time (stacking up to 127) and handle box opening cleanly.

## [1.4.8] - 2026-12-05

- Reduced Portrait Frame and Firework/Consumable drop weights, excluded non-cosmetic shop consumables by default, and fixed unpriced weight inflation.

## [1.4.7] - 2026-12-04

- Capped non-stackable / stat-tracking MTX at 1 copy by default to avoid duplicate unstacked tiles.

## [1.4.6] - 2026-12-04

- Granted 100 copies on MTX unlock across stackable types and hideout decorations.

## [1.4.5] - 2026-12-04

- Added configurable copy count options and refined unlock defaults.

## [1.4.4] - 2026-11-29

- Updated supported LocalExile client version metadata.

## [1.4.3] - 2026-11-29

- Expanded Waypoint description and command documentation.

## [1.4.2] - 2026-11-28

- Initial release in the repository with Sealed Cosmetics, Cosmetic Caches, thematic drop sources, and account saves.
