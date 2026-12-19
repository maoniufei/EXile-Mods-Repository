# Expanded Currencies

Expanded Currencies gives all the Path of Exile currencies that lack dedicated stash slots — **Ducats**, **Scouting Reports**, **Runes**, **Omens**, **Tattoos**, **Recombinators**, **Reflecting Mists**, **Scrying Orbs**, **Reliquary Keys**, **Black Barya**, and custom orbs from other mods — a single searchable virtual stash tab.

## Key Features

- **In-Game Stash Panel (LECE):** Adds an **Expanded** button in the bottom-right corner of your Currency Stash tab (and an optional toggle panel keybind configurable in Waypoint's mod **Settings** or LECE).
- **Category & Search Filters:** Filter across `All`, `Mod Orbs`, `Ducats`, `Special`, `Reports`, `Runes`, `Omens`, and `Tattoos`, toggle `Held: On/Off`, or search by name and description.
- **Seamless Mod Integration:** Works out of the box with custom orbs from Exciting Items and auto-stash / Deposit All (`F7`) from Quality of Life.
- **Account & League Persistence:** Balances are stored per account and league inside `AccountStash.ModuleData("expandedcurrencies.counts")`, and work with or without the LECE client plugin via `/ec` chat commands.

## UI Shortcuts & Controls

When the Expanded Currencies panel is open alongside your stash:

- **Withdraw from a slot:**
  - `LMB`: Take `1`
  - `Shift+LMB`: Take `10`
  - `Ctrl+LMB`: Take `20`
  - `Ctrl+Shift+LMB`: Take up to `100` (capped at the item's stack size)
- **Deposit into the panel:**
  - `RMB` on a slot: Deposit `1` stack from your inventory or Wildwood backpack
  - `Shift+RMB` on a slot: Deposit all stacks of that currency
  - `Shift+RMB` on a registered currency in your inventory (while stash is open): Quick-deposit all stacks of that currency
  - `Ctrl+LMB` / `Ctrl+RMB` in your personal stash (with `quickStash` on): Automatically routes registered currencies straight into Expanded Currencies
  - **Deposit All** button: Deposits every matching currency from your inventory and Wildwood backpack (skipping anything listed in `keep`)

## Chat Commands

If you play without the LECE client plugin or prefer chat shortcuts, all `/ec` commands are listed in Waypoint's **Commands** tab.

## Settings

- **`quickStash`** (default `true`): Route `Ctrl+Click` and `Ctrl+Shift+Click` of registered currencies in your personal stash straight into Expanded Currencies.
- **`keep`** (default `[]`): List of currency display names to leave in your inventory when using **Deposit All**.
- **`keybinds.toggle`** (default `""`, unbound): Optional LECE hotkey to toggle the Expanded Currencies panel (for example `Ctrl+Shift+E`, `Alt+E`, or `F11`), customizable directly in Waypoint's mod **Settings** and synced live in-game.

## Simplified Chinese Localization

The bundled player-facing copy is Simplified Chinese (`zh-CN`): panel labels and hints, search and category filters, settings labels and descriptions, chat replies, and the catalog of supported currencies.

- `ExpandedCurrenciesZh.cs` maps stable `Metadata/Items/...` IDs to Chinese display names and descriptions for the built-in catalog and the known unregistered stackable currencies added by other installed mods (currently Forbidden Crafting). Item identity, protocol values and stored balances continue to use the original IDs and hashes.
- Custom currencies registered through the AppDomain hooks keep the display name, category and description supplied by their registering mod. The `excitingitems` localization registers Chinese text for its orbs.
- The panel search accepts Chinese IME input and Unicode clipboard text. `/ec list` and `/ec catalog` accept Chinese display names and categories as well as the original English values; `/ec take` accepts Chinese display names and original English names. The `keep` setting also accepts both names.
- `/ec` command keywords, setting keys, low-level category keys and the `expandedcurrencies.toggle` keybind ID are unchanged.

## For Mod Authors: Registering Custom Currencies

Any server mod can register custom currencies regardless of load order via `AppDomain.CurrentDomain` with no compile-time dependency:

- `"localexile.expandedcurrencies.mods"`: `ConcurrentDictionary<string, List<(string MetadataId, string DisplayName, string Category, string Description, int SortOrder)>>`
- `"localexile.expandedcurrencies.register"`: `Action<string, string, string?, string?, string?, int>` (`modId, metadataId, displayName, category, description, sortOrder`)
- `"localexile.expandedcurrencies.unregister"`: `Action<string>` (`modId`)
- `"localexile.expandedcurrencies.tryDeposit"`: `Func<Player, InventoryItem, Task<bool>>` (soft hook for stash Deposit All mods)
- `"localexile.expandedcurrencies.tryDepositItem"`: `Func<Player, Item, Task<bool>>` (direct ground-item deposit hook used by QoL auto-stash)
