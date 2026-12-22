# Quality of Life

An all-in-one Quality of Life suite built to smooth out mapping, looting, stash management, mass identifying, price checking, and currency stacking—with optional native LECE in-game buttons and panels.

## Key Features

- **Smart Deposit All & Rucksack Support:** One-click stashing routes loot in priority order: **Special Tabs** (Currency, Expanded Currencies, Fragments, Essences, Maps, Uniques, Chart Locker, and more) → **Stash Affinity Tabs** → **Category-Named Tabs** (`Boots`, `Gloves`, `Weapons`, `Armour`, `Jewellery`, `Jewels`, `Flasks`, `Gems`, `Allflame`, or combined names like `Boots / Gloves`) → **Current Open Tab**. Portal and Wisdom Scrolls stay in your inventory (`deposit.keep`). The **Deposit All** settings include `deposit.includeRucksack` (on by default): checked also deposits the 20-slot Rucksack, unchecked deposits only the main inventory and leaves the Rucksack untouched. The Rucksack is also supported for identify and sort.
- **Unique Copies Auto-Refill:** Duplicate uniques automatically overflow into a `传奇副本` (`Unique Copies`) quad tab; pulling the displayed copy out of your Unique Tab moves the next copy right in. A legacy tab still named `Unique Copies` is also recognized.
- **One-Click Mass Identify:** Identify every unidentified item in your inventory (and Rucksack), in the open stash tab, or on the ground across the current area (filter-shown items only).
- **Filter-Aware Loot Vacuum & Selectable Hands-Free Looting:** Pull filter-shown ground loot and gold straight to your feet using your active PoE loot filter from `Documents\My Games\Path of Exile`. A single **Pickup Mode** setting selects **None**, **QoL pickup**, or **Autoloot pickup**. QoL pickup keeps the original full-area auto-stash, direct gold collection, hidden-item cleanup and its own switches. Autoloot pickup adds a radius, per-item speed, independent 拾取／入仓 switches for the item categories, a backpack-only **赏金宝藏** (`HeistObjective`) category, optional filter and All-Uniques rules, and per-character overrides. The two engines never read each other's settings.
- **Currency Price Popups:** Displays native Chaos or Divine floating popups when picking up valuable currency using LE.trade Bridge / Faustus exchange rates, with customizable orb or gold icons.
- **Stash & Mapping Conveniences:** Defaults personal stash to the leftmost visible tab (`Shift`+Click jumps straight to Currency, and LECE can auto-collapse the tab list drawer), vendors a full stash tab (two-press safety confirm), performs 3-to-1 Map Tab upgrades, unlocks all Crafting Bench recipes for your league, lets you open portals via PoE's Portal keybind without a scroll, and activates non-Atlas Map Device items like invitations or Reliquary Keys.
- **65,000 Stack Sizes:** Raises stackable currency limits to 65,000 (while preserving shard, splinter, divination card, and other mods' custom currency stack sizes) when LECE is active.
- **LECE Native In-Game Panels:** Adds unobtrusive stash, inventory, and ground-loot buttons, an interactive **Classic Harvest Crafts** panel (with Harvest Crafts), an **Alternate-Quality Gems** panel (with Exciting Items), and cross-mod unlock toasts.

## Default Hotkeys (LECE)

| Key | Action |
| --- | --- |
| `F4` | Identify filter-shown ground items in the current area |
| `F5` | Vacuum filter-shown ground loot and gold to your feet |
| `F6` | Sort your inventory (and Rucksack grid when enabled) |
| `F7` | Smart Deposit All into stash (when stash is open) |
| `F11` | Toggle currency pickup price popups |
| `F9` | Hide or show QoL in-game buttons |
| `F10` | Toggle the Alternate-Quality Gems panel |
| PoE Portal Key | Open a town portal without needing a Portal Scroll |

All QoL keybinds are customizable in Waypoint's mod **Settings** (or in-game via LECE **Options → Input**).

## Simplified Chinese Localization

This release bundles a Simplified Chinese (`zh-CN`) localization for the player-visible QoL text:

- Server chat replies, command help, toggle/status lines and error notices are written as complete Chinese sentences rather than concatenated English fragments.
- LECE button captions and dynamic labels (price state, sell confirmation and inventory/stash buttons), keybind names, pagination and Harvest selection hints, and both native panel layouts are localized.
- Waypoint's mod name, description, command/recommendation metadata, settings labels and setting descriptions are localized. Existing setting keys and functional values are unchanged.
- The Harvest panel maps the `harvestcrafts` menu's display label to Chinese while passing the original craft arguments back untouched. Alternate-quality gem entries continue to come from the localized `excitingitems` data.
- Newly created unique-copy tabs are named `传奇副本`. `QolTweaks.cs` also recognizes the old `Unique Copies` default name, so existing saved tabs are reused. Players who prefer the original English tab name can keep an existing tab under that name.
- `/qol`, `/open` and `/openmap` command keywords and options, action IDs, LECE message types, setting keys, item names used by matching rules, and stash category names used for routing keep their original English values.

## Good to Know

- All `/qol`, `/open`, and `/openmap` chat commands (including toggles and aliases) are listed in Waypoint's **Commands** tab.
- **Autoloot Pickup Commands:** `/qol autoloot` shows the mode and current-character settings; `/qol autoloot mode none|qol|autoloot` selects the only running engine; `range`, `speed`, `<category> on|off`, `<category> stash on|off`, `alluniques`, `filter`, `nearby`, and `reset` adjust or inspect the current character's Autoloot configuration. Old `/qol autostash`, `/qol autogold`, and `/qol autohide` affect QoL pickup only.
- **Recommended Stash Setup:** If you use **State Control**, running its stash organiser builds 9 pre-coloured stash folders with matching affinities and a `Unique Copies` quad tab ready for Deposit All.
- **Item Restriction Overrides (`requirements.*`, all off by default):** Optional toggles let you ignore item level or Str/Dex/Int requirements on gear (`noLevel`, `noStrength`, `noDexterity`, `noIntelligence`), gem attribute checks (`gems`), arbitrary weapon/off-hand pairings (`anyHands`), and dual two-handers (`twoHandedOffHand`). Note that `gems`, `anyHands`, and `twoHandedOffHand` require the private EX-citing Build for full server-side enforcement; items already displayed update after changing areas.
- **Configuration:** Gameplay settings and keybinds live in Waypoint's **Mods** panel (`data/mods/qol.json`), while LECE button coordinates and sizes (and local fallback keybinds) can be customized in `Client\Mods\qol\settings.json`.
