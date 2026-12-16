# Namesmith

Namesmith replaces repetitive two-word rare item and rare monster names with millions of thematic fantasy combinations, and lets you give any item on your cursor a permanent custom name of your own.

## Features

- **Custom Item Renaming:** Pick up an item onto your cursor and give it your own permanent name—or roll a freshly generated one—that stays with the item across stash tabs, trades, and sessions.
- **Thematic Rare Item Drops:** Rare drops roll item-class-appropriate names (such as *Edge of Embers*, *The Devourer's Sundered Eye*, or *Duskspike Volley*) that update naturally when you craft on them with currency.
- **Thematic Rare Monster Names:** Rare monsters roll epithets tailored to their monster family—undead, beasts, demons, constructs, humans, and more (for example *Balizar the Heartless* or *Judge Oglor the Graveborn*).
- **Filter-Safe Naming:** Custom and generated names never interfere with your PoE loot filter rules.
- **Editable Word Lists:** Customize patterns, weights, themes, and word pools in `names.json`; saving the file hot-reloads the mod automatically.

## Good to Know

- All `/rename` and `/namesmith` chat commands and syntax details are listed in Waypoint's **Commands** tab.
- **Items that cannot be renamed:** Currency, skill gems, divination cards, and quest items without a `Mods` component cannot hold a custom name.
- **Unique items:** Unique items are excluded from renaming by default (`rename.rarities`) because core LocalExile uses `Item.CustomName` on certain uniques and relics for mercenary and anoint checks. If you specifically want to rename uniques, you can opt in by adding `unique` to `rename.rarities` in Waypoint's **Mods** settings.
- **Settings:** Fine-tune naming rules, drop/spawn chances, item kinds, monster rarities, maximum name length, and markup allowance (`rename.*`, `items.*`, `monsters.*`) in Waypoint's **Mods** panel.
