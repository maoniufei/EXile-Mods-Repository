# Changelog

All notable changes to **Dynamic Weather & Time** are documented in this file.

## [2.0.3] - 2026-12-16

- Added customizable `keybinds.toggle` setting in Waypoint (`Ctrl+Shift+W` by default), synced live to the LECE Studio GUI and hint label.
- Updated player-focused Overview (`README.md`) and added Waypoint Advanced Modding UI metadata (`commands`).

## [2.0.2] - 2026-12-16

- Cached sanitized fog shaders, `.env` files, and `.ao` overlays via a single `RegisterDirectory` call and limited startup cache invalidation to fog shaders for faster launches.

## [2.0.1] - 2026-12-14

- Added `DynamicWeatherAssetSanitizer` in the LECE client plugin to sanitize fog and `.env` weather assets cleanly at runtime.

## [2.0.0] - 2026-12-14

- Targeted official LocalExile `0.8.0-beta` and aligned release versioning across the mod collection.

## [0.2.1] - 2026-12-14

- Updated metadata and compatibility for official LocalExile `main` (`0.8.0-beta+`).

## [0.2.0] - 2026-12-11

- Added the in-game **Dynamic Weather Studio** LECE UI (`Ctrl+Shift+W`), custom area/global preset saving, and world-space `.ao` particle grid streaming.

## [0.1.0] - 2026-12-10

- Initial release with coherent `.env` time-of-day lighting, `.env` global weather, `.ao` ambient particles, indoor/outdoor and Hot/Cold biome rules, and `/weather` chat controls.
