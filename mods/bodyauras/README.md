# Body Auras

Wear any of Path of Exile's **245 weapon effects** as a full-body Character Effect aura, and style your **Spectres, Minions, Pets, Totems, Traps, and Mines** to match your build.

## What It Adds

- **245 Full-Body Auras:** Every weapon effect gets a matching *Body Aura* cosmetic (such as *Crucible Body Aura*) in your Cosmetics tab's Character Effect slot—complete with body glow, arm and leg particles, and trails.
- **Style Minions & Proxies:** Assign auras across Spectres, all other Minions (Zombies, Skeletons, Raging Spirits, Phantasms, Golems, Skitterbots, Reapers, Animated Weapons/Guardians, Relics, Clones, and more), Pets, Totems, Traps, and Mines, or override individual minion kinds separately.
- **Spectre Visual Modes:** Pick `replace` to swap out the translucent spectre shader just like official Spectre MTX, or `add` to layer the aura on top of their spectral appearance.
- **Cosmetic Drops Progression:** When **Cosmetic Drops** is active, Body Auras stay locked until unlocked alongside their matching weapon effects.
- **Live Per-Character Picks:** Override any target slot on the fly for the character you are playing without restarting the server.

## Good to Know

- **All Chat Commands:** All chat commands are listed in Waypoint's **Commands** tab (controlled by the `commands` setting).
- **Automatic Client Setup (LECE):** Installing with LECE handles everything automatically—`bodyauras.Client.dll` builds and caches virtual `.epk` and `.pet` overlays directly from your client files with no manual scripts or Python needed.
- **Settings & Save Paths:** Default auras (`minions.spectres`, `minions.everything`, `minions.perKind`, `minions.spectreLook`, `others.*`, `character.extra`, `ownedOnly`, and `updateSeconds`) live in Waypoint's Mods panel or `data/mods/bodyauras.json`. Per-character live picks are saved in `data/moddata/bodyauras/aura-choices.json`.
