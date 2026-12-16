# Dynamic Weather & Time

Bring dynamic atmosphere to every map and campaign zone with coherent **time-of-day lighting**, **global weather**, and **world-space ambient particle layers**—plus an in-game **Preset Studio** to preview and customize your own combinations.

## What It Adds

- **Three Atmosphere Layers:**
  - **Time of Day & Lighting (`.env`):** Daytime sun, golden sunrises and sunsets, starlit or moonlit nights, and dramatic special hues like Solaris/Lunaris Eclipse, Cosmic Astral, and Scourge tints.
  - **Global Weather (`.env`):** Thunderstorms, snowstorms, ash and embers, mistwood fog, desert sand haze, overcast rain, and ritual or breach storms.
  - **Ambient World-Space Particles (`.ao`):** Falling snow, rain, blood rain, ice and fire gales, wasteland sandstorms, blown leaves and grass, ghostly fog, glowing embers, wisp swarms, spores, and more.
- **Smart Biome & Indoor Coherence:** Caves and indoor zones skip sky, rain, and snow while keeping fog, embers, spores, and eerie lighting; desert/volcanic maps never roll frost, snowy zones never roll fire gales, and Hot and Cold presets never clash across layers.
- **Flexible Particle Stacking:** Run `.ao` particles as an independent second layer on top of `.env` weather (`stack`), or let them share the single weather slot (`countAsWeather`).
- **Vanilla Default Chance:** Keep a configurable chance (35% by default) for any zone to stay completely untouched with its vanilla lighting and weather.
- **In-Game Preset Studio (LECE):** Press `Ctrl+Shift+W` to preview layers live, tag vibes (`Indoor`, `Outdoor`, `Cold`, `Hot`, `Normal`, `Relax`, `Wild`), and save custom area-specific or global presets.

## Good to Know

- **All Chat Commands:** All chat commands are listed in Waypoint's **Commands** tab (controlled by `presentation.commands`).
- **Where It Applies:** Enabled for endgame maps and campaign/side areas by default; towns and hideouts are off by default and can be toggled in settings.
- **Settings & Presets:** Fine-tune weights, chances, transition fade duration, vibe filters, and the Studio GUI toggle keybind (`Ctrl+Shift+W` by default) in Waypoint's Mods panel or `data/mods/dynamicweather.json`. Custom studio presets save to `data/mods/dynamicweather/custom_presets.json`.
