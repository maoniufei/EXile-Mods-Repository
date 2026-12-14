# Cosmetic Drops

> **Compatibility:** Official LocalExile `main` (`0.8.0-beta`+) with LECE (earlier versions `0.6.1-beta`+ supported)  
> **Works with:** Body Auras (Body Auras are locked and drop alongside their matching weapon effects)

Turns Path of Exile's **6,520 cosmetics and 93 hideouts** into exciting progression drops! Your account starts with default/invisible basics unlocked, and everything else drops from fitting bosses, league mechanics, and map tilesets.

---

## Features

- **Target Farming (Sealed Cosmetics):** Every cosmetic drops from a thematic source (e.g. Sirus cosmetics from Sirus, Delirium cosmetics from Delirium, Legion from Legion, unthemed sets across 15 map tilesets) with a Mirror drop sound. Right-click to unlock.
- **Cosmetic Caches:** Drop from monsters, bosses, and strongboxes; right-click to unlock a random unowned cosmetic (higher-value cosmetics are rarer).
- **Hybrid Mode (Default):** Drops both thematic Sealed Cosmetics and random Cosmetic Caches.
- **Configurable Copy Counts:** Defaults to `2` copies per unlocked cosmetic, pet, or weapon effect, `100` for stackable hideout decorations and invisible buff/flask effects, and `1` for non-stackable stat-tracking cosmetics (all configurable up to `127` in settings).
- **Native Unlock Notifications:** Unlocks trigger the in-game challenge reward popup with artwork, a chat message, and a QoL chime.
- **Safe Account Progress:** Saves per account in `data/moddata/cosmeticdrops/saves/`. Turning the mod off restores full access; placed hideout decorations stay untouched.

---

## Commands (`/cosmetics`)

### Player Tracking & Lookup

| Command | Description |
| --- | --- |
| `/cosmetics` | Show how many cosmetics and hideouts you have unlocked |
| `/cosmetics where <name>` | Look up exactly which boss, league, or tileset drops a cosmetic or hideout |
| `/cosmetics sources` | List all drop sources and how many cosmetics belong to each |
| `/cosmetics source <id>` | List all cosmetics that drop from a specific source |
| `/cosmetics missing [id]` | Show cosmetics you still haven't unlocked from `<id>` (omit `<id>` for your current map's tileset) |
| `/cosmetics owned [words]` | List cosmetics you already own (optionally filtered by name) |

### Testing / GM Commands *(enable in settings)*

| Command | Description |
| --- | --- |
| `/cosmetics give <name>` | Unlock a specific cosmetic or hideout *(alias: `/cosmetics unlock`)* |
| `/cosmetics give all` | Unlock every cosmetic and hideout *(alias: `/cosmetics unlock all`)* |
| `/cosmetics sealed <name>` | Drop a Sealed Cosmetic item containing `<name>` |
| `/cosmetics cache [n]` | Drop `n` Cosmetic Caches |
| `/cosmetics lock <name>` | Re-lock a cosmetic or hideout |
| `/cosmetics lock all` | Re-lock all non-default cosmetics and hideouts |

---

## Settings

Configured in Waypoint's Mods panel (`data/mods/cosmeticdrops.json`): drop mode (`hybrid` / `target` / `box`), drop chances by rarity/boss/strongbox/league, per-source multipliers, unowned-only toggle, sealed vs instant unlock, copy counts, always-owned lists, and notice toggles.
