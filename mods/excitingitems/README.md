# Exciting Items

> **Compatibility:** Official LocalExile `main` (`0.8.0-beta`+) with LECE (earlier versions `0.6.1-beta`+ supported)  
> **Works with:** Quality of Life (gem panel lists alt-quality gems), Expanded Currencies (stores all custom orbs), Atlas Tree Expansion (Exciting Crucible Keystone), and any loot filter (`HasEnchantment "Exciting"`)

A massive endgame loot, unique, and crafting expansion designed to make ground drops and crafting exciting again — with **unique-style implicits, Empowered modifiers, 850+ Custom Implicits, Twisted Replicas, 20+ new crafting orbs, Symbiotic pairs, Volatile rares, Legacy affixes/uniques/currencies, Ascendant jewels, Idols, and Mirage boss drops**.

---

## Core Drop & Crafting Systems

- **Exciting Ground Drops:** Rare/magic items can roll bonus **unique-style implicits**, **Empowered modifiers** (values rolled past normal caps), **extra fractured modifiers**, **850+ data-driven Custom Implicits** (gear & flasks), **pre-rolled Crucible trees**, **Legacy 3.9–3.19 affixes**, and ultra-rare **Jackpots** (2–4 effects at once).
- **Twisted Replicas (`Blueprint of the Forged`):** Drops in Heist and twists any unique into a foil Twisted Replica — preserving structure while shifting elements/defences/charges/skills, applying signature data-driven effects, or hitting ultra-rare curated chase borrows from matching uniques (`0.1` weight).
- **20+ New Crafting Orbs:** *Radiant Orb*, *Limit Break Orb*, *Krangle Orb*, *Defiled Vaal Orb*, *Reflecting Mist*, *Armour/Weapon/Jewellery Recombinators (3.18 power)*, *Orb of Transposition*, *Orb of Crystallization*, *Sculptor's Chisel of Delirium*, *Crucible's Ash*, *Eldritch Overclock*, *Orb of Usurpation*, *Mote of Convergence*, *Tincture of Severance*, *Orb of the Twin-Soul*, *Vial of Symbiosis*, *Vaal Resonator*, *Gemcutter's Parable*, *Scribe's Chisel*, *Cartographer's Compass of Heresy*, *Cartographer's Pendulum*, and *Ink of the Ancestors*.
- **Special Endgame Drops:** **Symbiotic Pairs** (linked rare pairs granting powerful Resonance bonuses while both are worn), **Volatile Items** (7–8 T5+ mod rares in corrupted maps — stabilize with a Divine Orb within 3 minutes), **Ascendant Jewels** (1–3 allocated ascendancy notables on any class), **Legacy Uniques & Currencies**, **Unobtainable Uniques** (295 otherwise-unobtainable uniques), **Phrecia Idols**, and **The Black Barya / Mirage Uniques**.

---

## Complete Command Reference (`/exciting`)

### Crafting Configuration Commands *(used alongside specific orbs)*

| Command | Description |
| --- | --- |
| `/exciting` | Show currently active Exciting Items drop chances and configuration summary |
| `/exciting resetsettings` | Reset all Exciting Items settings to the current recommended defaults and reload immediately (aliases: `/exciting defaults`, `/exciting reset`) |
| `/exciting chisel [tag]` | Choose the modifier tag for **Scribe's Chisel** (e.g. `/exciting chisel fire`) |
| `/exciting heresy [keystone]` | Choose which allocated Atlas Keystone **Cartographer's Compass of Heresy** inverts |
| `/exciting ink [n]` | Choose which tattooed passive **Ink of the Ancestors** restores |
| `/exciting vial [1-6]` | Choose which empty socket **Vial of Symbiosis** seals for an implicit |
| `/exciting socket <1-6> [slot]` · `unsocket <1-6> [slot]` | Socket or unsocket items in sockets `1-6` on `weapon`, `offhand`, `body`, `helmet`, `gloves`, `boots` |

### Legacy Gems, Eternal Imprints & Lookup

