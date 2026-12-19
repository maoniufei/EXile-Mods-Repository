# Exciting Items

Exciting Items turns every map and boss kill into a chase-drop hunt. Magic, rare, and unique items can drop with surprise **unique-style implicits**, **Empowered affixes** pushed past normal roll caps, **850+ Custom Implicits**, and rare multi-effect **Jackpots** — alongside **27+ brand-new crafting orbs**, **Twisted Replicas**, **Symbiotic Pairs**, **Volatile Rares**, **Ascendant Jewels**, **Legacy Uniques & Currencies**, **Phrecia Idols**, and **Mirage boss drops**.

## Key Features

- **Exciting Ground Drops:** Eligible drops can roll bonus unique-style implicits, Empowered modifiers (`+20%` to `+100%` above normal limits by default), extra fractured modifiers, 850+ data-driven Custom Implicits on gear and flasks, pre-rolled Crucible trees, Legacy 3.9–3.19 affixes, Empowered gems (`+1..10` over level cap), Awakened Support Gems, and rare Jackpots that stack 2–4 upgrades at once.
- **27+ New Crafting Orbs & T0 Scarabs:** Craft and gamble with *Radiant Orb*, *Limit Break Orb*, *Krangle Orb*, *Defiled Vaal Orb*, *Reflecting Mist*, *3.18 Recombinators*, *Flawless Prism*, *Prefix/Suffix Tuning Orbs*, *Shard of Entropy*, *Orb of Culling*, *Orb of Enshrinement*, *Orb of Transposition*, *Orb of Crystallization*, *Sculptor's Chisel of Delirium*, *Crucible's Ash*, *Eldritch Overclock*, *Orb of Usurpation*, *Mote of Convergence*, *Tincture of Severance*, *Orb of the Twin-Soul*, *Vial of Symbiosis*, *Vaal Resonator*, *Gemcutter's Parable*, *Scribe's Chisel*, *Cartographer's Compass of Heresy*, *Cartographer's Pendulum*, *Ink of the Ancestors*, *Orb of the Unwritten*, *Tears of Kalandra*, *Horned Scarab of the Apocrypha*, and *Horned Scarab of the Kaleidoscope*.
- **Twisted Replicas (`Blueprint of the Forged`):** Twist any unique into a foil Twisted Replica that reshapes elements, defences, charges, and skills, adds signature data-driven effects, or hits rare curated chase mods borrowed from matching uniques.
- **Special Chase Drops:** Hunt linked **Symbiotic Pairs** with shared Resonance bonuses, stabilize 7–8 mod **Volatile Rares** in corrupted maps with a Divine Orb before they expire, equip **Ascendant Jewels** that allocate 1–3 Ascendancy notables on any class, find **Legacy Uniques**, **295 Unobtainable Uniques**, **Phrecia Idols**, **The Black Barya** boss invitations for *Saresh, of the Weeping Black*, and **Any Unique Anywhere** global unique drops.
- **Legacy Restored Built In:** Drops classic *Eternal Orbs*, *Enchanting Fossils* (Act 7+ Labyrinth), *Prime/Secondary Regrading Lenses*, *Anomalous / Divergent / Phantasmal* alternate-quality gems, and classic 3.7 Cyclone stage scaling.

## Chat Commands

All `/exciting` chat commands — including configuring orbs like *Scribe's Chisel* or *Compass of Heresy*, socketing extra *Limit Break* sockets, managing Eternal Orb imprints, looking up legacy/unobtainable pools, and spawning test drops — are listed in Waypoint's **Commands** tab.

## Loot Filter Tip

Items upgraded by Exciting Items carry the `Exciting` sun marker so your loot filter can highlight them cleanly:

```text
Show
    HasEnchantment "Exciting"
```

If you disable the custom mark in settings (`mark: false`), Exciting Items falls back to marking upgraded drops as Synthesised (`SynthesisedItem True`).

## Settings & Resetting Defaults

Every drop chance, orb rate, jackpot tier, legacy pool, divination card multiplier, and feature toggle can be tuned in Waypoint's mod settings (`data/mods/excitingitems.json`). You can run `/exciting resetsettings` in chat at any time to restore the current recommended defaults and reload immediately.

## Custom Orb Art & Optional Recolour Script

All custom orbs and the `Exciting` sun emblem ship with original custom artwork built right in — no extra setup or Python installation is required.

If you prefer orbs styled as tinted, glowing recolours of Path of Exile's own currency art (generated strictly locally from your own client files), you can use [`tools/generators/excitingitems/make_orb_art.py`](https://github.com/marshmellion/EXile-Mods-Repository/blob/main/tools/generators/excitingitems/make_orb_art.py) from `EXile-Mods-Repository`:

1. Install Python 3 and Pillow (`py -m pip install pillow`).
2. Run `py make_orb_art.py --client "<path-to-your-LocalExile-folder>"` (or place `make_orb_art.py` at `Mods\Binaries\excitingitems\tools\make_orb_art.py`). It writes tinted PNGs into `Mods/Binaries/excitingitems/content/*.json` for your next launch.

## Simplified Chinese Localization

This release ships complete Simplified Chinese in-game text for Exciting Items: Twisted labels and outcomes, alternate-quality gem descriptions, generated item notes, item names, descriptions, and related runtime messages. Terminology was reviewed against the Chinese Path of Exile client and community references. Existing English item progression and saved note state remain compatible.
