# Changelog

## [2.0.0] - 2026-12-14

- Updated release version and compatibility target for official LocalExile `0.8.0-beta`+.

## [0.2.1] - 2026-12-14

- Updated mod hooks and compatibility metadata for official LocalExile `main` (`0.8.0-beta`+).

## [0.2.0] - 2026-12-07

- Added compatibility for LocalExile `0.7.3-beta` and refreshed the mod catalog listing.

## [0.1.4] - 2026-12-07

- Bound rare monster naming directly to `GameEvents.MonsterName` and removed redundant script helper logic.
- Guarded items without a `Mods` component (currency, gems, divination cards, quest items) from renaming.
- Excluded unique items from the default `rename.rarities` setting (now opt-in) to protect core LocalExile `CustomName` checks.

## [0.1.3] - 2026-12-04

- Initial published release with generated thematic rare item and rare monster names (`names.json`), `/rename` cursor renaming, and `/namesmith` name previews.
