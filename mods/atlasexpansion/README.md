# Atlas Tree Expansion

> **Compatibility:** Official LocalExile `main` (`0.8.0-beta`+) with optional LECE UI (`0.7.1-beta`+ supported)  
> **In-Game UI:** Optional LECE client plugin (`atlasexpansion.Client.dll`) — full `/atlasexp` chat fallback works without LECE  
> **Works with:** Crucible, Exciting Items (unlocks the 10-point **Exciting Crucible Keystone**), and future custom branches via `AtlasExpansionApi`

Adds an expandable radial **Atlas Passive Tree** window opened right from the Atlas Passive Tree screen. Expansion nodes share your real Atlas Passive Points per Atlas Preset and refund with Orbs of Unmaking.

---

## Features

- **Shared Atlas Points & Presets:** Uses your active Atlas Preset's available passive points and Orbs of Unmaking — switching presets automatically switches your expansion allocations.
- **Full Crucible Branch:** Enables **Crucible Forges** in maps in any league, with clusters for Crucible Forge spawn chance, Crucible XP, higher tree tiers, and Igneous Geode drops.
- **Exciting Crucible Keystone:** When **Exciting Items** is installed, unlocks a 10-point Keystone adding tiered Exciting Unique Crucible modifiers.
- **Interactive Radial UI (LECE):** Pan, zoom, hover node tooltips, click to allocate/refund, and open/close cleanly from the Atlas Tree screen.
- **Public Branch API:** Other mods can register their own radial expansion branches through `AtlasExpansionApi`.

---

## Commands (`/atlasexp`)

| Command | Description |
| --- | --- |
| `/atlasexp` | Show active preset, allocated node count, free Atlas points, and Orbs of Unmaking |
| `/atlasexp list` | List every branch and node (`[ON]` allocated, `[OPEN]` reachable, `[LOCK]` locked) with point costs and effects |
| `/atlasexp alloc <node_id>` | Allocate a reachable expansion node (alias: `/atlasexp allocate <node_id>`) |
| `/atlasexp refund <node_id>` | Refund an allocated expansion node using an Orb of Unmaking (alias: `/atlasexp unalloc <node_id>`) |
| `/atlasexp reset` | Refund all expansion nodes on the active Atlas Preset (alias: `/atlasexp refundall`) |

---

## Settings

Configured in Waypoint's Mods panel or `data/mods/atlasexpansion.json` (defaults in `settings.json`).
