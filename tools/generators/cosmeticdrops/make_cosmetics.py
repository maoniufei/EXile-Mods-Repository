"""Builds cosmetics.json for Cosmetic Drops from the client's tables (client.db).

Every cosmetic (an MtxTypes row the client can show, i.e. with an MtxTypeGameSpecific row) and every unlockable
hideout gets one source where it can be target-farmed: a boss, league content, a special arena (Maven's Crucible,
Hall of Grandmasters, Labyrinth), strongboxes, or a map tileset. A cosmetic whose name names a theme farms where that
theme lives; the pieces of one set farm together; unthemed Hideout Item decorations go to Strongboxes; remaining
unthemed sets spread across map tilesets.

usage: python3 make_cosmetics.py <client.db> <out.json>
"""
import json, re, sqlite3, sys, zlib

db = sqlite3.connect(sys.argv[1])

# Sources format: (id, label, kind, match, boss_match)
# kind:
#   boss      -> unique boss whose VarietyId contains any of match (T.Pinnacle)
#   special   -> custom/arena/event source handled specifically by CosmeticDrops.cs
#   monster   -> league monsters matching match; boss_match upgrades unique league bosses to T.LeagueBoss
#   area      -> Delve / map tilesets matching area Id or Name
#   mapboss   -> any Atlas map boss
#   strongbox -> strongboxes (plus generic unthemed hideout decorations & curios)
SOURCES = [
    ("shaper", "The Shaper", "boss", ["AtlasBosses/TheShaper"], []),
    ("elder", "The Elder", "boss", ["AtlasBosses/TheElder"], []),
    ("maven", "The Maven", "boss", ["MavenBoss/TheMaven", "MavenBoss/MavenBrainBoss"], []),
    ("sirus", "Sirus, Awakener of Worlds", "boss", ["AtlasExiles/AtlasExile5", "AtlasExile5"], []),
    ("conquerors", "The Conquerors of the Atlas", "boss", ["AtlasExiles/AtlasExile1", "AtlasExiles/AtlasExile2", "AtlasExiles/AtlasExile3", "AtlasExiles/AtlasExile4"], []),
    ("eater", "The Eater of Worlds", "boss", ["ConsumeBoss"], []),
    ("exarch", "The Searing Exarch", "boss", ["CleansingBoss"], []),
    ("atziri", "Atziri, Queen of the Vaal", "boss", ["Atziri/Atziri"], []),
    ("kitava", "Kitava", "boss", ["KitavaBoss"], []),
    ("guardians", "The Shaper's and Elder's Guardians", "boss", ["AtlasBosses/", "ElderGuardian", "ShaperGuardian"], []),
    ("labyrinth", "Izaro & The Lord's Labyrinth", "boss", ["LabyrinthBossDualWield", "LabyrinthBossMaul", "LabyrinthBossOneHandAndShield"], []),
    ("maven_crucible", "The Maven's Crucible (10-Way & Invitations)", "special", ["MavenHub"], []),
    ("hall_of_grandmasters", "The Hall of Grandmasters", "special", ["PromenadeUnique", "Tier4_6Unique", "Hall of Grandmasters"], []),
    ("mapbosses", "Map bosses", "mapboss", [], []),

    ("legion", "Legion encounters", "monster", ["LegionLeague"], ["Legion.*General", "Legion.*Boss"]),
    ("breach", "Breaches & Breachlords", "monster", ["/Breach/", "BreachLeague"], ["BreachBoss"]),
    ("abyss", "Abysses & Abyssal Liches", "monster", ["AbyssTwoLeague", "/Abyss"], ["AbyssLichBoss1", "AbyssLichBoss2", "AbyssPinnacleBoss"]),
    ("delve", "Delve (Azurite Mine & Bosses)", "area", ["Delve"], ["ProtoVaalCityBoss", "VaalCityBoss", "AbyssLichBoss3"]),
    ("heist", "Heist Blueprints, Curios & Smuggler's Caches", "monster", ["LeagueHeist"], []),
    ("harvest", "Sacred Grove (T4 Harvest Bosses & Oshabi)", "monster", ["LeagueHarvest"], ["OshabiBoss", "HarvestBearBoss", "HarvestBirdBoss", "HarvestCatBoss"]),
    ("betrayal", "Immortal Syndicate & Catarina", "monster", ["LeagueBetrayal"], ["BetrayalCatarina1", "BetrayalCatarina2", "BetrayalCatarinaMapBoss"]),
    ("blight", "Blight Encounters, Bosses & Chests", "monster", ["LeagueBlight"], ["LeagueBlight/.*Boss"]),
    ("delirium", "Delirium Bosses (Kosis, Omniphobia & Simulacrum)", "monster", ["LeagueAffliction"], ["AfflictionDemonBossFinal", "AfflictionDemonBossPhysical"]),
    ("bestiary", "Einhar's Beasts, Spirit Bosses & Beastcrafting", "monster", ["LeagueBestiary"], ["TigerBestiarySpiritBoss", "MarakethBirdSpiritBoss", "NessaCrabBestiarySpiritBoss", "SpiderPlatedBestiarySpiritBoss"]),
    ("incursion", "Incursion, Vaal Omnitect & Temple of Atzoatl", "monster", ["VaalArchitect", "LeagueIncursion", "Incursion"], ["VaalSaucerBoss"]),
    ("synthesis", "Synthesis, Venarius & Cortex", "monster", ["LeagueSynthesis"], ["SynthesisVenariusBoss", "SynthesisSoulstealer", "SynthesisGolemBoss"]),
    ("expedition", "Expeditions & Logbook Bosses", "monster", ["LeagueExpedition"], ["Olroth", "MedvedBoss", "ReaperBoss_", "ApparitionExpedition"]),
    ("ritual", "Ritual Altars, Tribute Window & King in the Mists", "monster", ["LeagueRitual", "Ritual", "VoodooKingBoss"], ["VoodooKingBoss"]),
    ("ultimatum", "Ultimatum Trials & The Trialmaster", "monster", ["LeagueUltimatum"], ["TrialMasterBoss"]),
    ("sanctum", "The Forbidden Sanctum, Divinia & Lycia", "monster", ["LeagueSanctum"], ["LyciaBoss", "Lycia2Boss"]),
    ("settlers", "Kalguur Settlers Bosses (Black Knight, Sasan & Valerius)", "monster", ["LeagueKalguur"], ["VerisiumGuardBoss", "BanditArcherBoss", "PirateCoveBoss"]),
    ("deepwater", "Deepwater Encounters & Chests", "monster", ["DeepwaterLeague"], ["DeepwaterCrabMiniboss", "EelBoss"]),
    ("mercenaries", "Mercenary Encounters & Duels", "monster", ["Monsters/Mercenaries/"], []),
    ("harbinger", "Harbingers", "monster", ["Harbinger"], []),
    ("rogueexiles", "Rogue Exiles", "monster", ["/Exiles/"], []),

    # Unbuilt / partial legacy mechanics with thematic fallbacks onto active main content
    ("azmeri", "The Wildwood (Ritual / Mists)", "monster", ["LeagueAzmeri"], ["VoodooKingBoss"]),
    ("necropolis", "The Necropolis (Syndicate Graves)", "monster", ["LeagueNecropolis"], []),
    ("crucible", "Crucible (Azurite Forges)", "monster", ["LeagueCrucible"], []),
    ("kalandra", "The Lake of Kalandra (Distant Memories)", "monster", ["LeagueLake"], []),
    ("ancestral", "The Ancestors (Ultimatum Arenas)", "monster", ["LeagueAncestral"], []),
    ("mirage", "Mirage (Faridun)", "monster", ["FaridunLeague"], []),
    ("phrecia", "Phrecia's Hellscape", "monster", ["LeagueHellscape"], []),

    ("strongboxes", "Strongboxes (Hideout Decorations & Curios)", "strongbox", [], []),

    # Map tilesets (matching area Id or Name) for unthemed wearables/sets
    ("tombs", "Tombs and crypts", "area", ["Crypt", "Tomb", "Burial", "Catacomb", "Necropolis", "Mausoleum", "Sepulchre", "Ossuary", "Graveyard", "Cemetery"], []),
    ("jungle", "Jungles", "area", ["Jungle", "Arachnid", "Mangrove", "Tropical", "Overgrown"], []),
    ("desert", "Deserts", "area", ["Desert", "Dunes", "Sand", "Oasis", "Arid", "Wasteland"], []),
    ("volcanic", "Volcanoes and fire", "area", ["Volcan", "Lava", "Magma", "Core", "Infernal", "Ashen", "Crater", "Furnace"], []),
    ("frozen", "Ice and snow", "area", ["Glacier", "Frozen", "Ice", "Arctic", "Frost", "Winter"], []),
    ("swamp", "Swamps and bogs", "area", ["Marsh", "Swamp", "Bog", "Fungal", "Toxic", "Mire", "Sewer", "Geyser", "Waste Pool", "Mud"], []),
    ("city", "Cities and plazas", "area", ["City", "Plaza", "Promenade", "Bazaar", "Residence", "Villa", "Courtyard", "Palace", "Courthouse", "Mansion", "Precinct", "Terrace", "Arcade", "Ghetto", "Colonnade", "Arsenal", "Market", "Estate", "Slums"], []),
    ("coast", "Coasts and seas", "area", ["Beach", "Cove", "Reef", "Port", "Shore", "Lighthouse", "Atoll", "Bay", "Wharf", "Strand", "Shipyard", "Island", "Lagoon", "Pier", "Peninsula", "Channel", "Canal", "Waterways"], []),
    ("forest", "Forests and groves", "area", ["Forest", "Grove", "Arboreum", "Wood", "Thicket", "Glade", "Park", "Orchard", "Gardens", "Paradise"], []),
    ("caves", "Caves and mines", "area", ["Cave", "Cavern", "Mine", "Grotto", "Tunnel", "Underground", "Mineral", "Excavation", "Geode", "Crystal", "Ore"], []),
    ("temples", "Temples and shrines", "area", ["Temple", "Shrine", "Cathedral", "Chapel", "Altar", "Basilica", "Cloister", "Sanctuary", "Monastery", "Reliquary", "Pyramid", "Convent", "Pantheon", "Sanctum"], []),
    ("dungeons", "Dungeons and prisons", "area", ["Dungeon", "Prison", "Vault", "Labyrinth", "Pit", "Cells", "Gaol", "Arena", "Colosseum", "Bastion", "Maze", "Asylum"], []),
    ("workshops", "Labs, forges and factories", "area", ["Lab", "Factory", "Foundry", "Forge", "Workshop", "Museum", "Library", "Academy", "Spider", "Dig"], []),
    ("peaks", "Peaks, cliffs and ruins", "area", ["Peak", "Summit", "Cliff", "Ridge", "Plateau", "Ruin", "Canyon", "Spire", "Tower", "Citadel", "Fortress", "Keep", "Castle"], []),
]
TILESETS = [s[0] for s in SOURCES if s[2] == "area" and s[0] != "delve"]

