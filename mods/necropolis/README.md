# Necropolis Craft & Coffins

Implements the core corpse-crafting mechanic from the Necropolis league for LocalExile.

Instead of visiting a separate graveyard instance, all coffin management and crafting take place inside a clean, PoE-styled 2D interface featuring a 64-plot Morgue Graveyard (with adjacency chains and live base/modifier previews) and an adaptive Coffin Locker grid with multi-layer tag filters. You can open the interface via `/necro_morgue`, by talking to **Undertaker Arimor** or clicking the **Necropolis Locker** in your Hideout, or through the compact coffin icon next to your Skill Bar in the Hideout.

With magnetic Auto-Collect enabled in the settings, Filled Coffins are automatically picked up within a configurable radius and deposited straight into your Coffin Locker with a brief HUD notification—so they never clutter your inventory like in the original league. *(Lantern of Arimoor and Allflame Embers are intentionally omitted to keep the focus on deterministic crafting.)*

> [!IMPORTANT]
> **Installing, enabling, or disabling this mod requires a server restart**, because it applies SQL migrations from `sql/updates/world/` when the server starts.

## Features

- **64-Plot Morgue Graveyard & Estimated Craft Result:** Place Filled Coffins into an interactive 14×7 graveyard grid (64 plots) with adjacency, row, and column effect chains, smart auto-bury clustering, live `Tier Rating` (`cuts up to T#`), `Active Craft Modifiers`, and on-demand Monte Carlo modifier odds via **Estimate Result**.
- **Drag-and-Drop with Live Adjacency Preview:** Drag coffins directly from the Morgue Craft locker sidebar onto graveyard plots with real-time highlights of affected neighbors/rows/columns and live green bonus calculations `(+N)` / `(+N%)`.
- **Quick Deposit ("Paint" Mode):** Select a coffin stack and hold Left Mouse Button while dragging across empty graveyard plots to rapidly bury one coffin per slot.
- **Adaptive Coffin Locker & Auto-Delete:** Full-width responsive grid with multi-layer filtering (search, corpse category, base tags, modifier types `All`/`More`/`Tier Rating`/`Scarcer`, and `More Tags` / `Reset Filters`), bulk deletion, and **Auto-Delete Filtered Coffins** with tag/sub-tag rules and minimum `iLvl` threshold.
- **Magnetic Auto-Collect:** Automatically collects dropped Filled Coffins within a configurable radius directly into your Coffin Locker and displays a customizable HUD toast (`+ Coffin Stored: ...`).
- **Instant Morgue Access & `Esc` Navigation:** Click the native `Necropolis Morgue` HUD button at its calibrated bottom-left HUD position, in the Hideout or any other area, to open Morgue Craft directly; when rewards are waiting, the adjacent `Claim All (N)` HUD button claims them without a command. The buttons do not activate while another game panel or overlay owns the mouse. Press `Esc` at any time to close modal windows cleanly and return focus to the game.
- **Hideout Integration:** Talk to **Undertaker Arimor** (`Visit Necropolis` / `View Necropolis Corpses`), click the **Necropolis Locker** hideout station, use the bottom-left HUD quick buttons, or run `/necro_morgue` (`/necro_morgue claim` still exists).
- **Reward Tray:** Persistent crafted item output supporting Fractured, Split, Mirrored, and Additional Copy outcomes.
- **Account & League Isolation:** All Morgue graveyard layouts, Coffin Locker inventories, Reward Trays, and auto-delete filters are stored per account and league under `data/mods/necropolis/`.

Preservation modifiers are consumed when crafting, even when the combined preservation chance reaches 100%. A successful unique roll grants the selected Necropolis family’s reward.

## Chat Commands

- `/necro_morgue` — Opens the 2D Morgue Craft & Coffin Locker interface (or prints a chat summary when LECE is not connected).
- `/necro_morgue claim` — Claims available crafted rewards into your inventory, including when LECE is disabled.

## Settings

Waypoint sets the server defaults. The in-game auto-collect and toast duration controls override those defaults for your account and league.

| Setting | Default | Description |
|---|---|---|
| `coffin_drop_rate_multiplier` | `1.0` | Multiplier for the base Filled Coffin drop chance from monsters (`0.1–5.0`, step `0.1`). |
| `boss_guaranteed_coffin` | `true` | Guarantee at least one Filled Coffin drops when slaying a map or act boss. |
| `auto_collect_coffins` | `true` | Automatically pick up dropped Filled Coffins within radius directly into the Coffin Locker. |
| `auto_collect_radius` | `140` | Radius (in game units) for magnetic auto-collection (`50–300`, step `10`). |
| `toast_duration_sec` | `3.5` | Duration in seconds of the auto-collect toast notification (`0.0–10.0`, step `0.5`; `0.0` disables). |
| `adjacency_effect_multiplier` | `1.0` | Multiplier for graveyard adjacency, row, and column bonuses (`0.5–2.0`, step `0.1`). |
| `show_hideout_widget` | `true` | Show the native HUD quick-access buttons at the calibrated bottom-left HUD position in every area: `Necropolis Morgue` and (when rewards wait) `Claim All`. |
| `enableMonsterDrops` | `true` | Allow slain monsters to drop Filled Coffins with Necropolis crafting mods. |
| `coffinDropChancePct` | `3.0` | Base percentage chance for a normal monster to drop a Filled Coffin (`0–100`, step `0.5`). |
| `debugLogging` | `false` | Log Necropolis catalog loads and coffin drops to the Gateway console. |

