# Classic Harvest Crafts

> **Compatibility:** Official LocalExile `main` (`0.8.0-beta`+) and `0.5.2-beta`+ (standalone — works on its own)

Restores the classic pre-3.12 **Harvest crafting** options GGG removed — run right on whatever item is placed in your **Horticrafting Station** crafting slot.

---

## Valid Craft `<type>` Tags

`fire` · `cold` · `lightning` · `physical` · `life` · `defence` · `chaos` · `attack` · `caster` · `speed` · `critical` · `influence`

---

## Commands (`/hc`)

Place an item in your **Horticrafting Station** slot, then type any craft command:

| Command | Description |
| --- | --- |
| `/hc` or `/hc help` | Show the full craft list and usage in chat |
| `/hc cost` | Show the current Lifeforce cost multiplier |
| `/hc augment <type> [lucky]` | Add a new modifier matching `<type>` (`lucky` rolls values twice and keeps the higher) |
| `/hc augment lucky` | Add any modifier with lucky value rolls |
| `/hc remove <type>` | Remove a random modifier matching `<type>` |
| `/hc removeadd <type>` | Remove a random `<type>` modifier and add a new `<type>` modifier |
| `/hc removenon <type>` | Remove a random non-`<type>` modifier and add a new `<type>` modifier |
| `/hc randomise <type>` | Reroll numeric values on all modifiers matching `<type>` |
| `/hc lucky prefixes\|suffixes\|all` | Reroll values with lucky rolls (`all` includes implicits) |
| `/hc reforge <type> [more]` | Reforge rare with a guaranteed `<type>` modifier (`more` keeps best of 3 reforges) |
| `/hc reforge keepprefixes` | Reforge suffixes while keeping all prefixes intact |
| `/hc reforge keepsuffixes` | Reforge prefixes while keeping all suffixes intact |
| `/hc reforge best` | Reforge rare and keep the best of 10 rolls |
| `/hc upgrade normal 1\|2` | Upgrade a Normal item to Magic (1–2 mods) or Rare |
| `/hc upgrade magic 2\|3\|4 [high]` | Upgrade a Magic item to Rare adding 2, 3, or 4 modifiers (`high` picks highest tiers) |
| `/hc upgrade best` | Upgrade with the best roll |
| `/hc fracture [prefix\|suffix]` | Fracture a random modifier (or specifically a prefix or suffix) |

---

## Settings

| Setting | Default | Description |
| --- | --- | --- |
| `costMultiplier` | `1` | Multiplies Lifeforce cost for every `/hc` craft (`0` makes all crafts free) |
