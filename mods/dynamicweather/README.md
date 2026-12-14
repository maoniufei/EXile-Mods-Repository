# Dynamic Weather & Time (`dynamicweather`)

> **Compatibility:** Official LocalExile `main` (`0.8.0-beta`+) with optional LECE preset studio GUI (`0.7.1-beta`+ supported)

LocalExile mod (with optional LECE preset studio UI `dynamicweather.Client.dll`) that rolls coherent per-instance **Time of Day / Lighting (`.env`)**, **Global Weather (`.env`)**, and optional **Attached Ambient Particle Emitters (`.ao`)** whenever you visit maps, campaign zones, and (optionally) towns or hideouts.

## Features

- **Vanilla Default Area Chance (`defaultArea`):** Configurable toggle and percentage (`0–100%`, default `35%`) to leave an area untouched with its vanilla lighting and weather.
- **3 Atmosphere Layers:**
  1. **Time of Day & Color Grading (`.env`):** Daytime (`EndGameColdRiverDay`, `EndGameBeachStrand`, `EndGameFields`, `EndGameDunes`, `HideoutLight`, ...), Sunrise/Sunset (`1_3` Dawn, `HideoutSunspire`, `HideoutTwilightTempleSolaris`, `HideoutTwilightTempleLunaris`, `3_1` Dusk), Night (`1_2` Night, `EndGameOasisNight`, `HideoutMoonTemple`, `HideoutDarkwood`, `HideoutDark`), and Special Hues (`HideoutLunarisCelestial`, `HideoutSolarisCelestial`, `HideoutCosmicAtlas`, `HellscapeFlesh/Demon/Pale`).
  2. **Global Weather (`.env`):** Storms (`BismuthOreStormEnv`, `KaruiHideoutStormEnv`), Snow (`BismuthOreSnowEnv`, `KaruiHideoutSnowEnv`, `HideoutBlankSnow`), Fire/Ashes/Embers (`BismuthOreFireEnv`, `KaruiHideoutFireEnv`, `HellscapeAshesFalling`, `HellscapeEmbersFalling*`), Fog/Mist (`HideoutMistWood`, `EndGameEncounter_ReflectingMist`, `LeagueAfflictionEncounter`, `HideoutBlankClouds`), Sand (`ExpeditionUndergroundSand`), Rain (`EndGameGraveyard`, `EndGameIndustrialDocks2`, `3_18_3_demon_rain`), Blood/Lightning Rituals.
  3. **Hideout / Weather `.ao` Particles (`aoParticles`):** `Snowfall`, `Rain`, `Blood Rain`, `Ice Gale`, `Fire Gale`, `Wasteland Sandstorm`, `Wild Wind`, `Falling Leaves`, `Blown Leaves`, `Blown Grass`, `Ghostly Fog`, `Water Fog`, `Blood Fog`, `Fetid Smog`, `Glowing Embers`, `Lava Glow`, `Glow Worms`, `Wisp Swarm`, `Golden Sparkles`, `Madcap Spores`, `Huntsman Spores`, `Affliction Dust`, `Demon Clouds`, `Automaton Lightning`, `Black/White Polaris`, `Corrupted Specks`, and `Wrangler Gold Rain`.
- **Two `.ao` Integration Modes:**
  - `stack`: `.ao` particles roll independently as a second layer on top of `.env` weather.
  - `countAsWeather`: `.ao` particles share the single weather roll with `.env` weather (each area gets either `.env` weather or `.ao` particles, never both).
- **Coherent Vibe & Biome Tagging:**
  - `Indoor` / `Outdoor`: caves and indoor areas skip sky/rain/snow while keeping indoor-friendly fog, embers, spores, lighting, and Scourge hues.
  - `Hot` / `Cold`: desert/volcanic maps never roll frost/snow; snowy/glacial maps never roll fire gales/sandstorms; `Hot` and `Cold` presets never mix across layers in the same area.
  - `Normal` / `Relaxing` / `Wild`: individually weighted and toggleable (including `relaxingOnly` mode).

## In-Game Commands

- `/weather` — show the current area's indoor/outdoor & biome tags and active time/weather/particle layers.
- `/weather roll [force]` — roll a fresh atmosphere for the current instance (`force` skips the vanilla default-chance roll).
- `/weather clear` — clear mod atmosphere back to the area's vanilla default.
- `/weather list [time|weather|ao|indoor|outdoor|cold|hot|normal|wild|relaxing]` — list available presets.
- `/weather set <key|name|none>` — preview/apply any preset to a layer (or `none` to reset).
- `/weather default <on|off|0-100>` — update and save the default-area setting live.
- `/weather aomode <stack|weather|off>` — update and save `.ao` particle stacking live.