The mod locker is separate from the game’s native locker. Move native coffins into your inventory before depositing them in the mod locker.

## Language

The `language` setting picks the mod's display and reply language. English is the default:

- `en` (default) — the original English wording.
- `zh-CN` — Simplified Chinese: server chat replies, toasts, reward-tray item names and crafting-modifier wording, and every window, tooltip and notification drawn by the LECE client plugin.

The server sends the chosen language with every Morgue state; the LECE client plugin switches its wording and loads the game's own Chinese font (`Art/2DArt/Fonts/hkyt.ttf`) when Chinese is active. If that font is unavailable, the client display falls back to English and logs the reason. LECE stays optional: without the client plugin the chat and command replies still follow the setting, while the 2D UI does not open. Monster variety identifiers shown in a few tooltips remain game ids.

The locker and tag search boxes accept Windows IME input for Chinese. The game window has no IMM context (and can detach it after a focus or area change), so the mod creates/associates one on the game thread and re-attaches it whenever `ImmGetContext` returns NULL again; the previous association is restored on unload. With the context present, Windows delivers the composed result as `WM_IME_CHAR` -> `WM_CHAR` through LECE's existing input path. The result must not also be sent with `SendSyntheticInput(Char)`, which would insert a second copy. No host or other-mod change is needed.

All Chinese wording ships inside the mod itself: the server composition table is embedded in `necropolis.dll`, the client table in `necropolis.Client.dll`, and the Chinese stat-description, affix-name, base-name and item-class memory is compiled into the server assembly. No file from a localization workspace or another mod is read at runtime. See [docs/LOCALIZATION.md](docs/LOCALIZATION.md) for the layers, sources and fallback rules.

## Installation

> **Server restart required:** Because this mod ships world database migrations in `sql/updates/world/`, **installing, enabling, or disabling `necropolis` requires a server restart** so the database updater runs cleanly at startup.

### Via Waypoint
1. Add the mod repository URL in Waypoint's **Browse** panel (or install `necropolis-1.2.15.zip` from disk).
2. Enable **Necropolis Craft & Coffins** on the **Mods** page.
3. **Restart the server** so the `sql/updates/world/` migrations are applied at startup.

### Manual Installation
1. Extract `necropolis-1.2.15.zip` into `Mods/Binaries/necropolis/` in your LocalExile directory (so `mod.json`, `necropolis.dll`, `necropolis.Client.dll`, `settings.json`, `icon.png`, `README.md`, and `sql/` sit inside `Mods/Binaries/necropolis/`).
2. **Restart LocalExile (`LocalExile.exe`)** so the Gateway loads the mod and applies `sql/updates/world/` migrations.
3. For the 2D in-game UI, ensure **LECE (NativeMods)** is enabled in Waypoint (`sdkVersionRange: >=1.9.0 <2.0.0`, client builds `3.29.3c` / `3.29.3d`).

### Troubleshooting Client UI (Manual Client Setup)
Waypoint occasionally installs only the server files and skips the client folder. If the 2D Morgue/Locker interface does not open in-game:
- **From Release / Binaries:** Copy `necropolis.Client.dll` from `LocalExile/Mods/Binaries/necropolis/` (or from `necropolis-1.2.15.zip`) into `LocalExile/Client/Mods/necropolis/` so the final path is `LocalExile/Client/Mods/necropolis/necropolis.Client.dll`.
- **From Source:** Run `dotnet build mods/necropolis/Client/necropolis.Client.csproj -c Release -p:NativeModsRoot=<path-to-LECE> -p:LocalExileRoot=<path-to-LocalExile>` (or copy the compiled `necropolis.Client.dll` into `LocalExile/Client/Mods/necropolis/`).

## Compatibility

- **LocalExile:** `0.8.0-beta`, `0.9.0-beta` and `0.9.1-beta` (requires native Filled Coffin serialization from [LocalExile #2236](https://github.com/LocalExile/LocalExile/pull/2236))
- **Client Builds:** `3.29.3c`, `3.29.3d`
- **LECE SDK:** `>=1.9.0 <2.0.0` (optional; graceful fallback when disabled)
