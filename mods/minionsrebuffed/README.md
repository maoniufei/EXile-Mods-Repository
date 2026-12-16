# Minions Rebuffed

Minions Rebuffed rolls back several of Path of Exile's biggest Spectre and minion nerfs, lets your minions' kills count as your own kills for on-kill effects and charges, and lets you raise **any monster corpse in the game** — including unique monsters and bosses — as a Spectre.

## Key Features

- **Raise Any Corpse as a Spectre:** Removes un-raisable corpse restrictions across the game, with separate toggles for unique monsters and map, Atlas, or pinnacle bosses. Includes `/spectre` to raise corpses the client won't normally let you target.
- **Pre-3.19 Spectre Levels:** Restores old Raise Spectre scaling so a level 20 gem raises level 76 Spectres (instead of 70) and level 25 raises level 83 (instead of 78), with optional bonus levels up to 100.
- **Pre-3.19 Minion Damage & Life:** Gives non-Spectre minions back the ~20% damage and life lost in 3.19 (`+25% more` by default; excludes Animate Guardian, Animate Weapon, and Blink/Mirror Arrow which were not nerfed).
- **Pre-3.15 Minion Damage Support:** Restores `25%–49%` more damage scaling across gem levels 1–20 and removes the `25% less maximum life` penalty from Minion Damage Support and Awakened Minion Damage Support.
- **Minion Kills Count as Yours:** Lets kills made by your minions, totems, traps, or mines trigger your on-kill effects, recovery, and charges while still counting as the minion's kill.

## Chat Commands

All `/spectre` chat commands are listed in Waypoint's **Commands** tab.

## Settings & Hot-Reload

Every setting saves and applies immediately in-game via `ModHost` hot-reload (already-summoned minions and spectres keep their current stats until re-summoned):

- **Master Toggle:** `enabled` turns the entire mod on or off.
- **Spectres (`spectres.*`):** Toggle pre-3.19 Spectre levels (`oldLevel`), add flat `extraLevels` (`-20..30`), set `maxLevel` (`1..100`), add `moreDamage` / `moreLife` multipliers (`-90%..1000%`), toggle `anyCorpse` / `uniques` / `bosses`, and toggle `commandIgnoresSpellEcho` so `/spectre` raises one corpse at a time even with Spell Echo linked.
- **Other Minions (`minions.*`):** Toggle pre-3.19 `oldScaling` and adjust `moreDamage` / `moreLife` (`0%..1000%`, default `25%`).
- **Support Gems (`supports.*`):** Toggle `oldMinionDamage` (`25%–49%` more damage) and `noLifePenalty` (removes `25% less maximum life`).
- **Kills (`kills.*`):** Toggle `minionKillsAreYours` so minion, totem, trap, and mine kills count as your kills too.