| Command | Description |
| --- | --- |
| `/exciting legacy` | Show legacy subcommands (`gems`, `imprints`, `restore`, `forget`, `use`, `give`) |
| `/exciting gems` | List alternate-quality gems (Anomalous / Divergent / Phantasmal) |
| `/exciting imprints` | List your saved Eternal Orb imprints |
| `/exciting restore <n>` · `forget <n>` | Restore or delete an Eternal Orb imprint |
| `/exciting use enchant\|eternal\|lens\|lens2` | Apply a legacy currency directly to the item in the top-left cell of your inventory |
| `/exciting legacyuniques [name]` | Search legacy/removed unique versions (e.g. `/exciting legacyuniques Kaom`) |
| `/exciting unobtainable list` | Show counts of currently active unobtainable unique pools |
| `/exciting ascendant list [filter]` | Search Ascendancy notables that can roll on Ascendant Jewels |

### Spawning & Testing Commands

| Command | Description |
| --- | --- |
| `/exciting orb [kind] [n]` | Spawn crafting orbs: `radiant`, `limit`, `krangle`, `defiled`, `mist`, `armour`, `weapon`, `jewellery`, `swap`, `crystal`, `chisel`, `ash`, `overclock`, `usurp`, `mote`, `tincture`, `twin`, `vial`, `resonator`, `parable`, `scribe`, `compass`, `pendulum`, `blueprint`, `ink`, `prism` |
| `/exciting orbs [n] [legacy]` | Spawn a full set of Exciting crafting orbs (`legacy` includes Legacy currencies) |
| `/exciting twisted [unique] [rare1\|rare2]` | Twist a unique or spawn a Twisted Replica for testing (alias: `/exciting twist`) |
| `/exciting next <effect>` | Force the next drop to roll `implicit [1-3]`, `empowered`, `extra`, `custom`, `legacy`, `crucible`, `jackpot [2-4]`, or `all` |
| `/exciting volatile` | Force the next rare drop to be a **Volatile** item |
| `/exciting pair` | Force the next monster kill to drop a **Symbiotic Pair** |
| `/exciting legacyunique [name] [ver]` | Drop a Legacy or removed unique item |
| `/exciting unobtainable [name]` | Drop an unobtainable unique at your feet |
| `/exciting ascendant [node/class] [1-3]` | Drop an Ascendant Jewel with 1–3 allocated ascendancy notables |
| `/exciting idol [n] [scarab]` | Drop `n` Phrecia Idols (`scarab` forces a scarab-effect implicit) |
| `/exciting barya [n]` | Drop `n` Black Barya boss invitations (Saresh, of the Weeping Black) |
| `/exciting mirageunique [name]` | Drop a Mirage league unique |
| `/exciting give eternal\|enchant\|lens\|lens2 [n]` | Give legacy Eternal Orbs, Enchanting Fossils, or Prime/Secondary Regrading Lenses |
| `/exciting give gem anomalous\|divergent\|phantasmal <gem>` | Give an alternate-quality skill or support gem |

---

## Custom Orb Art & Optional Recolour Script

All **27 custom orbs** (plus the `Exciting` sun item emblem) ship out of the box with **100% original custom icons** — no base-game client assets are distributed with the mod and Python is not required.

If you prefer orbs styled as tinted/glowing recolours of the game's own currency art (generated strictly locally on your own PC from your own client files), you can run the optional generator script in the mods repository:

- **Where to find it:** [`tools/generators/excitingitems/make_orb_art.py`](https://github.com/marshmellion/EXile-Mods-Repository/blob/main/tools/generators/excitingitems/make_orb_art.py) in `EXile-Mods-Repository`.
- **What it does:** Exports the base currency `.dds` textures from your local `Client\` using `tools/ContentPatch`, tints and composites glows onto them in memory on your PC (using Python 3 + Pillow), and writes the resulting PNGs into `Mods/Binaries/excitingitems/content/*.json` (`imageBase64`) so the next launch patches them into your client.
- **How to run it:**
  1. Install Python 3 + Pillow (`py -m pip install pillow`).
  2. Run: `py make_orb_art.py --client "<path-to-your-LocalExile-folder>"` (or place `make_orb_art.py` at `Mods\Binaries\excitingitems\tools\make_orb_art.py`).

---

## Settings

Every drop chance, orb rate, jackpot tier, legacy pool, divination card multiplier, and feature toggle is configurable in Waypoint's Mods panel (`data/mods/excitingitems.json`). Run `/exciting resetsettings` in-game at any time to reset your settings to the current recommended defaults immediately.
