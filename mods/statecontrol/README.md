# State Control

State Control gives you fast, reversible snapshots and test-bench tools for characters and stash tabs—save a character or entire league stash by name, try out risky crafts or boss fights, and roll everything right back whenever you want.

## Highlights

- **Named Character, Account-Set & Stash Snapshots:** Save and restore individual characters (level, experience, passives, gear, quests, and waypoints), full account character sets, or every tab in a league's stash under custom names—plus a quick one-step stash undo if you change your mind after loading, clearing, removing, or organising tabs.
- **One-Command Stash Organiser:** Build a clean 9-folder league stash (`Dump` quads, `Armour`, `Weapons`, `Jewellery`, `Uniques` with a `Unique Copies` quad tab, `Currency & Crafting`, `Mapping`, `Gems`, `Flasks & Cards`, and `Projects`) with matching colours and special-tab affinities—keeping your existing special tabs intact or starting completely fresh.
- **Special Tab Filling & Tab Builder:** Stock special tabs (Currency, Fragment, Essence, Divination, Delve, Blight, Delirium, Flask, Unique—including worst-roll and best-roll unique tabs—and 8 sorted Gem tabs) and add or remove stash tabs of any type in bulk.
- **Instant Test Characters:** Set your character's level from 1 to 100 (automatically adding or refunding passive points), unlock all Pantheon gods and upgrades, rename characters, or generate a level 100 character for every ascendancy (either blank or at the epilogue in Karui Shores with every waypoint unlocked).

## Good to Know

- All `/scon` chat commands and syntax details are listed in Waypoint's **Commands** tab.
- **Save storage & compatibility:** Snapshots are stored in the server save database so they persist across restarts; older snapshots saved under the mod's original *Save States* name load automatically as `default`.
- **Stash vs. character restores:** Loading a stash restores only its tabs and items—league gold, shared trial quest flags, and data from other mods stay untouched, and the stash updates immediately.
- **Active character reloads (`CharacterAtRest`):** Because an in-game connection saves one final time when disconnecting, loading or renaming the character you are currently playing returns you to character selection and applies the change once the connection reaches `CharacterAtRest`. If that disconnect save fails or takes longer than two minutes, the character is left unchanged (with a note in the server log) and you can run the load again. Note that renaming a character does not migrate per-character data stored by other mods under the old name.
- **Settings:** Adjust `fillAmount` (default `1000` items per special-tab slot) and `questPassivePoints` (default `24`: 22 from campaign quests + 2 from killing the bandits) in Waypoint's **Mods** panel.
