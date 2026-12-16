# Classic Harvest Crafts

Classic Harvest Crafts brings back the pre-3.12 **Harvest crafting** options GGG removed — letting you run targeted **Augment**, **Remove**, **Remove/Add**, **Remove Non-X / Add X**, **Keep Prefixes / Keep Suffixes**, **Lucky Value Rerolls**, and **Fracture** crafts directly on whatever item is sitting in your **Horticrafting Station** crafting slot.

## Key Features

- **Classic Targeted Crafting:** Perform targeted augments, targeted removals, remove/add swaps, keep-prefix/keep-suffix reforges, lucky divine-style value rerolls, normal/magic upgrades, and targeted prefix/suffix fractures.
- **Respects Real Crafting Rules:** Respects metamods (such as *Prefixes Cannot Be Changed* and *Suffixes Cannot Be Changed*) and fractured modifiers, and clears Hinekora's Lock previews cleanly on craft.
- **Uses Your Real Lifeforce:** Deducts Wild, Vivid, or Primal Lifeforce directly through the server's Horticrafting Station slot.
- **Optional Clickable Panel:** Works standalone via `/hc` chat commands, or pairs with **Quality of Life** to display a clickable Harvest craft list right beside the Horticrafting Station.

## Chat Commands

Place an item in your **Horticrafting Station** crafting slot and run any `/hc` command. Every `/hc` craft command and syntax option is listed in Waypoint's **Commands** tab.

## Valid Craft `<type>` Tags

Use any of these modifier tags with tag-based crafts (`augment`, `remove`, `removeadd`, `removenon`, `randomise`, `reforge`):

`fire` · `cold` · `lightning` · `physical` (`phys`) · `life` · `defence` (`defences`, `defense`) · `chaos` · `attack` · `caster` (`spell`) · `speed` · `critical` (`crit`) · `influence` · `minion` · `mana` · `attribute` · `elemental`

## Settings

- **`costMultiplier`** (default `1`, range `0`–`10`): Multiplies the Lifeforce cost of every classic Harvest craft. Set to `0` to make all `/hc` crafts free.