# Only genuinely unbuilt mechanics keep fallbacks onto active main content:
FALLBACK = {
    "azmeri": "ritual",
    "necropolis": "betrayal",
    "crucible": "delve",
    "kalandra": "synthesis",
    "ancestral": "ultimatum",
    "mirage": "deepwater",
    "phrecia": "mapbosses",
}

# Specific Hideouts routed directly by WorldAreas.Id
HIDEOUT_OVERRIDES = {
    "HideoutExilecon23": "hall_of_grandmasters",
    "HideoutExilecon2026": "hall_of_grandmasters",
    "HideoutArenaMaven": "maven",
    "HideoutArenaBlackStar_": "exarch",
    "HideoutArenaInfiniteHunger": "eater",
    "HideoutMaze_": "labyrinth",
    "HideoutAncestralTrial": "ancestral",
    "HideoutBlankIce": "frozen",
    "HideoutBeaconOfSalvation": "sanctum",
    "HideoutDivine": "sanctum",
    "HideoutRemidusMonastery_": "sanctum",
    "HideoutShipwreck": "settlers",
    "HideoutShip": "settlers",
    "HideoutArenaGraveyardTrio": "ritual",
    "HideoutInnocenceArena": "maven_crucible",
    "HideoutKaomArena": "maven_crucible",
    "HideoutDaressoArena": "maven_crucible",
    "HideoutDominusArena": "maven_crucible",
    "HideoutPietyArena": "maven_crucible",
    "HideoutLunarisSolarisArena": "maven_crucible",
    "HideoutSummit": "maven_crucible",
    "HideoutSunkenPalace": "deepwater",
}

