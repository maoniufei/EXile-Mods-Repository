# Changelog

All notable changes to **Body Auras** are documented in this file.

## [2.0.1] - 2026-12-16

- Cached generated `.epk` and `.pet` overlays under `ModDataDirectory` and mounted them via a single `RegisterDirectory` call for faster client startup.

## [2.0.0] - 2026-12-14

- Targeted official LocalExile `0.8.0-beta` and aligned release versioning across the mod collection.

## [0.5.0] - 2026-12-14

- Migrated to LECE datpatches and runtime `.epk`/`.pet` virtual overlays (removing offline generator dependencies from the mod folder).
- Updated for official LocalExile `main` (`0.8.0-beta+`) and upgraded LECE SDK support.

## [0.4.3] - 2026-12-02

- Polished Waypoint documentation, `0.7.1-beta` / `0.7.3-beta` compatibility, and Cosmetic Drops integration.

## [0.4.2] - 2026-11-29

- Updated supported LocalExile client version metadata.

## [0.4.1] - 2026-11-29

- Expanded Waypoint description and documentation.

## [0.4.0] - 2026-11-28

- Initial release with 245 weapon-effect Body Auras, per-kind minion styling, Spectre `replace`/`add` modes, and per-character save picks.
