# Changelog

## [2.1.2] - 2026-12-24

- Replaced the panel search field with a native PoE `TextBox` so the game handles English keys, Chinese IME composition and clipboard paste (LECE 1.8.1 never raises `OnChar`). The placeholder is now `点击输入名称或描述……`.
- Fixed the search box `MaxLength`: set it from code instead of the unsupported `.ui` `max_length` property that made the panel window fail to load and crash.
- Widened the title-bar summary label to keep `已存 … / … 种（共 … 个）` on one line.
- Added the vanilla `Enchant` currency (符咒, `Metadata/Items/Currency/CurrencyLabyrinthEnchant`) to the catalog; 254 currency names / 109 descriptions.

## [2.1.1] - 2026-12-23

- Fixed registered mod currencies that carry display text in `Item.Note` (such as Exciting Items' Scribe's Chisel) being refused by quick-stash, Deposit All and auto-stash. Vanilla currencies with a player price note still require an empty note.

## [2.1.0] - 2026-12-19

- Added a bundled Simplified Chinese (`zh-CN`) localization for the LECE panel, chat commands, toast messages, settings and 253 supported currency names with 108 item descriptions.
- Added Chinese IME input and Unicode clipboard support to the panel search box.
- Kept metadata IDs, protocol values, setting keys, stash balances and legacy English `keep` names compatible.## [2.0.1] - 2026-12-16

- Added customizable `keybinds.toggle` setting in Waypoint (unbound by default), synced live to the LECE panel toggle keybind.
- Updated player-focused Overview (`README.md`) and added Waypoint Advanced Modding UI metadata (`commands`, `recommended`).

## [2.0.0] - 2026-12-14

- Targeted official LocalExile `0.8.0-beta`+ with LECE native UI support and updated manifest versioning.

## [1.1.2] - 2026-12-14

- Improved `datpatch` icon resolution and official LocalExile `main` compatibility.

## [1.1.1] - 2026-12-08

- Added the `localexile.expandedcurrencies.tryDepositItem` AppDomain hook for direct ground-item auto-stashing with Quality of Life.

## [1.0.5] - 2026-12-08

- Added stacking slots for Scrying Orbs and all 14 Reliquary Keys.

## [1.0.4] - 2026-12-08

- Upgraded the client plugin to LECE `1.6.11`, improved UI panel handling, and added `0.7.3-beta` compatibility.

## [1.0.3] - 2026-12-06

- Fixed the Expanded button to close and hide properly across vendor and Faustus panels.

## [1.0.2] - 2026-12-05

- Added currency stash slots for Reliquary Keys and Black Barya invitations.

## [1.0.1] - 2026-12-03

- Set `nativeClient.payloadDir` to avoid `Client/` asset payload collisions.

## [1.0.0] - 2026-12-02

- Initial release with the LECE virtual stash panel, category and search filters, `/ec` chat fallback, and dynamic mod currency registration.
