# LootSloots Wonderous Community Unique Antiques Emporium

Adds **33 original endgame Tier 1 and Tier 0 chase uniques** with custom Path of Exile-style 2D artwork, authentic blue explicit modifiers, spectral weapon companions, and a native LECE **Ouroboros Wheel** passive tree picker.

## Highlights

- **33 Original Endgame Chase Uniques:** Hunt down *Ouroboros, Coil of the First Wyrm*, *Crown of the Unborn Star*, *The Atlas Unbound*, *Prism of the Fractured Self*, *Heart of the Conduit*, *The Seventh Seal*, *Vessel of the Nameless*, *The Architect's Loupe*, *The Ruckus Sack*, *The Pariah's Covenant*, *Kaleidoscope of the First Light*, *The Undertaker's Abacus*, *Spindle of Fate*, *Void Sunder*, *Mirror of the Unmade*, *The Chronophage's Maw*, *Bell of the Hollow*, *Treads of the Horizon*, *The Vessel of Woe*, *Crown of the First Sovereign*, *Sunderer of the Atlas*, *The Weaver's Loom*, *Shard of the Fractured Monolith*, *Shard of the Shattered Monolith*, *Heart of the Leviathan*, *Coin of the Ferryman*, *The Mastermind's Skeleton Key*, *Tattoo of the Ancestral Chief*, *Megalomania's Mirror*, *The Ouroboros Wheel*, *Censer of the Apostate*, *Idol of the Forgotten Pantheon*, and *The Cartographer's Totem*.
- **Custom 2D Art & Authentic Explicit Modifiers:** Every unique ships with custom `.dds` item art, `.datpatch` client registrations, custom explicit stat descriptions, and thematic filler mods.
- **Native LECE Ouroboros Wheel UI:** Socket *The Ouroboros Wheel* and use its built-in passive search and allocation panel to link up to 3 disconnected passive nodes anywhere on the tree.
- **Signature Unique Interactions:** Shift *Void Sunder* between 1H and 2H weapon forms, warp and echo melee skills through *Sunderer of the Atlas* Void Rifts, inspect *Megalomania's Mirror* and *Monolith* jewel transformations, switch *The Undertaker's Abacus* between gold and slot currency, and apply *Tattoo of the Ancestral Chief*.
- **Full Exciting Items Compatibility:** Emporium uniques seamlessly accept Exciting implicits, Empowered affixes, Radiant Orbs, Twisted Replicas, and Any Unique Anywhere without corrupting their custom explicit modifiers.

## Good to Know

- All `/emporium` and `/vs` chat commands (including spawning, inspection, Ouroboros Wheel, and Void Sunder form-shifting) are listed in Waypoint's **Commands** tab.
- **Drop Tuning:** By default, Emporium uniques are calibrated to match Tier 1 / Tier 0 chase rarity (around *Headhunter* and *Mageblood*). You can customize drop rates in Waypoint's **Mods** panel (`data/mods/uniqueemporium.json`):
  - `drops.enabled` — Enable or disable natural world drops (`true` by default).
  - `drops.dropRateMultiplier` — Scales both drop weights and direct chase rolls (`1.0` default).
  - `drops.directChaseChance` — Base direct chase drop chance on Boss / Unique kills (`0.0012` default, ensuring non-standard bases like Idols, Trinkets, Clusters, Relics, and Tattoos can drop).
  - `drops.minAreaLevel` — Minimum area level required for drops (`68` default).
  - `drops.unidentifiedOnDrop` — Drop natural finds unidentified (`true` default) so Exciting Items empower, corrupt, and implicit hooks apply naturally.
- **Keybinds (LECE):** The Ouroboros Wheel toggle hotkey (`Ctrl+Shift+O` by default; leave blank to unbind) is customizable in Waypoint's mod **Settings** (`keybinds.ouroborosWheel`) and syncs live in-game.