# A theme word in a cosmetic's name (or Id) -> its source. First match wins, so specific rules come first.
THEMES = [
    (r"ExileCon|Grandmaster|Hall of Grandmasters|PvP|Championship", "hall_of_grandmasters"),
    (r"Izaro|Labyrinth|Aspirant|Ascendant|\bEmperor\b|Goddess of Justice", "labyrinth"),
    (r"Awakener|Sirus|Storm Herald|Stormcaller|Orion", "sirus"),
    (r"Conqueror|Baran|Veritania|Al-Hezmin|Drox|Ivory Watchstone|Crusader|Redeemer|Warlord|Hunter\b", "conquerors"),
    (r"Maven|Astrolabe|Echoes of|Challenger|Witness|Crucible Invite", "maven_crucible"),
    (r"Shaper|Shaped|Cosmic|Celestial|Astral|Nebula|Galaxy|Starlight|Stargazer|Constellation", "shaper"),
    (r"Elder|Darkseer|\bVoid\b|Voidborn|Voidstone|Abyssal Void|Umbral|Shadowstalker", "elder"),
    (r"Eater|Tangle|Infinite Hunger|Seething|Tentacle|Eldritch|Hungering", "eater"),
    (r"Exarch|Searing|Cleansing|Polaric|Black Star|Annihilation|Pyromancer|Brimstone|Scorch|Cinder|Cremat|Sunfire|Flamecaller", "exarch"),
    (r"Atziri|\bVaal\b|Bloodletting|Sacrificial|Soulstealer", "atziri"),
    (r"Kitava|Cannibal|Sinister|Ravenous", "kitava"),
    (r"Guardian|Minotaur|Phoenix|Hydra|Chimera|Shaper Guardian", "guardians"),
    (r"Legion|Timeless|Karui|Maraketh|\bTemplar\b|Eternal Empire|Vaal General", "legion"),
    (r"Breach|\bXoph|\bTul\b|\bEsh\b|\bUul|Chayula", "breach"),
    (r"Abyss|Abyssal|Stygian|Lich\b|Ulaman|Amanamu", "abyss"),
    (r"Delve|Azurite|\bNiko\b|\bAul\b|Sulphite|Fossil|Resonat|Crystal King|Automaton|Subterranean|Obsidian", "delve"),
    (r"Heist|Thief|Smuggler|Rogue Harbour|Locker|Grand Heist|Blueprint|Replica|Bandit|Burglar|Clockwork Vault|Infiltrator|Disguise|Assassin|Spymaster|Steampunk|Tinkerer", "heist"),
    (r"Harvest|Oshabi|Sacred Grove|Lifeforce|Wildwood Harvest|Blossom|Verdant|Flora|Botanical|Bloom|Spring\b|Autumn\b|Thorn", "harvest"),
    (r"Betrayal|Syndicate|Catarina|\bJun\b|Mastermind|Necromanc|Undead|Cryptkeeper|Graveyard|Wraith|Phantom|Ghostflame|Reaper|Soul\b", "betrayal"),
    (r"Blight|Cassia|Sister|Fungal|Spore|Mycelial|Plague|Pestilence|Blighted", "blight"),
    (r"Delirium|Kosis|Omniphobia|Simulacrum|Nightmare|Dementia|Madcap|Insanity|Spectre", "delirium"),
    (r"Bestiary|Einhar|Beast|Menagerie|Saqawal|Farrul|Craiceann|Fenumus|\bWolf|\bTiger|\bCat\b|\bPanther|\bBear\b|\bDragon|\bSpider|\bScorpion|\bStag|\bRaven|\bOwl|\bFox\b|\bHound|\bLion", "bestiary"),
    (r"Incursion|\bAlva\b|Atzoatl|Temple of|Architect|Chronomanc|Timekeeper", "incursion"),
    (r"Synthesis|Venarius|Cortex|Synthes|Fractal|Memory|Altered|Augmented", "synthesis"),
    (r"Expedition|\bRog\b|Tujen|Gwennen|Dannig|Olroth|Medved|Vorana|Uhtred|Logbook|Runic", "expedition"),
    (r"Kalguur|Kingsmarch|Settlers|Runesmith|Black Knight|Sasan|Valerius|Corsair|Pirate|Sovereign|Admiral|Captain|Nautical|Sailor|Ship\b|Fleet", "settlers"),
    (r"Ancestral|Ancestor|Tattoo|Hinekora|Tukohama|Valako|Ngamahu|Rongokurai|Ramako|Arohongui|Tawhoa|Chieftain", "ancestral"),
    (r"Ritual|Tribal|K'Tash|\bMaata|King in the Mists|Voodoo|Cultist|Occult|Witch|Pagan|Bloodmoon", "ritual"),
    (r"Ultimatum|Trialmaster|Chaos Trial|Gladiator|\bTrial\b|Demon|Blood|Gore|Crimson|Carnage", "ultimatum"),
    (r"Sanctum|Lycia|\bDivine\b|Seraph|Angel|Radiant|Templar|Paladin|Aureus|Divinia|Salvation|Reliquary|Sacred|Holy|Golden|Sunspire|Sunpriest", "sanctum"),
    (r"Affliction|Wildwood|Azmeri|Wisp|Tuber", "azmeri"),
    (r"Necropolis|Allflame|Grave\b|Coffin", "necropolis"),
    (r"Crucible|Forge of the Titans|Titan\b|Forged|Vulcan|Furnace", "crucible"),
    (r"Frozen Lake", "frozen"),
    (r"Kalandra|Reflection|\bLake\b|Mirrored", "kalandra"),
    (r"Mirage|Faridun|Saresh|Djinn|Afarud", "mirage"),
    (r"Phrecia|Hellscape|Idol", "phrecia"),
    (r"Deepwater|Fairgraves|Kraken|Drowned|Siren|Tidal|Abyssal Sea|Leviathan", "deepwater"),
    (r"Harbinger", "harbinger"),
    (r"Mercenar|Ronin|Samurai|Outlaw|Vanguard", "mercenaries"),
    (r"\bExile\b", "rogueexiles"),
    (r"Mystery Box|Scroll|Fireworks|Potion|Tracking", "strongboxes"),
]

