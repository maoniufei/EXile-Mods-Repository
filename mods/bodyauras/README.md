# Body Auras

> **Compatibility:** Official LocalExile `main` (`0.8.0-beta`+) with LECE (no custom server build and no Python required; earlier versions `0.6.1-beta`+ supported)  
> **Works with:** Cosmetic Drops (Body Auras drop alongside their weapon effects and stay locked until unlocked)

Wear any of Path of Exile's **245 weapon effects** as a full-body **Character Effect** cosmetic, and apply Body Auras or Character Effects to your **Spectres, Minions, Pets, Totems, Traps, and Mines**.

---

## Features

- **245 Character Body Auras:** Every weapon effect gets a matching *Body Aura* cosmetic (e.g. *Crucible Body Aura*) in your Cosmetics tab's Character Effect slot — full-body glow, arm/leg particles, and trails.
- **Dress Your Minions & Proxies:** Apply auras globally to Spectres, all other Minions (Zombies, Skeletons, SRS, Phantasms, Golems, Skitterbots, Reapers, Animated Weapons/Guardians, Relics, Clones...), individual minion kinds, Pets, Totems, Traps, and Mines.
- **Spectre Visual Modes:** Choose `replace` (replaces the translucent spectre shader, like official Spectre MTX) or `add` (layers the aura over the spectral look).
- **Live Per-Character Switching:** Change any slot's aura right in game with `/aura` — saved per character in `data/moddata/bodyauras/aura-choices.json` without restarting.
- **Cosmetic Drops Integration:** When Cosmetic Drops is active, Body Auras drop where their weapon effects drop and unlock per account.

---

## Commands (`/aura`)

| Command | Description |
| --- | --- |
| `/aura` | Show your current aura selections for character, spectres, minions, pets, totems, traps, and mines |
| `/aura list [words]` | Search available Body Auras and Character Effects you can equip |
| `/aura kinds` | List the minion kinds you currently have summoned (for per-kind styling) |
| `/aura <target> <choice>` | Set an aura live for this character (see targets & choices below) |

**Valid `<target>` values:** `me`, `spectres`, `minions`, `pets`, `totems`, `traps`, `mines`, or any summoned minion kind name (e.g. `ragingspirit`, `zombie`).  
**Valid `<choice>` values:** `off`, `character` (mirror your Character Effect slot), `default` (use mod setting), or any aura key/name from `/aura list`.

---

## Setup & Settings

- **Automatic Setup:** Installing through **Waypoint** with **LECE** handles everything automatically — `bodyauras.Client.dll` generates the virtual `.epk` and `.pet` overlays in-memory at runtime directly from your client files (no manual script or Python needed).
- **Settings (`data/mods/bodyauras.json`):** Configure `character.extra`, `minions.spectres`, `minions.everything`, `minions.perKind`, `minions.spectreLook`, `others.pets/totems/traps/mines`, `ownedOnly`, and `updateSeconds`.
