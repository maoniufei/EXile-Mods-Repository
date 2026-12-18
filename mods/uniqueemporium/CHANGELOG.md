# Changelog

## [1.0.6] - 2026-12-17

- Added a default-on loot filter bypass (`lootFilter.bypassLootFilter`): marks dropped Unique Emporium items with the `LocalExileEmporiumMarker` (`HasEnchantment "Emporium"`) enchantment and automatically adds a top-priority `Show` rule across local and online/`.filter` files (including Exciting Items filter copies).
- Added a custom antique-gold and amethyst Emporium crest emblem (`EmporiumSymbol.dds`) registered via `spritePatches` and rendered beside dropped Emporium item ground labels via the LECE client plugin (`lootFilter.showGroundSymbol`, on by default).

## [1.0.5] - 2026-12-16

- Replaced the socketed trap modifier on **Ouroboros, Coil of the First Wyrm** with `TrapDamageUniqueBelt6` (`30-40% increased Trap Damage`), plus automatic login migration for existing Ouroboros belts.
- Added customizable `keybinds.ouroborosWheel` setting in Waypoint (`Ctrl+Shift+O` by default), synced live to the LECE Ouroboros Wheel picker.
- Updated player-focused Overview (`README.md`) and added Waypoint Advanced Modding UI metadata (`commands`, `recommended`).

## [1.0.4] - 2026-12-16

- Reworked **Sunderer of the Atlas** into a 0.3s-cooldown geometry-safe Void Rift warp (up to 80 cells) with invisible midpoint and endpoint attack echoes, Ice Crash 3-stage visuals, fast-vanishing rift trails, and updated item text.

## [1.0.3] - 2026-12-16

- Fixed **Sunderer of the Atlas** `0x01AB` replay flags and sequence, snapping midpoint and endpoint replay cells onto walkable melee-reach cells.
- Enabled all 1H and 2H melee weapon classes (including Staff, Warstaff, and 2H Sword/Axe/Mace), mirrored 2H/Staff melee passive stats, added the all-melee weapon implicit, updated client stat text to *"Counts as all Melee Weapon Types"*, and auto-migrated existing Sunderers on login.

## [1.0.2] - 2026-12-16

- Added two-beat midpoint + endpoint **Sunderer of the Atlas** melee skill replay and moved replay execution off `AreaTick`.

## [1.0.1] - 2026-12-16

- Fixed multi-mod normal hover tooltip stat-index collision (`StatsKey` 3413/3414 split).
- Redesigned **Crown of the Unborn Star** with Constellation Touch and Highway Inversion.
- Upgraded **Sunderer of the Atlas** with Celestial Black Hole Void Rifts, +50% local physical damage, 10% physical damage as extra chaos, and cooldown-free melee skill replay.

## [1.0.0] - 2026-12-16

- Initial release adding 33 original Tier 1 / Tier 0 endgame chase uniques with custom PoE-style 2D `.dds` artwork, custom explicit modifiers, `.datpatch` registrations, spectral weapon companions, and the native LECE **Ouroboros Wheel** passive picker UI.