# The words after which a set's name ends
SLOT_WORDS = r"\b(Helmet|Hood|Hat|Mask|Crown|Brimmed Hat|Boots|Gloves|Gauntlets?|Body Armour|Armour|Cloak|Wings|Back Attachment|Portal Effect|Portal|Weapon Effect|Weapon Skin|Footprints Effect|Footprints|Character Effect|Pet|Portrait Frame|Portrait|Shield|Quiver|Apparition|Map Device|Hideout|Stash|Guild Stash|Challenger Trophy|Effect|Skin|Attachment|Decoration|Totem|Crest|Aura|Sigil)\b.*$"

CATEGORY = {r[0]: r[2] for r in db.execute("select _row, Id, Name from MicrotransactionCategory")}
gs = {h: c for h, c in db.execute("select HASH32, Category from MtxTypeGameSpecific")}
gs_rows = [h for (h,) in db.execute("select HASH32 from MtxTypeGameSpecific order by _row")]
free = set()
for gsrow, nonmaster in db.execute("select MtxTypeGameSpecific, IsNonMasterDoodad from HideoutDoodads"):
    if gsrow is not None and nonmaster == 0 and 0 <= gsrow < len(gs_rows):
        free.add(gs_rows[gsrow])

PACK_VALUE = 400
value = {}
for gsrow, a, b in db.execute("select MtxTypeGameSpecific, __col1, __col2 from MicrotransactionRecycleSalvageValues"):
    if gsrow is not None and 0 <= gsrow < len(gs_rows):
        value[gs_rows[gsrow]] = max(a or 0, b or 0)
