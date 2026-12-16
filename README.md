# LootSloot's Mods Repo

LootSloot / marshmellion's mod collection for **official [LocalExile](https://github.com/LocalExile/LocalExile)** (`main` / `0.8.0-beta`+) with **Waypoint** and **LECE** — no custom server build and no Python setup required.

[Join the LocalExile Discord](https://discord.gg/pd2Fd5M6Hd)

---

## How to Install (Waypoint)

1. Open **Waypoint** → **Mods** → **Browse** → **⋮** → **Add repository**.
2. Paste:
   ```text
   https://github.com/marshmellion/EXile-Mods-Repository
   ```
   *(Waypoint will warn that this is a third-party repository.)*
3. Install any mod with one click. Every mod publishes prebuilt release `.zip` packages automatically from its `<id>-v<version>` tag (including both server and LECE client halves).
4. Make sure **LECE** (LocalExile Client Extender) is enabled in Waypoint's Settings for mods that add native UI panels, item art overlays, or `.datpatch` table additions.

**Manual install:** Download a mod's release `.zip` from [GitHub Releases](https://github.com/marshmellion/EXile-Mods-Repository/releases) and extract it into `Mods/Binaries/<id>/` in your LocalExile folder, then run Waypoint once so LECE client overlays and `.datpatch` files are applied.

---

## Migrating from the EX-citing Build / Fixing Mod Errors

If you are coming from the old **EX-citing Build** (or hit errors like `HASH32 collision` in Waypoint, `unknown condition type "count"`, or stale `0.7.30` / `1.0.7` load errors):

1. Stop all LocalExile servers in Waypoint and close Path of Exile.
2. Download and double-click [**`clean-for-official.cmd`**](https://raw.githubusercontent.com/marshmellion/EXile-Mods-Repository/main/clean-for-official.cmd) (either inside your LocalExile folder, or run it anywhere and pick your folder in the popup).
   - **Cleans:** old EX-citing databases (`data/world.db*`, `data/client.db*`, `data/extract-stamps.json`), restores unpatched `Client/Bundles2/_.index.bin` if a `ContentPatch` backup is present (or warns if a clean `3.29.3d` client is needed), removes old copies of these 12 mods + stale `.merged-cache` + stale logs, and backs up any `settings.json` files.
   - **Keeps safe:** your characters, stash, and accounts (`data/characters.db*`, `data/auth.db*`, `data/saves.db*`), your mod settings/progress (`data/mods/`, `data/moddata/`), and all third-party mods.
3. Re-install the mods you want in **Waypoint** (with **LECE** enabled) and start the server.

---

## Mods (12)

Open each mod's folder below for its full `README.md` (commands, keybinds, and settings).

| Mod | Version | Compatibility | What it does |
|---|---|---|---|
| [**Exciting Items**](mods/excitingitems/) (`excitingitems`) | `2.1.1` | `main` (`0.8.0-beta`+) + **LECE** | Endgame loot & crafting expansion: unique-style implicits, Empowered affixes (with custom sun item icon support), 850+ Custom Implicits, 20+ new crafting orbs & T0 orbs/scarabs (**Orb of the Unwritten**, **Tears of Kalandra**, **Horned Scarabs of the Apocrypha & Kaleidoscope**, original custom icons built in), Twisted Replicas (`Blueprint of the Forged`), Symbiotic pairs, Volatile rares, Legacy affixes/uniques/currencies, Ascendant jewels, Awakened gem boss drops, Any Unique Anywhere option, Phrecia Idols, and Black Barya / Mirage boss drops (`/exciting`). |
| [**Quality of Life**](mods/qol/) (`qol`) | `2.0.2` | `main` (`0.8.0-beta`+) *(**LECE** for UI & 65k stacks)* | All-in-one QoL suite: Smart Deposit All (`F7`), Unique Copies overflow tab, Filter-Aware Loot Vacuum (`F5`), Mass Identify inventory / tab / filter-shown ground loot (`F4`), Inventory & Stash Tab Sort (`F6`), Auto-Collect Gold, Auto-Remove Hidden Loot, Auto-Stash currency/cards/scarabs/fragments, Free Portal keybind, `/qol recipes`, `/qol open`, Live Economy Price Popups (`F8`), Item & Gem/Hand Restriction toggles, Stash Open Defaults, Vendor Tab, Map Upgrade, Harvest & Alt-Quality Gem panels, and 65,000 stack sizes (`/qol`). |
| [**Cosmetic Drops**](mods/cosmeticdrops/) (`cosmeticdrops`) | `2.1.1` | `main` (`0.8.0-beta`+) + **LECE** | Turns Path of Exile's 6,509 cosmetics and 91 hideouts into target-farmable account drops (**Sealed Cosmetics** & **Cosmetic Caches**) redistributed across bosses, league mechanics (Heist Curios, Ritual, Ultimatum, Sanctum with Divinia's Merchant purchase button, Bestiary, Harvest, Delirium, Maven Crucible, Blight, Delve, Settlers, Hall of Grandmasters), strongboxes, and map tilesets with native LECE unlock popups and `/cosmetics` tracking. |
| [**Body Auras**](mods/bodyauras/) (`bodyauras`) | `2.0.0` | `main` (`0.8.0-beta`+) + **LECE** | Lets you wear 245 weapon effects as full-body **Character Effect** auras and apply Body Auras or Character Effects to your **Spectres, Minions, Pets, Totems, Traps, and Mines** with live switching (`/aura`). LECE generates the virtual overlays automatically from your client at runtime. |
| [**Expanded Currencies**](mods/expandedcurrencies/) (`expandedcurrencies`) | `2.0.0` | `main` (`0.8.0-beta`+) *(optional **LECE** UI)* | Dynamic, mod-extensible virtual currency stash for Ducats, Scouting Reports, Runes, Omens, Tattoos, Recombinators, Reflecting Mists, Scrying Orbs, Reliquary Keys, Heist enchanting orbs, and custom mod orbs (including Exciting Items orbs). Features a native LECE stash panel with search, Deposit All / auto-stash hooks, and `/ec` chat fallback. |
| [**Atlas Tree Expansion**](mods/atlasexpansion/) (`atlasexpansion`) | `2.0.0` | `main` (`0.8.0-beta`+) *(optional **LECE** UI)* | Expandable radial **Atlas Passive Tree** window opened from the Atlas Passive screen (shares real Atlas Passive Points per preset & Orbs of Unmaking), featuring a full **Crucible Forge** branch, **Exciting Crucible Keystone**, public `AtlasExpansionApi` for custom branches, and `/atlasexp` commands. |
| [**Dynamic Weather & Time**](mods/dynamicweather/) (`dynamicweather`) | `2.0.1` | `main` (`0.8.0-beta`+) *(optional **LECE** studio GUI)* | Coherent per-area **Time of Day / Lighting (`.env`)**, **Global Weather (`.env`)**, and **Ambient Particle Emitters (`.ao`)** with indoor/outdoor & biome/temperature coherence, an in-game LECE preset studio UI, and `/weather` commands. |
| [**Classic Harvest Crafts**](mods/harvestcrafts/) (`harvestcrafts`) | `2.0.0` | `main` (`0.8.0-beta`+) | Restores classic pre-3.12 Harvest crafting bench options (Augment, Remove, Remove/Add, Remove Non-X/Add X, Keep Prefixes/Suffixes, Lucky Rerolls, Fracture, and more) via `/hc` commands at the Horticrafting Station. |
| [**Minions Rebuffed**](mods/minionsrebuffed/) (`minionsrebuffed`) | `2.0.0` | `main` (`0.8.0-beta`+) | Restores pre-3.19 Spectre levels and Minion damage/life scaling, pre-3.15 Minion Damage Support, counts minion/proxy kills as yours for on-kill effects, and lets you raise any monster corpse (including uniques and bosses) as a Spectre (`/spectre`). |
| [**Namesmith**](mods/namesmith/) (`namesmith`) | `2.0.0` | `main` (`0.8.0-beta`+) | Replaces repetitive two-word rare item and rare monster names with millions of customizable thematic names (`names.json`) without breaking loot filters, and lets you rename any item on your cursor (`/rename`, `/namesmith`). |
| [**State Control**](mods/statecontrol/) (`statecontrol`) | `3.0.0` | `main` (`0.8.0-beta`+) | Testing & practice toolkit under `/scon`: save/load characters, account-wide character sets, and stash snapshots; undo stash edits; fill/clear/add/remove/pre-organise stash tabs; set level; unlock Pantheons; rename characters; and generate level 100 characters of every ascendancy. |
| [**LootSloots Wonderous Community Unique Antiques Emporium**](mods/uniqueemporium/) (`uniqueemporium`) | `1.0.1` | `main` (`0.8.0-beta`+) + **LECE** | Adds 33 original endgame chase uniques with custom PoE-style 2D art, authentic custom blue explicit modifiers, thematic T1/T0 filler stats, full Exciting Items compatibility, LECE Ouroboros Wheel passive picker, spectral weapon companions, and calibrated T1–T0 drop settings (`/emporium`). |

---

## Notes

- **Optional Local Orb Recolour Script (Exciting Items):** *Exciting Items* ships 100% original custom orb icons out of the box (zero base-game art distributed). Players who prefer tinted/glowing recolours of the base currency icons generated strictly locally on their own PC from their own `Client/` files can run [`tools/generators/excitingitems/make_orb_art.py`](tools/generators/excitingitems/make_orb_art.py) with Python 3 + Pillow.
- **Releases & Index:** Each mod's `mod.json` feeds [`mods.json`](mods.json) (checked via [`tools/build-index.ps1`](tools/build-index.ps1)) and builds automatically via [`tools/build-release.ps1`](tools/build-release.ps1) when its `<id>-v<version>` tag is pushed.

---

## Important Notice

LocalExile and these mods are not official Grinding Gear Games products and are not affiliated with or endorsed by Path of Exile or Grinding Gear Games. Intended strictly for local single-player gameplay, testing, and learning with no internet.
