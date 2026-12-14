# Minions Rebuffed

> **Compatibility:** Official LocalExile `main` (`0.8.0-beta`+) and `0.7.2-beta`+ (uses `GameEvents.GemLevelStats`, `CorpseRaisable`, `SpellRepeatCount`, and `OwnedKillCountsAsYours`)

Reverts major historic Path of Exile Spectre and Minion nerfs, lets minion kills count as your own kills for on-kill effects, and lets you raise **any monster corpse in the game** (including unique monsters and bosses) as a Spectre.

---

## Features

- **Raise Any Corpse as a Spectre:** Removes un-raisable corpse restrictions, with separate toggles for unique monsters and map/Atlas/pinnacle bosses.
- **Pre-3.19 Spectre Levels:** Gem level 20 raises level 76 Spectres (instead of 70), level 25 raises level 83 (instead of 78), plus configurable bonus levels up to 100.
- **Pre-3.19 Minion Damage & Life:** Restores the ~20% damage and life lost in 3.19 (`+25% more` default, excluding AG/AW/BAMA which weren't nerfed).
- **Pre-3.15 Minion Damage Support:** Restores 25–49% more damage scaling and removes the `25% less Maximum Life` penalty on Minion Damage / Awakened Minion Damage Support.
- **Minion Kills Count as Yours:** Kills by your Minions, Totems, Traps, or Mines trigger your on-kill effects, charges on kill, and recovery on kill.

---

## Commands (`/spectre`)

| Command | Description |
| --- | --- |
| `/spectre` | Raise the nearest corpse as a Spectre (ignores Spell Echo by default so it raises exactly one corpse) |
| `/spectre <name>` | Raise the nearest corpse whose name matches `<name>` as a Spectre |

---

## Settings

Every setting applies immediately on save via `ModHost` hot-reload (already-summoned minions keep their current stats until re-summoned):

| Setting | Default | Range / Type | Description |
| --- | --- | --- | --- |
| `enabled` | `true` | bool | Master enable toggle for Minions Rebuffed |
| `spectres.oldLevel` | `true` | bool | Use pre-3.19 Raise Spectre level scaling (lvl 20 → 76, lvl 25 → 83) |
| `spectres.extraLevels` | `0` | `-20`..`30` | Flat bonus/penalty levels added to raised Spectres |
| `spectres.maxLevel` | `100` | `1`..`100` | Maximum raised Spectre monster level cap |
| `spectres.moreDamage` | `0` | `-90`..`1000` (%) | Extra multiplicative damage bonus for Raise Spectre |
| `spectres.moreLife` | `0` | `-90`..`1000` (%) | Extra multiplicative life bonus for Raise Spectre |
| `spectres.anyCorpse` | `true` | bool | Allow raising normally un-raisable corpses as Spectres |
| `spectres.uniques` | `true` | bool | Allow raising Unique monsters via `CorpseRaisable` and `/spectre` |
| `spectres.bosses` | `true` | bool | Allow raising map, Atlas, and pinnacle boss corpses as Spectres |
| `spectres.commandIgnoresSpellEcho` | `true` | bool | Prevent Spell Echo from repeating `/spectre` onto a second corpse |
| `minions.oldScaling` | `true` | bool | Apply pre-3.19 damage & life restoration to non-Spectre minions |
| `minions.moreDamage` | `25` | `0`..`1000` (%) | More damage on minions (excludes AG, AW, BAMA and transfigured variants) |
| `minions.moreLife` | `25` | `0`..`1000` (%) | More life on non-Spectre minions |
| `supports.oldMinionDamage` | `true` | bool | Restore pre-3.15 Minion Damage Support (`25%`–`49%` more damage) |
| `supports.noLifePenalty` | `true` | bool | Remove `25% less maximum life` from Minion Damage / Awakened Minion Damage |
| `kills.minionKillsAreYours` | `true` | bool | Count kills by your minions, totems, traps, or mines as your kills too |