tiered = set()
for (mtx,) in db.execute("select MTX from TieredMicrotransactions"):
    if mtx is not None:
        r = db.execute("select HASH32 from MtxTypes where _row = ?", (mtx,)).fetchone()
        if r: tiered.add(r[0])

def source_of(name, mid, category):
    text = f"{name} {mid}"
    for pattern, source in THEMES:
        if re.search(pattern, text, re.I):
            return source
    return None

def set_of(name):
    s = re.sub(SLOT_WORDS, "", name or "", flags=re.I).strip(" -'s")
    return s or name

def spread(key, pool):
    return pool[zlib.crc32(key.encode()) % len(pool)]

WEIGHT = {"Armour Skin": 6, "Helmet Skin": 8, "Gloves Skin": 8, "Boots Skin": 8, "Weapon Skin": 8, "Shield Skin": 8,
          "Weapon Effect": 6, "Weapon Added Effect": 6, "Pet": 5, "Portal": 7, "Character Effect": 6, "Hideout Item": 12,
          "Footprints": 7, "Apparition": 6, "Armour Attachment": 7, "Helmet Attachment": 8, "Skill Gem Effect": 10,
          "Social Frame": 12, "Consumable": 14, "Account": 2}
COPIES = {"Pet": 2, "Weapon Effect": 2, "Weapon Added Effect": 2}

