# Simplified Chinese localization

Necropolis Craft & Coffins supports English (`en`) and Simplified Chinese (`zh-CN`) as optional display languages.
The Waypoint setting `language` selects one; English is the default. The value is read by the server at load and
sent to the LECE client with every `MorgueState` message, so both halves always use the same language.

## Layers

| Layer | Files | What is translated |
| --- | --- | --- |
| Settings metadata | `settings.json` | `label` and `description` of the settings and the language option labels. Internal keys and values are unchanged. |
| Server replies | `Server/lang/zh-CN.tsv`, `NecropolisText.cs` | Chat and command replies, status toasts, NPC/dialogue hints, hideout station name, the visible chat preview and crafting-error messages. The table is embedded in `necropolis.dll`. |
| Server display data | `Server/NecropolisZh.cs`, `Server/NecropolisZhData.cs` | Crafting-modifier wording for every Necropolis crafting stat, item names/classes/affix lines in the Reward Tray, top base previews, archetype names, tier-cut hints, unique families and special effects. |
| LECE client UI | `Client/lang/zh-CN.tsv`, `NecropolisClientMod.cs` | Window titles, tabs, buttons, checkboxes, sliders, tooltips, labels, hints, filter chips, auto-delete rule names, simulation wording and notifications. The table is embedded in `necropolis.Client.dll`. |

`NecropolisText.cs` is shared: both projects compile the same small line-based translator. The English line is the
key, optionally with `{0}` / `{1?}` placeholders. Lookup is exact line, case-folded line, `{N}` pattern (values are
translated recursively), then the parts of a joined line. ImGui ids after `##` are kept verbatim. A line without a
translation is returned unchanged and logged once (`lang miss`), so new English wording can never silently corrupt
an existing string.

## Logic and protocol boundary

Only displayed values are translated. Item, modifier, stat, filter-rule (`tag:` / `sub:`), setting and protocol
identifiers remain English/independent; numbers, weights and probabilities are untouched. The English text fields
of the wire messages stay as they were, because tag colours, filter matching, search and sorting read their keywords:

- `MorgueLockerItemDto` and `MorgueGraveDto` gained an optional `ModTextZh`; `ModText` remains the English rule
  string used by `NecropolisCoffinFilter` and the client filters.
- `CoffinToastMsg` gained an optional `SummaryTextZh`; `SummaryText` still drives the toast tag.
- `MorgueStateSyncMsg` gained `Language` (defaults to `"en"`, so an older sender keeps English).

Display-only preview fields (archetype name, top base names, tier-cut hints, unique family, special effects) and
Reward Tray text are composed in `zh-CN` when the setting is Chinese. The client uses `ModTextZh`/`SummaryTextZh`
only when present, and otherwise draws the English field. Nothing in the protocol changed shape: the additions are
optional record parameters at the end.

## Data sources and provenance

- **Wording tables:** `Server/lang/zh-CN.tsv` and `Client/lang/zh-CN.tsv` are the reviewed English → Simplified
  Chinese source. They are compiled as embedded resources named `necropolis.zh-CN.tsv`.
- **Display memory:** `Server/NecropolisZhData.cs` is generated at build time from the project's reviewed 3.29
  Simplified Chinese item-editor export. It contains 10,871 stat-description blocks (the client's inline tier/emphasis markup is unwrapped;
  156 blocks with placeholder syntax this formatter cannot render are omitted and use the English wording),
  18,777 affix names, 1,617 base-item names and 63 item class names. Four UTF-8/gzip/base64 payloads are compiled into `necropolis.dll`; nothing is read from disk,
  another mod or the network at runtime. Missing descriptions fall back to the existing English stat wording.
- **Terms:** official Path of Exile (Sima) Chinese wording is used where it exists, for example 死寂亡城 / 亡城
  (Necropolis), 满载之棺 (Filled Coffin), 灵柩 (coffin/corpse), 亡城灵殿 (Necropolis Morgue), 送葬者阿利摩
  (Undertaker Arimor), 词缀等阶 (Modifier Tier Rating), 外延词缀 / 基底词缀, 破裂 / 分裂 / 镜像.
  Mod-specific names were reviewed against that vocabulary and recorded in the localization glossary.

This identifies the export and generation process; it does not establish redistribution permission for the embedded
Chinese game-derived descriptions or names. Maintainers must decide whether this display memory is permitted under
the repository's policy before merge or release.

## Fonts and rendering

In Chinese mode the client plugin loads the game's own `Art/2DArt/Fonts/hkyt.ttf` at the ImGui base size, pushes
it around every Necropolis renderer/tab callback and warms every glyph of the active translation table. The font
is a game asset resolved by the existing LECE `LoadFontFromFile` path, not copied into the mod. If the font is
missing or invalid, the client translator switches to English and logs the fallback. In English mode the font is
not loaded or pushed.

The Chinese glyphs are wider and taller than the font the fixed button boxes were sized for. In Chinese mode
`FitWidth` / `FitHeight` measure the label about to be drawn (`IOverlayDraw.CalcTextSize`, ignoring the `##` id)
and grow fixed-width buttons, their heights and the base-preview progress bars just enough to keep the text fully
visible. The sidebar button pair stacks onto two rows when a narrow pane cannot hold both grown labels. English
mode keeps the original dimensions.

## Fallbacks

- The English path is unchanged: `NecropolisText.T` returns its input verbatim when the language is `en`.
- Unknown stat ids fall back to the existing English humanized text; an item description missing from the
  Chinese memory falls back to the English description.
- Monster variety identifiers (for example `UndeadSkeleton1`) shown in corpse tooltips are game ids and stay as-is.
- Without the LECE client plugin the chat and command replies still follow the setting; the 2D window is not
  available, exactly as before.

## Packaging and the client half

`mod.json`'s `nativeClient.assembly` is `necropolis.Client.dll`; a release or hand-made archive must ship it.
The repository's official release staging (`.github/scripts/build-release.ps1`) puts `necropolis.dll`,
`necropolis.Client.dll`, `mod.json`, `settings.json`, `icon.png` and `sql/` in one flat ZIP root; Waypoint copies
`necropolis.Client.dll` to `Client/Mods/necropolis/`. A manual archive must either reproduce that layout plus the
client copy step or keep the two install folders (`Mods/Binaries/necropolis/...` and `Client/Mods/necropolis/...`)
in a folder-structured package that is extracted over the LocalExile root. A package with only the server DLL is
incomplete.

Before shipping, compare SHA-256 hashes: the archive's server `necropolis.dll` with
`Mods/Binaries/necropolis/necropolis.dll`, and the archive's `necropolis.Client.dll` and `mod.json` with
`Client/Mods/necropolis/` (the installed client folder also holds the copied `mod.json`). For 1.2.5 both installed
copies matched the ZIP. A mod without `nativeClient` needs no client half, but the packaging check should record
that conclusion.
