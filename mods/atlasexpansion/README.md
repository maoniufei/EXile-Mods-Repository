# Atlas Tree Expansion

Expand your endgame progression with a radial Atlas Passive Tree window built directly alongside your regular Atlas tree. Expansion nodes share your real Atlas Passive Points per Atlas Preset and refund cleanly with Orbs of Unmaking.

## What It Adds

- **Interactive Radial Expansion Window:** Open the tree directly from the **Atlas Expansion** button on your Atlas Passive Tree screen (or press `Ctrl+Shift+G` anytime) to pan, zoom, inspect tooltips, and allocate or refund nodes in place.
- **Shared Atlas Points & Presets:** Every allocation draws from your active Atlas Preset's passive point pool, so switching between Presets I, II, and III automatically swaps your expansion layout.
- **Full Crucible Forge Branch:** Bring **Crucible Forges** into maps in any league, then invest in clusters for Forge spawn chance (up to 100%), faster Crucible Weapon Tree XP (up to 2x), higher revealed node tiers, guaranteed tree depth, and bonus Igneous & Crystalline Geodes.
- **Crucible of Excitement Keystone:** When **Exciting Items** is also enabled, unlock a 10-point capstone Keystone that weaves tiered Exciting modifiers into newly revealed and combined Crucible trees—including Unique weapons and shields.

## Good to Know

- **Optional LECE UI:** The native radial window runs through LECE (`atlasexpansion.Client.dll`), and you can still view and allocate every node via chat if you play without LECE.
- **All Chat Commands:** All chat commands are listed in Waypoint's **Commands** tab.
- **Settings:** Tune `crucibleBaseSpawnChance`, `excitingKeystoneCost`, `excitingModChancePerNode`, `excitingMaxNodesPerTree`, and the toggle keybind (`Ctrl+Shift+G` by default) in Waypoint's Mods panel or `data/mods/atlasexpansion.json`.
- **For Modders (`AtlasExpansionApi`):** Other mods can register their own outward radial branches from the center `Atlas Nexus` hub, inspect allocated nodes per active preset (`HasNode`, `StatTotal`), and subscribe to `AllocationsChanged`.
