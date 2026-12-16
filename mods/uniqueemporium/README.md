# LootSloots Wonderous Community Unique Antiques Emporium

> **Compatibility:** Official LocalExile `main` (`0.8.0-beta`+) with **LECE**  
> **Optional Companion Mod:** Works seamlessly with **Exciting Items** (supports Exciting implicits, Empowered affixes, Radiant Orbs, Twisted Replicas, and Any Unique Anywhere without corrupting custom Emporium explicit modifiers).

Adds **33 original endgame Tier 1 / Tier 0 chase uniques** with custom Path of Exile-style 2D art, authentic blue custom explicit modifiers, thematic filler stats, spectral weapon companions, and a native LECE UI **Ouroboros Wheel** passive picker.

---

## Highlights

- **33 Original Chase Uniques:** Includes *Ouroboros, Coil of the First Wyrm*, *Crown of the Unborn Star*, *The Atlas Unbound*, *Prism of the Fractured Self*, *Heart of the Conduit*, *The Seventh Seal*, *Vessel of the Nameless*, *The Architect's Loupe*, *The Ruckus Sack*, *The Pariah's Covenant*, *Kaleidoscope of the First Light*, *The Undertaker's Abacus*, *Spindle of Fate*, *Void Sunder*, *Mirror of the Unmade*, *The Chronophage's Maw*, *Bell of the Hollow*, *Treads of the Horizon*, *The Vessel of Woe*, *Crown of the First Sovereign*, *Sunderer of the Atlas*, *The Weaver's Loom*, *Shard of the Fractured Monolith*, *Shard of the Shattered Monolith*, *Heart of the Leviathan*, *Coin of the Ferryman*, *The Mastermind's Skeleton Key*, *Tattoo of the Ancestral Chief*, *Megalomania's Mirror*, *The Ouroboros Wheel*, *Censer of the Apostate*, *Idol of the Forgotten Pantheon*, and *The Cartographer's Totem*.
- **Authentic Blue Explicit Mods & Custom 2D Art:** Uses custom explicit modifiers, client stat descriptions, `.datpatch` registrations, and built-in custom `.dds` artwork.
- **Native LECE Ouroboros Wheel UI:** Socket *The Ouroboros Wheel* and open its native PoE passive search & allocation picker to claim up to 3 disconnected passive nodes anywhere on the tree.
- **Calibrated T1/T0 Drop Rates:** Tuned by default to match Headhunter / Mageblood / The Squire / Bino's Kitchen Knife rarity with settings to scale drop multiplier, direct boss/unique chase chance, minimum area level (`68`), and unidentified drops.

---

## Commands (`/emporium`, `/vs`)

| Command | Description |
| --- | --- |
| `/emporium all` | Spawn all 33 Emporium uniques (plus Exciting Items T0 currencies/scarabs if loaded) for testing |
| `/emporium give <name>` | Spawn a specific Emporium unique by name |
| `/emporium list` | List all 33 Emporium uniques |
| `/emporium rates` | Display current effective Emporium drop weights and chase chances |
| `/emporium reloadsettings` | Hot-reload Emporium settings from disk |
| `/emporium wheel [open\|add <name>\|remove <name>\|clear\|list]` | Open the Ouroboros Wheel UI or manage disconnected passive picks |
| `/vs [blade\|bow\|wand\|staff\|2hsword\|2haxe\|2hmace]` | Shift *Void Sunder* into another weapon form |
| `/emporium mirror` | Inspect *Megalomania's Mirror* notable replacements |
| `/emporium monolith` | Inspect *Fractured / Shattered Monolith* passive transformations |
| `/emporium abacus [gold\|slot]` | Manage *The Undertaker's Abacus* stored ablative currency |
| `/emporium chief <notable>` | Apply *Tattoo of the Ancestral Chief* |

---

## Settings

Configured in Waypoint's Mods panel (`data/mods/uniqueemporium.json`):
- `drops.enabled`: Enable/disable natural world drops
- `drops.dropRateMultiplier`: Overall drop rate multiplier (`1.0` = T1–T0 parity)
- `drops.directChaseChance`: Base direct chase drop chance on Boss / Unique kills (`0.0012` default)
- `drops.minAreaLevel`: Minimum area level required (`68` default)
- `drops.unidentifiedOnDrop`: Drop natural finds unidentified so Exciting Items empower/corrupt/implicit hooks apply naturally