out = []
skipped = {"free decoration": 0, "test row": 0, "dance": 0, "no name": 0, "duplicate unlock hideout": 0}
for row, mid, h, name in db.execute("select _row, Id, HASH32, Name from MtxTypes"):
    if h not in gs:
        continue
    cat = CATEGORY.get(gs[h], "Miscellaneous")
    if not name:
        skipped["no name"] += 1; continue
    if re.search(r"\[DNT\]|\bTest\b|UNUSED", name, re.I):
        skipped["test row"] += 1; continue
    if cat == "Dance":
        skipped["dance"] += 1; continue
    if mid.startswith("Metadata/Items/Account/UnlockHideout"):
        skipped["duplicate unlock hideout"] += 1; continue
    if h in free:
        skipped["free decoration"] += 1; continue
    entry = {"hash": h, "name": name, "kind": cat, "set": set_of(name)}
    v = value.get(h, 0)
    if h in tiered: v = max(v, 1000)
    if v == 0 and cat in ("Armour Skin", "Helmet Skin", "Gloves Skin", "Boots Skin", "Weapon Skin", "Shield Skin", "Armour Attachment", "Pet", "Portal", "Character Effect", "Weapon Effect"):
        v = PACK_VALUE
    entry["value"] = v
    if re.search(r"Invisible", name, re.I):
        entry["always"] = True
        entry["copies"] = 100
    else:
        src = source_of(name, mid, cat)
        if src is None:
            # Generic hideout decorations & curios without a stronger boss/league theme go to strongboxes!
            if cat in ("Hideout Item", "Consumable"):
                src = "strongboxes"
            else:
                src = spread(entry["set"], TILESETS)
        entry["source"] = src
        entry["weight"] = WEIGHT.get(cat, 8)
        if cat in COPIES:
            entry["copies"] = COPIES[cat]
    out.append(entry)

# Hideouts: bought (UnlockMtx) and found (Rarity > 0); skip [DNT] / Test rows
hideouts = []
for row, area, rarity, unlock in db.execute("select _row, HideoutArea, Rarity, UnlockMtx from Hideouts"):
    wa = db.execute("select Id, Name from WorldAreas where _row = ?", (area,)).fetchone()
    if not wa:
        continue
    if re.search(r"\[DNT\]|\bTest\b|UNUSED", wa[1], re.I):
        continue
    kind = "bought" if unlock is not None else "found" if rarity and rarity > 0 else None
    if kind is None:
        continue
    src = HIDEOUT_OVERRIDES.get(wa[0]) or source_of(wa[1], wa[0], "Hideout") or spread(wa[1], TILESETS)
    hideouts.append({"row": row, "name": wa[1], "kind": kind, "source": src, "weight": 3 if kind == "bought" else 4, "value": 600 if kind == "bought" else 150})

json.dump({
    "about": "Made by tools/make_cosmetics.py from the client's tables. Redistributed across main bosses, league mechanics, special arenas (Maven Crucible, Hall of Grandmasters, Labyrinth), strongboxes, and tilesets.",
    "sources": [
        dict(
            {"id": s[0], "label": s[1], "kind": s[2], "match": s[3]},
            **({"bossMatch": s[4]} if s[4] else {}),
            **({"fallback": FALLBACK[s[0]]} if s[0] in FALLBACK else {}),
        )
        for s in SOURCES
    ],
    "cosmetics": out,
    "hideouts": hideouts,
}, open(sys.argv[2], "w", encoding="utf-8"), indent=0, ensure_ascii=False)

from collections import Counter
print(len(out), "cosmetics,", len(hideouts), "hideouts; left out:", skipped)
c = Counter(e.get("source", "always") for e in out)
for k, cnt in sorted(c.items(), key=lambda x: -x[1]):
    print(f"  {k}: {cnt}")
print("Hideouts by kind:", Counter(h["kind"] for h in hideouts))
for h in hideouts:
    if h["source"] in ("hall_of_grandmasters", "maven_crucible", "labyrinth", "sanctum", "ritual", "ultimatum", "delirium", "harvest", "bestiary", "delve", "settlers"):
        print(f"  HO -> {h['source']}: {h['name']}")
