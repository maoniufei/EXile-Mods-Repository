using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;
using LocalExile.Mods.DynamicWeather;

/// <summary>
/// Dynamic Weather & Time: rolls coherent per-instance time-of-day lighting (.env), global weather (.env), and
/// optional attached particle weather emitters (.ao) with indoor/outdoor, biome climate, and hot/cold vibe rules.
/// Compatible with both upstream LocalExile and modded forks using only standard Game/Modding APIs.
/// </summary>
public sealed class DynamicWeatherMod : IMod
{
    const string LayerKey = "dynamicweather";
    const int AoCellSize = 36;
    const int AoCellRadius = 2;
    const double AoUpdateIntervalSeconds = 0.4;

    [Flags]
    public enum VibeTag
    {
        None = 0,
        Indoor = 1 << 0,
        Outdoor = 1 << 1,
        Cold = 1 << 2,
        Hot = 1 << 3,
        Normal = 1 << 4,
        Wild = 1 << 5,
        Relaxing = 1 << 6,
    }

    public enum TimeBucket { Day, DawnDusk, Night, SpecialHue }
    public enum BiomeClimate { Neutral, Hot, Cold }

    public sealed record Settings(
        bool Enabled = true,
        DefaultAreaSettings? DefaultArea = null,
        WhereSettings? Where = null,
        TimeOfDaySettings? TimeOfDay = null,
        WeatherSettings? Weather = null,
        AoParticleSettings? AoParticles = null,
        CoherenceSettings? Coherence = null,
        VibeSettings? Vibes = null,
        PresentationSettings? Presentation = null,
        KeybindSettings? Keybinds = null);

    public sealed record DefaultAreaSettings(bool Enabled = true, int ChancePct = 35);
    public sealed record WhereSettings(bool Maps = true, bool Campaign = true, bool Towns = false, bool Hideouts = false);
    public sealed record TimeOfDaySettings(bool Enabled = true, int ChancePct = 65, int DayWeight = 35, int DawnDuskWeight = 35, int NightWeight = 18, int SpecialHueWeight = 12);
    public sealed record WeatherSettings(bool Enabled = true, int ChancePct = 45, bool OverlaysOnly = true);
    public sealed record AoParticleSettings(bool Enabled = true, string Mode = "stack", int ChancePct = 45, int ScalePct = 100);
    public sealed record CoherenceSettings(bool EnforceIndoorOutdoor = true, bool EnforceBiomeClimate = true, bool EnforceLayerCompatibility = true);
    public sealed record VibeSettings(
        bool RelaxingOnly = false,
        bool AllowNormal = true, int NormalWeight = 100,
        bool AllowRelaxing = true, int RelaxingWeight = 100,
        bool AllowCold = true, int ColdWeight = 80,
        bool AllowHot = true, int HotWeight = 80,
        bool AllowWild = true, int WildWeight = 25);
    public sealed record PresentationSettings(int TransitionSeconds = 2, bool AnnounceInChat = false, bool Commands = true);
    public sealed record KeybindSettings(string Toggle = "Ctrl+Shift+W");

    public sealed record EnvPreset(string Key, string Name, string EnvId, ushort Row, TimeBucket? Bucket, bool IsOverlay, VibeTag Tags, int WeightPct = 100, bool ReplacesLighting = false);
    public sealed record AoPreset(string Key, string Name, string AoPath, VibeTag Tags, bool PlayDefaultAnim = false, string? CleanAoPath = null);
    public sealed record AreaProfile(string Id, string Name, bool IsTown, bool IsHideout, bool IsMapArea, bool IsIndoor, BiomeClimate Climate);

    public sealed class InstanceRoll
    {
        public readonly object Gate = new();
        public int Version;
        public bool Evaluated;
        public bool KeptDefault;
        public EnvPreset? Time;
        public EnvPreset? Weather;
        public AoPreset? Ao;
        public bool EnvironmentsApplied;
        public ushort[] ActiveEnvRows = [];
    }

    sealed class PlayerVisualState
    {
        public GameArea? Area;
        public int RollVersion = -1;
        public readonly Dictionary<(int Cx, int Cy), uint> ActiveAoCells = [];
        public int LastCellX = int.MinValue;
        public int LastCellY = int.MinValue;
        public double NextAoCheckAt;
        public string? ActiveAoPath;
    }

    sealed class UnloadCleanup(DynamicWeatherMod owner) : IDisposable
    {
        public void Dispose() => owner.CleanupAllPlayers();
    }

    IModContext? _context;
    Action<string> _log = _ => { };
    Settings _s = new();
    readonly DynamicWeatherBridge _bridge = new();
    readonly object _presetGate = new();
    readonly List<CustomWeatherPreset> _customPresets = [];
    long _stateRev;

    readonly List<EnvPreset> _timePresets = [];
    readonly List<EnvPreset> _weatherPresets = [];
    readonly List<AoPreset> _aoPresets = [];
    readonly Dictionary<string, AreaProfile> _areasById = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<ushort, AreaProfile> _areasByHash = [];

    static readonly ConditionalWeakTable<InstanceState, InstanceRoll> InstanceRolls = new();
    static readonly ConditionalWeakTable<Player, PlayerVisualState> PlayerStates = new();

    DefaultAreaSettings DefaultArea => _s.DefaultArea ?? new();
    WhereSettings Where => _s.Where ?? new();
    TimeOfDaySettings TimeOfDay => _s.TimeOfDay ?? new();
    WeatherSettings Weather => _s.Weather ?? new();
    AoParticleSettings AoParticles => _s.AoParticles ?? new();
    CoherenceSettings Coherence => _s.Coherence ?? new();
    VibeSettings Vibes => _s.Vibes ?? new();
    PresentationSettings Presentation => _s.Presentation ?? new();
    KeybindSettings Keybinds => _s.Keybinds ?? new();

    public void Load(IModContext mod)
    {
        _context = mod;
        _log = mod.Log;
        _s = mod.Settings<Settings>();
        if (!_s.Enabled)
        {
            _log("off");
            return;
        }

        BuildCatalog();
        BuildAreaProfiles();
        LoadCustomPresets();

        mod.Lifetime.Own(new UnloadCleanup(this));
        string id = mod.Manifest.Id;
        GameEvents.BeforeEnterMessages.Add(id, OnBeforeEnterMessages);
        GameEvents.PlayerEntered.Add(id, OnPlayerEntered);
        GameEvents.AreaTick.Add(id, GameEvents.Always(OnAreaTick));
        GameEvents.PlayerLeaving.Add(id, OnPlayerLeaving);
        Client.OnRuleset(id, Client.DefaultRulesetId, (channel, payload) =>
            _bridge.TryHandleRulesetAsync(channel, payload, HandleUiActionAsync, OnPluginReadyAsync));
        if (Presentation.Commands)
        {
            GameEvents.Command(id, "weather",
                "/weather [ui | presets | roll [force] | clear | list [filter] | set <key|none> | default <on|off|0-100> | aomode <stack|weather|off>]",
                Command);
        }

        _log($"loaded {_timePresets.Count} time/lighting preset(s), {_weatherPresets.Count} .env weather preset(s), {_aoPresets.Count} .ao particle preset(s), {_customPresets.Count} custom preset(s); "
            + $"defaultKeep={(DefaultArea.Enabled ? DefaultArea.ChancePct + "%" : "off")}, aoMode={(AoParticles.Enabled ? AoParticles.Mode : "off")}");
    }

    // ---- Catalog & Area Classification ----

    void BuildCatalog()
    {
        _timePresets.Clear();
        _weatherPresets.Clear();
        _aoPresets.Clear();

        var envRows = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in ClientTables.TableOrEmpty("Environments"))
        {
            if (row.TextOrNull("Id") is { Length: > 0 } eid)
                envRows.TryAdd(eid, (ushort)row.Index);
        }

        void AddTime(string key, string name, string envId, TimeBucket bucket, VibeTag tags, int weightPct = 100)
        {
            if (envRows.TryGetValue(envId, out ushort row))
                _timePresets.Add(new(key, name, envId, row, bucket, IsOverlay: false, tags, weightPct));
            else
                _log($"missing Environment '{envId}' for time preset '{key}'");
        }

        void AddWeather(string key, string name, string envId, bool isOverlay, VibeTag tags, int weightPct = 100, bool replacesLighting = false)
        {
            if (envRows.TryGetValue(envId, out ushort row))
                _weatherPresets.Add(new(key, name, envId, row, null, isOverlay, tags, weightPct, replacesLighting));
            else
                _log($"missing Environment '{envId}' for weather preset '{key}'");
        }

        // Day presets
        AddTime("clear_day", "Bright Coastal Day", "EndGameBeachStrand", TimeBucket.Day, VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing);
        AddTime("crisp_day", "Crisp Northern Day", "EndGameColdRiverDay", TimeBucket.Day, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddTime("meadow_day", "Warm Afternoon", "EndGameFields", TimeBucket.Day, VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing);
        AddTime("sunbaked_day", "Sunbaked Dunes", "EndGameDunes", TimeBucket.Day, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Normal);
        AddTime("bright_light", "Clear Soft Light", "HideoutLight", TimeBucket.Day, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing);
        AddTime("amber_light", "Warm Amber Light", "HideoutLight3", TimeBucket.Day, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Relaxing);

        // Dawn / Sunset / Evening presets
        AddTime("dawn", "Early Dawn", "1_3", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddTime("sunspire_sunset", "Golden Sunset (Sunspire)", "HideoutSunspire", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Relaxing);
        AddTime("solaris_twilight", "Solaris Amber Dusk", "HideoutTwilightTempleSolaris", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Relaxing);
        AddTime("lunaris_twilight", "Lunaris Blue Dusk", "HideoutTwilightTempleLunaris", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddTime("sarn_evening", "Sarn Evening", "3_1", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Normal);
        AddTime("volcanic_dusk", "Volcanic Ember Sky", "EndGameKaomVolcano", TimeBucket.DawnDusk, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);

        // Night / Dark presets
        AddTime("coastal_night", "Starry Night", "1_2", TimeBucket.Night, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal | VibeTag.Relaxing);
        AddTime("oasis_night", "Warm Desert Night", "EndGameOasisNight", TimeBucket.Night, VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing);
        AddTime("moonlit_night", "Moonlit Temple Night", "HideoutMoonTemple", TimeBucket.Night, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddTime("darkwood_dusk", "Deep Shadow Woods", "HideoutDarkwood", TimeBucket.Night, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal);
        AddTime("dim_interior", "Dim Candlelight", "HideoutDark", TimeBucket.Night, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal);

        // Special Hues (Eclipse / Celestial / Scourge)
        AddTime("lunaris_eclipse", "Lunaris Eclipse", "HideoutLunarisCelestial", TimeBucket.SpecialHue, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild);
        AddTime("solaris_eclipse", "Solaris Eclipse", "HideoutSolarisCelestial", TimeBucket.SpecialHue, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddTime("cosmic_atlas", "Cosmic Astral", "HideoutCosmicAtlas", TimeBucket.SpecialHue, VibeTag.Outdoor | VibeTag.Wild | VibeTag.Relaxing);
        AddTime("scourge_flesh", "Scourge Crimson Hue", "HellscapeFlesh", TimeBucket.SpecialHue, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild, weightPct: 35);
        AddTime("scourge_demon", "Scourge Hellscape Hue", "HellscapeDemon", TimeBucket.SpecialHue, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild, weightPct: 35);
        AddTime("scourge_pale", "Scourge Pale Mist Hue", "HellscapePale", TimeBucket.SpecialHue, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild, weightPct: 35);
        AddTime("scourge_twilight", "Scourge Dusk Hue", "HellscapeHideout", TimeBucket.SpecialHue, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild, weightPct: 35);

        // Global Weather (.env)
        AddWeather("thunderstorm", "Bismuth Thunderstorm", "BismuthOreStormEnv", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild);
        AddWeather("elemancer_storm", "Elemancer Storm", "KaruiHideoutStormEnv", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild);
        AddWeather("snowstorm", "Bismuth Snowfall", "BismuthOreSnowEnv", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal | VibeTag.Relaxing);
        AddWeather("elemancer_snow", "Elemancer Snow", "KaruiHideoutSnowEnv", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing);
        AddWeather("gentle_snow", "Quiet Snow", "HideoutBlankSnow", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing, replacesLighting: true);
        AddWeather("blizzard_ice", "Blizzard Ice Wind", "HideoutBlankIce", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild, replacesLighting: true);
        AddWeather("glacier_snow", "Glacier Snowfall", "HideoutIceberg", isOverlay: true, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal | VibeTag.Relaxing, replacesLighting: true);
        AddWeather("fire_heat", "Bismuth Fire Haze", "BismuthOreFireEnv", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddWeather("elemancer_fire", "Elemancer Fire", "KaruiHideoutFireEnv", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddWeather("volcanic_ash_wind", "Volcanic Ash & Wind", "HideoutBlankFire", isOverlay: true, VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild, replacesLighting: true);
        AddWeather("scourge_ash", "Scourge Falling Ashes", "HellscapeAshesFalling", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild, weightPct: 35);
        AddWeather("scourge_embers", "Scourge Embers", "HellscapeEmbersFalling", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild, weightPct: 35);
        AddWeather("scourge_blaze", "Scourge Blaze Embers", "HellscapeEmbersFalling2", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild, weightPct: 35);
        AddWeather("mist_wood", "Mistwood Fog", "HideoutMistWood", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing, replacesLighting: true);
        AddWeather("reflecting_mist", "Reflecting Mist", "EndGameEncounter_ReflectingMist", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing, replacesLighting: true);
        AddWeather("lake_mist", "Reflecting Lake Mist", "HideoutLake", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing, replacesLighting: true);
        AddWeather("dark_lake_mist", "Dark Reflecting Mist", "HideoutLakeEvil", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild, replacesLighting: true);
        AddWeather("delirium_fog", "Dense Fog", "LeagueAfflictionEncounter", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal | VibeTag.Wild);
        AddWeather("overcast_clouds", "Soft Overcast", "HideoutBlankClouds", isOverlay: true, VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing, replacesLighting: true);
        AddWeather("sand_haze", "Desert Sand Haze", "ExpeditionUndergroundSand", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Normal, replacesLighting: true);
        AddWeather("rain_overcast", "Graveyard Overcast", "EndGameGraveyard", isOverlay: false, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal, replacesLighting: true);
        AddWeather("coastal_rain", "Docks Overcast", "EndGameIndustrialDocks2", isOverlay: false, VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal, replacesLighting: true);
        AddWeather("demon_rain", "Blood Rain Storm", "3_18_3_demon_rain", isOverlay: false, VibeTag.Outdoor | VibeTag.Wild, replacesLighting: true);
        AddWeather("blood_ritual", "Blood Crimson Mist", "LeagueRitualPhysicalBlood", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild);
        AddWeather("lightning_ritual", "Lightning Tempest", "LeagueRitualLightning", isOverlay: true, VibeTag.Outdoor | VibeTag.Wild);
        AddWeather("ritual_fire", "Ritual Fire Embers", "LeagueRitualFire", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddWeather("ritual_cold", "Ritual Frost Flurries", "LeagueRitualCold", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild);
        AddWeather("breach_fire", "Breach Fire Storm", "LeagueBreachFire", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild);
        AddWeather("breach_cold", "Breach Frost Storm", "LeagueBreachCold", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild);
        AddWeather("breach_lightning", "Breach Lightning Storm", "LeagueBreachLightning", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild);
        AddWeather("breach_chaos", "Breach Chaos Storm", "LeagueBreachChaos", isOverlay: true, VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild);

        // Attached Ambient Particles (.ao)
        _aoPresets.Add(new("snowfall", "Snowfall", "Metadata/Effects/Environment/act1/vfx/snowfall.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("blizzard_snow", "Blizzard Snow", "Metadata/Effects/weather_attachments/act5/snow.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("elemancer_snow_ao", "Elemancer Snowfall", "Metadata/Effects/Microtransactions/Hideout/Weather_Control/snow/ao/weather_attachment.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing, PlayDefaultAnim: true, CleanAoPath: "Metadata/Effects/Mods/DynamicWeather/ao/elemancer_snow.ao"));
        _aoPresets.Add(new("snow_and_embers", "Windy Snow & Embers", "Metadata/Effects/weather_attachments/act5/windysnow_fireembers.ao", VibeTag.Outdoor | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("rain", "Rain", "Metadata/Terrain/Doodads/RuinedCity/Scepter_of_god/rainbalcony_withspash.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal));
        _aoPresets.Add(new("heavy_rain", "Heavy Rain", "Metadata/Effects/weather_attachments/rain/rain.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal));
        _aoPresets.Add(new("light_rain", "Light Rain", "Metadata/Effects/Environment/rain/lightweight/rain/rain_light.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("blood_rain", "Blood Rain", "Metadata/Terrain/Doodads/RuinedCity/Scepter_of_god/rainbalcony_withspash_blood.ao", VibeTag.Outdoor | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("ice_gale", "Ice Gale", "Metadata/Effects/weather_attachments/hideout_MTX/ice_MTX.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("fire_gale", "Fire Gale", "Metadata/Effects/weather_attachments/hideout_MTX/fire_MTX.ao", VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("elemancer_fire_ao", "Elemancer Fire Sparks", "Metadata/Effects/Microtransactions/Hideout/Weather_Control/fire/ao/weather_attachment.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild, PlayDefaultAnim: true, CleanAoPath: "Metadata/Effects/Mods/DynamicWeather/ao/elemancer_fire.ao"));
        _aoPresets.Add(new("wasteland_sandstorm", "Wasteland Sandstorm", "Metadata/Effects/weather_attachments/hideout_MTX/sand_MTX.ao", VibeTag.Outdoor | VibeTag.Hot | VibeTag.Normal | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("desert_wind", "Desert Ruins Wind", "Metadata/Effects/weather_attachments/league_expedition/wind_desertruins.ao", VibeTag.Outdoor | VibeTag.Hot | VibeTag.Normal, PlayDefaultAnim: true));
        _aoPresets.Add(new("automaton_lightning", "Automaton Lightning", "Metadata/Effects/weather_attachments/hideout_MTX/red_lightning_MTX.ao", VibeTag.Outdoor | VibeTag.Wild));
        _aoPresets.Add(new("elemancer_lightning_ao", "Elemancer Lightning", "Metadata/Effects/Microtransactions/Hideout/Weather_Control/lightning/ao/weather_attachment.ao", VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild, PlayDefaultAnim: true, CleanAoPath: "Metadata/Effects/Mods/DynamicWeather/ao/elemancer_lightning.ao"));
        _aoPresets.Add(new("wild_wind", "Wild Wind", "Metadata/Effects/Environment/hideout/frontier_wild/wild_feather_rain.ao", VibeTag.Outdoor | VibeTag.Normal | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("falling_leaves", "Falling Leaves", "Metadata/Effects/Environment/act2/vfx/leaves/leavesfalling_01.ao", VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("bramble_leaves", "Bramblefall Leaves", "Metadata/Effects/weather_attachments/maps/bramblefall/ao/leaf.ao", VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing, PlayDefaultAnim: true));
        _aoPresets.Add(new("blown_leaves", "Blown Leaves", "Metadata/Effects/Environment/act3/town/townwind.ao", VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("blown_grass", "Blown Grass", "Metadata/Terrain/Doodads/Beach/ledge_wind.ao", VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing));
        _aoPresets.Add(new("ghostly_fog", "Ghostly Fog", "Metadata/Terrain/Doodads/Beach/graveyard_fog.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Normal));
        _aoPresets.Add(new("water_fog", "Water Fog", "Metadata/Terrain/Doodads/Act4/Town/waterfog_town.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Relaxing));
        _aoPresets.Add(new("pit_smog", "Dense Ground Smog", "Metadata/Effects/weather_attachments/act4/pitfightsmog.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal));
        _aoPresets.Add(new("blood_fog", "Blood Fog", "Metadata/Terrain/Doodads/Act4/Belly/bloodfog_red.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("fetid_smog", "Fetid Smog", "Metadata/Terrain/Doodads/Beach/mudflat_ground_fog.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal, PlayDefaultAnim: true));
        _aoPresets.Add(new("glowing_embers", "Glowing Embers", "Metadata/Effects/Environment/act3/Crematorium/cremembers_hideout.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Relaxing));
        _aoPresets.Add(new("village_embers", "Village Embers", "Metadata/Effects/weather_attachments/act1/village/village_embers.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Relaxing, CleanAoPath: "Metadata/Effects/Mods/DynamicWeather/ao/village_embers.ao"));
        _aoPresets.Add(new("lava_glow", "Lava Glow", "Metadata/Terrain/Doodads/Mtx/lavahot_particles.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Normal));
        _aoPresets.Add(new("glow_worms", "Glow Worms", "Metadata/Terrain/Doodads/Cave/glowworms_01.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Relaxing));
        _aoPresets.Add(new("wisp_swarm", "Wisp Swarm", "Metadata/Effects/Environment/wisp_swarm.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Relaxing, PlayDefaultAnim: true));
        _aoPresets.Add(new("golden_sparkles", "Golden Sparkles", "Metadata/Effects/Environment/act1/merv_arena/gold_glow.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing, PlayDefaultAnim: true));
        _aoPresets.Add(new("madcap_spores", "Madcap Spores", "Metadata/Effects/Environment/hideout/darkwood_horseman/horseman_spores.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("huntsman_spores", "Huntsman Spores", "Metadata/Effects/Environment/hideout/darkwood_huntsman/huntsman_spores.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal | VibeTag.Relaxing, PlayDefaultAnim: true));
        _aoPresets.Add(new("affliction_dust", "Affliction Dust", "Metadata/Effects/weather_attachments/League_Azmeri/dust_weather_warden.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("demon_clouds", "Demon Clouds", "Metadata/Effects/Environment/hideout/angeldemon_demonic/demon_clouds.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild, PlayDefaultAnim: true, CleanAoPath: "Metadata/Effects/Mods/DynamicWeather/ao/demon_clouds.ao"));
        _aoPresets.Add(new("polaris_dark", "Dark Polaris", "Metadata/Effects/Environment/hideout/polaris_black/polaris_weather.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("polaris_light", "White Polaris", "Metadata/Effects/Environment/hideout/polaris_white/polaris_weather.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Relaxing, PlayDefaultAnim: true));
        _aoPresets.Add(new("corrupted_specks", "Corrupted Specks", "Metadata/Terrain/Doodads/vaal_sidearea_effects/airgrain.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild));
        _aoPresets.Add(new("wrangler_gold_rain", "Gold Rain", "Metadata/Effects/Environment/hideout/frontier_wrangler/Coins_S.ao", VibeTag.Outdoor | VibeTag.Wild, PlayDefaultAnim: true));
        _aoPresets.Add(new("breach_fire_ao", "Breach Fire Drift", "Metadata/Effects/weather_attachments/breach/fire.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Hot | VibeTag.Wild));
        _aoPresets.Add(new("breach_cold_ao", "Breach Frost Drift", "Metadata/Effects/weather_attachments/breach/cold.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Cold | VibeTag.Wild));
        _aoPresets.Add(new("breach_lightning_ao", "Breach Lightning Drift", "Metadata/Effects/weather_attachments/breach/lightning.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild));
        _aoPresets.Add(new("breach_chaos_ao", "Breach Chaos Drift", "Metadata/Effects/weather_attachments/breach/chaos.ao", VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Wild));
    }

    void BuildAreaProfiles()
    {
        _areasById.Clear();
        _areasByHash.Clear();

        var tagNames = new Dictionary<int, string>();
        foreach (var t in ClientTables.TableOrEmpty("Tags"))
            if (t.TextOrNull("Id") is { Length: > 0 } tid)
                tagNames[t.Index] = tid;

        foreach (var row in ClientTables.TableOrEmpty("WorldAreas"))
        {
            string? id = row.TextOrNull("Id");
            if (id is not { Length: > 0 }) continue;
            string name = row.TextOrNull("Name") ?? id;
            ushort hash = unchecked((ushort)row.Int("HASH16"));
            bool isTown = row.BoolOrNull("IsTown") == true;
            bool isHideout = row.BoolOrNull("IsHideout") == true;
            bool isMap = row.BoolOrNull("IsMapArea") == true;

            bool isIndoor = false;
            BiomeClimate climate = BiomeClimate.Neutral;
            foreach (int tagKey in row.Ints("Tags"))
            {
                if (!tagNames.TryGetValue(tagKey, out string? tag)) continue;
                if (tag is "indoors_area" or "cave_area" or "crypt_area" or "sewer_area" or "temple_of_decay_area" or "incursion_temple_area")
                    isIndoor = true;
                if (tag is "desert_area" or "desert_map_area" or "fire_area" or "fire_prison_area" or "kaom_area" or "einharsandleaper")
                    climate = BiomeClimate.Hot;
                else if (tag is "snow_area" or "snow_mountain_area")
                    climate = BiomeClimate.Cold;
            }

            if (climate == BiomeClimate.Neutral)
                climate = ClassifyClimateByName(id, name);

            var profile = new AreaProfile(id, name, isTown, isHideout, isMap, isIndoor, climate);
            _areasById.TryAdd(id, profile);
            _areasByHash.TryAdd(hash, profile);
        }
    }

    static BiomeClimate ClassifyClimateByName(string id, string name)
    {
        string blob = $"{id} {name}".ToLowerInvariant();
        if (ContainsAny(blob, "desert", "dunes", "oasis", "volcano", "caldera", "lava", "crematorium", "vastiri", "foothills", "ashen", "scorching"))
            return BiomeClimate.Hot;
        if (ContainsAny(blob, "glacier", "iceberg", "frozen", "tundra", "cold river", "arctic", "snow", "frost", "winter"))
            return BiomeClimate.Cold;
        return BiomeClimate.Neutral;
    }

    static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (string n in needles)
            if (haystack.Contains(n, StringComparison.Ordinal)) return true;
        return false;
    }

    AreaProfile ProfileFor(AreaLayout layout)
    {
        if (_areasById.TryGetValue(layout.Id, out var byId)) return byId;
        if (_areasByHash.TryGetValue(layout.Hash, out var byHash)) return byHash;
        bool town = layout.Id.Contains("town", StringComparison.OrdinalIgnoreCase);
        bool hideout = layout.Id.Contains("Hideout", StringComparison.OrdinalIgnoreCase);
        bool map = layout.Id.StartsWith("Map", StringComparison.OrdinalIgnoreCase) || layout.Id.StartsWith("EndGame", StringComparison.OrdinalIgnoreCase);
        return new(layout.Id, layout.Id, town, hideout, map, IsIndoor: false, ClassifyClimateByName(layout.Id, layout.Id));
    }

    bool AreaEligible(AreaProfile area) =>
        area.IsHideout ? Where.Hideouts
        : area.IsTown ? Where.Towns
        : area.IsMapArea ? Where.Maps
        : Where.Campaign;

    // ---- Coherent Tag Filtering & Rolling ----

    /// <summary>Public entry point for deterministic/randomized roll testing and instance rolling.</summary>
    public InstanceRoll RollForArea(AreaProfile area, Random rng, bool forceChange = false)
    {
        var roll = new InstanceRoll { Version = 1, Evaluated = true };
        var areaCustom = MatchingAreaPresets(area.Id);
        if (!forceChange && !AreaEligible(area) && areaCustom.Count == 0)
        {
            roll.KeptDefault = true;
            return roll;
        }
        if (!forceChange && DefaultArea.Enabled && DefaultArea.ChancePct > 0
            && (DefaultArea.ChancePct >= 100 || rng.Next(100) < DefaultArea.ChancePct))
        {
            roll.KeptDefault = true;
            return roll;
        }

        if (TryRollCustomPreset(areaCustom, area, rng, out var pickedCustom))
        {
            ApplyCustomPresetToRoll(pickedCustom, roll);
            return roll;
        }

        var globalCustom = MatchingGlobalPresets(area);
        if (TryRollCustomPreset(globalCustom, area, rng, out var pickedGlobal))
        {
            ApplyCustomPresetToRoll(pickedGlobal, roll);
            return roll;
        }

        VibeTag chosenTags = VibeTag.None;

        if (TimeOfDay.Enabled && (TimeOfDay.ChancePct >= 100 || rng.Next(100) < TimeOfDay.ChancePct))
        {
            roll.Time = PickWeighted(_timePresets, area, chosenTags, rng,
                p => TimeBucketWeight(p.Bucket), out int _);
            if (roll.Time is not null) chosenTags |= roll.Time.Tags;
        }

        bool countAoAsWeather = AoParticles.Enabled
            && string.Equals(AoParticles.Mode, "countAsWeather", StringComparison.OrdinalIgnoreCase);

        if (countAoAsWeather)
        {
            if (Weather.Enabled && (Weather.ChancePct >= 100 || rng.Next(100) < Weather.ChancePct))
            {
                var envPool = new List<(EnvPreset Preset, int Weight)>();
                foreach (var p in _weatherPresets)
                {
                    if (Weather.OverlaysOnly && !p.IsOverlay) continue;
                    int w = PresetWeight(p.Tags, area, chosenTags);
                    if (w <= 0) continue;
                    int weighted = Math.Max(1, (int)Math.Round(w * (p.WeightPct / 100.0)));
                    envPool.Add((p, weighted));
                }
                var aoPool = new List<(AoPreset Preset, int Weight)>();
                foreach (var p in _aoPresets)
                {
                    int w = PresetWeight(p.Tags, area, chosenTags);
                    if (w > 0) aoPool.Add((p, w));
                }
                if (envPool.Count > 0 && (aoPool.Count == 0 || rng.Next(2) == 0))
                    roll.Weather = PickFromWeightedList(envPool, rng);
                else if (aoPool.Count > 0)
                    roll.Ao = PickFromWeightedList(aoPool, rng);
            }
        }
        else
        {
            if (Weather.Enabled && (Weather.ChancePct >= 100 || rng.Next(100) < Weather.ChancePct))
            {
                roll.Weather = PickWeighted(_weatherPresets, area, chosenTags, rng,
                    p => Weather.OverlaysOnly && !p.IsOverlay ? 0 : 100, out int _);
                if (roll.Weather is not null) chosenTags |= roll.Weather.Tags;
            }
            if (AoParticles.Enabled && (AoParticles.ChancePct >= 100 || rng.Next(100) < AoParticles.ChancePct))
            {
                roll.Ao = PickWeighted(_aoPresets, area, chosenTags, rng, _ => 100, out int _);
            }
        }

        if (roll.Weather is { ReplacesLighting: true })
            roll.Time = null;

        roll.KeptDefault = roll.Time is null && roll.Weather is null && roll.Ao is null;
        return roll;
    }

    int TimeBucketWeight(TimeBucket? bucket) => bucket switch
    {
        TimeBucket.Day => Math.Max(0, TimeOfDay.DayWeight),
        TimeBucket.DawnDusk => Math.Max(0, TimeOfDay.DawnDuskWeight),
        TimeBucket.Night => Math.Max(0, TimeOfDay.NightWeight),
        TimeBucket.SpecialHue => Math.Max(0, TimeOfDay.SpecialHueWeight),
        _ => 100,
    };

    public int PresetWeight(VibeTag tags, AreaProfile area, VibeTag activeTags)
    {
        if (Coherence.EnforceIndoorOutdoor)
        {
            VibeTag need = area.IsIndoor ? VibeTag.Indoor : VibeTag.Outdoor;
            if ((tags & need) == 0) return 0;
        }
        if (Coherence.EnforceBiomeClimate)
        {
            if (area.Climate == BiomeClimate.Hot && (tags & VibeTag.Cold) != 0) return 0;
            if (area.Climate == BiomeClimate.Cold && (tags & VibeTag.Hot) != 0) return 0;
        }
        if (Coherence.EnforceLayerCompatibility)
        {
            if ((activeTags & VibeTag.Hot) != 0 && (tags & VibeTag.Cold) != 0) return 0;
            if ((activeTags & VibeTag.Cold) != 0 && (tags & VibeTag.Hot) != 0) return 0;
        }
        if ((tags & VibeTag.Wild) != 0 && (!Vibes.AllowWild || Vibes.WildWeight <= 0)) return 0;
        if (Vibes.RelaxingOnly && (tags & VibeTag.Relaxing) == 0) return 0;

        int maxWeight = 0;
        void Consider(bool allowed, VibeTag flag, int weight)
        {
            if (allowed && (tags & flag) != 0 && weight > maxWeight)
                maxWeight = weight;
        }
        Consider(Vibes.AllowNormal, VibeTag.Normal, Vibes.NormalWeight);
        Consider(Vibes.AllowRelaxing, VibeTag.Relaxing, Vibes.RelaxingWeight);
        Consider(Vibes.AllowCold, VibeTag.Cold, Vibes.ColdWeight);
        Consider(Vibes.AllowHot, VibeTag.Hot, Vibes.HotWeight);
        Consider(Vibes.AllowWild, VibeTag.Wild, Vibes.WildWeight);
        if ((tags & VibeTag.Wild) != 0 && maxWeight > 0)
            maxWeight = Math.Min(maxWeight, Vibes.WildWeight);
        if (maxWeight == 0 && (tags & (VibeTag.Normal | VibeTag.Relaxing | VibeTag.Cold | VibeTag.Hot | VibeTag.Wild)) == 0)
            maxWeight = Vibes.AllowNormal ? Math.Max(1, Vibes.NormalWeight) : 100;
        return maxWeight;
    }

    T? PickWeighted<T>(List<T> items, AreaProfile area, VibeTag activeTags, Random rng, Func<T, int> extraWeight, out int totalWeight) where T : class
    {
        totalWeight = 0;
        var candidates = new List<(T Item, int Weight)>();
        foreach (var item in items)
        {
            VibeTag tags = item switch
            {
                EnvPreset env => env.Tags,
                AoPreset ao => ao.Tags,
                _ => VibeTag.None,
            };
            int w = PresetWeight(tags, area, activeTags);
            if (w <= 0) continue;
            int ex = extraWeight(item);
            if (ex <= 0) continue;
            int scalePct = item is EnvPreset ep ? ep.WeightPct : 100;
            int combined = Math.Max(1, (int)Math.Round(w * (ex / 100.0) * (scalePct / 100.0)));
            candidates.Add((item, combined));
            totalWeight += combined;
        }
        return PickFromWeightedList(candidates, rng);
    }

    static T? PickFromWeightedList<T>(List<(T Item, int Weight)> candidates, Random rng) where T : class
    {
        if (candidates.Count == 0) return null;
        int total = 0;
        foreach (var (_, w) in candidates) total += w;
        if (total <= 0) return null;
        int roll = rng.Next(total);
        int cursor = 0;
        foreach (var (item, w) in candidates)
        {
            cursor += w;
            if (roll < cursor) return item;
        }
        return candidates[^1].Item;
    }

    // ---- Runtime Application & Cleanup ----

    IEnumerable<(string Log, byte[] Message)> OnBeforeEnterMessages(Player player)
    {
        if (!_s.Enabled || player.Closed || player.LeavingArea || player.Instance is not { } instance)
            return [];

        var roll = GetOrCreateInstanceRoll(instance, player.Layout);
        var entries = BuildEnvEntries(roll, immediate: true);
        if (roll.KeptDefault || entries.Length == 0)
            return [];

        AreaEnvironments.EnsureState(player, LayerKey, entries);
        lock (roll.Gate)
        {
            roll.EnvironmentsApplied = true;
            roll.ActiveEnvRows = [.. entries.Select(e => e.Row)];
        }
        return [($"0x00df dynamicweather ({DescribeRoll(roll)})", AreaEnvironments.BuildPacket(player))];
    }

    async Task OnPlayerEntered(Player player)
    {
        if (!_s.Enabled || player.Closed || player.LeavingArea || player.Instance is not { } instance)
            return;

        var roll = GetOrCreateInstanceRoll(instance, player.Layout);
        var pState = PlayerStates.GetOrCreateValue(player);
        pState.Area = player.Area;
        pState.RollVersion = roll.Version;
        pState.ActiveAoCells.Clear();
        pState.LastCellX = int.MinValue;
        pState.LastCellY = int.MinValue;
        pState.NextAoCheckAt = 0;
        pState.ActiveAoPath = null;

        if (!roll.KeptDefault && roll.Ao is not null)
            await SyncAoGridAsync(player, pState, roll, forceRebuild: true);

        if (Presentation.AnnounceInChat && !roll.KeptDefault && (roll.Time is not null || roll.Weather is not null || roll.Ao is not null))
            await Program.PlayerOf(player).Tell($"Weather: {DescribeRoll(roll)}");

        if (_bridge.HasPlugin(player) && Client.For(player) is { Connected: true } ch)
            await _bridge.SendStateSyncAsync(ch, BuildStateSync(player, instance, roll, openPanel: false));
    }

    async Task OnAreaTick(Player player, double dt)
    {
        if (!_s.Enabled || player.Closed || player.LeavingArea || player.Instance is not { } instance)
            return;

        var pState = PlayerStates.GetOrCreateValue(player);
        if (!ReferenceEquals(pState.Area, player.Area))
            return;

        double now = Game.AreaTime(player);
        if (now < pState.NextAoCheckAt)
            return;
        pState.NextAoCheckAt = now + AoUpdateIntervalSeconds;

        var roll = GetOrCreateInstanceRoll(instance, player.Layout);
        if (roll.KeptDefault || roll.Ao is null)
            return;

        await SyncAoGridAsync(player, pState, roll, forceRebuild: false);
    }

    Task OnPlayerLeaving(Player player, string _)
    {
        if (PlayerStates.TryGetValue(player, out var pState))
        {
            pState.ActiveAoCells.Clear();
            pState.ActiveAoPath = null;
            pState.LastCellX = int.MinValue;
            pState.LastCellY = int.MinValue;
            pState.Area = null;
        }
        return Task.CompletedTask;
    }

    InstanceRoll GetOrCreateInstanceRoll(InstanceState instance, AreaLayout layout)
    {
        var roll = InstanceRolls.GetOrCreateValue(instance);
        lock (roll.Gate)
        {
            if (roll.Evaluated) return roll;
            var profile = ProfileFor(layout);
            var rolled = RollForArea(profile, Random.Shared);
            roll.Version = rolled.Version;
            roll.Evaluated = true;
            roll.KeptDefault = rolled.KeptDefault;
            roll.Time = rolled.Time;
            roll.Weather = rolled.Weather;
            roll.Ao = rolled.Ao;
            return roll;
        }
    }

    async Task ApplyLiveAsync(Player player, PlayerVisualState pState, InstanceRoll roll, bool clearEnvironmentsIfEmpty, bool fastTransition = false)
    {
        var previousArea = pState.Area;
        pState.Area = player.Area;
        pState.RollVersion = roll.Version;

        if (ReferenceEquals(previousArea, player.Area))
            await ClearAoAsync(player, pState);
        else
        {
            pState.ActiveAoCells.Clear();
            pState.ActiveAoPath = null;
            pState.LastCellX = int.MinValue;
            pState.LastCellY = int.MinValue;
        }

        if (player.Closed || player.LeavingArea) return;

        float fadeSecs = fastTransition ? 0.35f : Math.Max(0.5f, Presentation.TransitionSeconds);
        var entries = BuildEnvEntries(roll, immediate: false, overrideSeconds: fastTransition ? 0.35f : null);
        ushort[] prevRows;
        ushort[] nextRows = [.. entries.Select(e => e.Row)];
        lock (roll.Gate)
        {
            prevRows = roll.ActiveEnvRows;
            roll.ActiveEnvRows = nextRows;
            roll.EnvironmentsApplied = entries.Length > 0;
        }

        var fadeOut = prevRows.Where(r => r != 0 && !nextRows.Contains(r)).Select(r => (r, -fadeSecs)).ToArray();

        if (entries.Length > 0)
            await AreaEnvironments.Update(player, LayerKey, entries, fadeOut.Length > 0 ? fadeOut : null, $"0x00df dynamicweather ({DescribeRoll(roll)})");
        else if (clearEnvironmentsIfEmpty || fadeOut.Length > 0)
            await AreaEnvironments.Clear(player, LayerKey, -fadeSecs, "0x00df dynamicweather clear", fallbackRows: prevRows);

        if (!roll.KeptDefault && roll.Ao is not null && !player.Closed && !player.LeavingArea)
            await SyncAoGridAsync(player, pState, roll, forceRebuild: true);
    }

    async Task ClearAoAsync(Player player, PlayerVisualState pState)
    {
        if (pState.ActiveAoCells.Count > 0 && !player.Closed && !player.LeavingArea)
        {
            foreach (uint objId in pState.ActiveAoCells.Values.ToArray())
            {
                if (player.Closed || player.LeavingArea) break;
                await Game.SendWorldRemoval(player, objId, $"0x02bd dynamicweather 0x{objId:x}");
            }
        }
        pState.ActiveAoCells.Clear();
        pState.ActiveAoPath = null;
        pState.LastCellX = int.MinValue;
        pState.LastCellY = int.MinValue;
    }

    async Task SyncAoGridAsync(Player player, PlayerVisualState pState, InstanceRoll roll, bool forceRebuild = false)
    {
        if (roll.KeptDefault || roll.Ao is not { } ao)
        {
            await ClearAoAsync(player, pState);
            return;
        }

        string aoPath = (_bridge.HasPlugin(player) && ao.CleanAoPath is { Length: > 0 }) ? ao.CleanAoPath : ao.AoPath;

        if (forceRebuild || !string.Equals(pState.ActiveAoPath, aoPath, StringComparison.Ordinal))
            await ClearAoAsync(player, pState);

        if (player.Closed || player.LeavingArea) return;

        var at = player.Walk.Position(Game.AreaTime(player));
        int gx = FloorDiv(at.X, AoCellSize);
        int gy = FloorDiv(at.Y, AoCellSize);
        if (!forceRebuild && gx == pState.LastCellX && gy == pState.LastCellY && pState.ActiveAoCells.Count > 0)
            return;

        var desired = new HashSet<(int Cx, int Cy)>();
        for (int dx = -AoCellRadius; dx <= AoCellRadius; dx++)
            for (int dy = -AoCellRadius; dy <= AoCellRadius; dy++)
                desired.Add((gx + dx, gy + dy));

        foreach (var kv in pState.ActiveAoCells.ToArray())
        {
            if (desired.Contains(kv.Key)) continue;
            pState.ActiveAoCells.Remove(kv.Key);
            if (!player.Closed && !player.LeavingArea)
                await Game.SendWorldRemoval(player, kv.Value, $"0x02bd dynamicweather 0x{kv.Value:x}");
        }

        float scale = Math.Clamp(AoParticles.ScalePct, 50, 250) / 100f;
        string layoutId = player.Layout.Id;
        foreach (var cell in desired)
        {
            if (player.Closed || player.LeavingArea) break;
            if (pState.ActiveAoCells.ContainsKey(cell)) continue;

            uint h = HashCell(layoutId, cell.Cx, cell.Cy);
            int jitterX = (int)(h % 13u) - 6;
            int jitterY = (int)((h >> 8) % 13u) - 6;
            int targetX = cell.Cx * AoCellSize + AoCellSize / 2 + jitterX;
            int targetY = cell.Cy * AoCellSize + AoCellSize / 2 + jitterY;
            if (!TryFindWalkableCell(player, targetX, targetY, out int wx, out int wy))
            {
                if (cell.Cx == gx && cell.Cy == gy)
                {
                    wx = at.X;
                    wy = at.Y;
                }
                else
                {
                    continue;
                }
            }

            float rot = ((h >> 16) & 0xFFFFu) / 65536f * (MathF.PI * 2f);
            uint objId = player.TakeObjectId();
            var effect = new EffectObject(wx, wy, aoPath)
            {
                Awake = true,
                Parent = 0,
                Rotation = rot,
                Scale = scale,
                AnimatedFlags = ao.PlayDefaultAnim ? (byte)0x09 : (byte)0,
                AnimationId = 0,
            };
            pState.ActiveAoCells[cell] = objId;
            await Game.SendWorldCreate(player, objId,
                () => InstanceEntities.CreateObject(objId, InstanceEntities.ObjectTypeHash(EffectObject.TypePath), effect.Blob()),
                $"0x02bb dynamicweather {ao.Key} ({cell.Cx},{cell.Cy}) 0x{objId:x}", wake: false, awaitBirth: false);
        }

        pState.LastCellX = gx;
        pState.LastCellY = gy;
        pState.ActiveAoPath = aoPath;
    }

    static int FloorDiv(int value, int divisor) =>
        value >= 0 ? value / divisor : (value - divisor + 1) / divisor;

    static uint HashCell(string layoutId, int cx, int cy)
    {
        uint h = 2166136261u;
        foreach (char ch in layoutId)
        {
            h ^= ch;
            h *= 16777619u;
        }
        h ^= unchecked((uint)cx);
        h *= 16777619u;
        h ^= unchecked((uint)cy);
        h *= 16777619u;
        return h;
    }

    static bool TryFindWalkableCell(Player player, int cx, int cy, out int wx, out int wy)
    {
        var walk = player.Walk;
        if (walk.Floor(cx, cy))
        {
            wx = cx;
            wy = cy;
            return true;
        }
        for (int r = 5; r <= 20; r += 5)
        {
            for (int dx = -r; dx <= r; dx += 5)
            {
                if (walk.Floor(cx + dx, cy - r)) { wx = cx + dx; wy = cy - r; return true; }
                if (walk.Floor(cx + dx, cy + r)) { wx = cx + dx; wy = cy + r; return true; }
            }
            for (int dy = -r + 5; dy <= r - 5; dy += 5)
            {
                if (walk.Floor(cx - r, cy + dy)) { wx = cx - r; wy = cy + dy; return true; }
                if (walk.Floor(cx + r, cy + dy)) { wx = cx + r; wy = cy + dy; return true; }
            }
        }
        wx = cx;
        wy = cy;
        return false;
    }

    (ushort Row, float Seconds)[] BuildEnvEntries(InstanceRoll roll, bool immediate, float? overrideSeconds = null)
    {
        float secs = overrideSeconds ?? (immediate ? 0.01f : Math.Clamp(Presentation.TransitionSeconds, 0, 15));
        var list = new List<(ushort Row, float Seconds)>(2);
        if (roll.Time is { } t) list.Add((t.Row, secs));
        if (roll.Weather is { } w) list.Add((w.Row, secs));
        return [.. list];
    }

    static string DescribeRoll(InstanceRoll roll)
    {
        if (roll.KeptDefault || (roll.Time is null && roll.Weather is null && roll.Ao is null))
            return "Area Default";
        var parts = new List<string>(3);
        if (roll.Time is not null) parts.Add($"Time: {roll.Time.Name}");
        if (roll.Weather is not null) parts.Add($"Weather: {roll.Weather.Name}");
        if (roll.Ao is not null) parts.Add($"Particles: {roll.Ao.Name}");
        return string.Join(" | ", parts);
    }

    void CleanupAllPlayers()
    {
        foreach (var (player, state) in PlayerStates)
        {
            var area = player.Area;
            uint[] aoIds = [.. state.ActiveAoCells.Values];
            state.ActiveAoCells.Clear();
            state.ActiveAoPath = null;
            state.LastCellX = int.MinValue;
            state.LastCellY = int.MinValue;
            state.RollVersion = -1;
            if (player.Closed || player.LeavingArea || player.Instance is null) continue;
            void ClearOne()
            {
                if (!player.Closed && !player.LeavingArea && ReferenceEquals(player.Area, area))
                {
                    foreach (uint aoId in aoIds)
                        _ = Game.SendWorldRemoval(player, aoId, $"0x02bd dynamicweather unload 0x{aoId:x}");
                }
                if (!player.Closed && !player.LeavingArea)
                    _ = AreaEnvironments.Clear(player, LayerKey, -1.0f, "0x00df dynamicweather unload");
            }
            if (area is null || area.Owned || !area.Driven) ClearOne();
            else area.Defer(_ => ClearOne());
        }
    }

    // ---- Custom Presets & LECE UI Bridge ----

    string PresetsFilePath() => Path.Combine("data", "mods", "dynamicweather", "custom_presets.json");

    List<CustomWeatherPreset> SnapshotPresets()
    {
        lock (_presetGate) return [.. _customPresets];
    }

    List<CustomWeatherPreset> MatchingAreaPresets(string areaId)
    {
        if (string.IsNullOrEmpty(areaId)) return [];
        lock (_presetGate)
        {
            return _customPresets.Where(p => p.Enabled
                && string.Equals(p.Scope, "area", StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.AreaId, areaId, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    List<CustomWeatherPreset> MatchingGlobalPresets(AreaProfile area)
    {
        lock (_presetGate)
        {
            var result = new List<CustomWeatherPreset>();
            foreach (var p in _customPresets)
            {
                if (!p.Enabled || !string.Equals(p.Scope, "global", StringComparison.OrdinalIgnoreCase)) continue;
                var tags = (VibeTag)p.Tags;
                if (tags != VibeTag.None && PresetWeight(tags, area, VibeTag.None) <= 0) continue;
                result.Add(p);
            }
            return result;
        }
    }

    static bool TryRollCustomPreset(List<CustomWeatherPreset> pool, AreaProfile area, Random rng, out CustomWeatherPreset picked)
    {
        picked = null!;
        if (pool.Count == 0) return false;
        int maxChance = 0;
        foreach (var p in pool)
            if (p.ChancePct > maxChance) maxChance = p.ChancePct;
        maxChance = Math.Clamp(maxChance, 0, 100);
        if (maxChance <= 0) return false;
        if (maxChance < 100 && rng.Next(100) >= maxChance) return false;

        var weighted = new List<(CustomWeatherPreset Item, int Weight)>(pool.Count);
        foreach (var p in pool)
        {
            int c = Math.Clamp(p.ChancePct, 0, 100);
            if (c <= 0) continue;
            int w = Math.Max(1, (int)Math.Round(Math.Max(1, p.Weight) * (c / 100.0)));
            weighted.Add((p, w));
        }
        var chosen = PickFromWeightedList(weighted, rng);
        if (chosen is null) return false;
        picked = chosen;
        return true;
    }

    void ApplyCustomPresetToRoll(CustomWeatherPreset preset, InstanceRoll roll)
    {
        roll.Time = string.IsNullOrEmpty(preset.TimeKey)
            ? null
            : _timePresets.FirstOrDefault(p => p.Key.Equals(preset.TimeKey, StringComparison.OrdinalIgnoreCase));
        roll.Weather = string.IsNullOrEmpty(preset.WeatherKey)
            ? null
            : _weatherPresets.FirstOrDefault(p => p.Key.Equals(preset.WeatherKey, StringComparison.OrdinalIgnoreCase));
        roll.Ao = string.IsNullOrEmpty(preset.AoKey)
            ? null
            : _aoPresets.FirstOrDefault(p => p.Key.Equals(preset.AoKey, StringComparison.OrdinalIgnoreCase));
        if (roll.Weather is { ReplacesLighting: true })
            roll.Time = null;

        roll.KeptDefault = roll.Time is null && roll.Weather is null && roll.Ao is null;
    }

    void LoadCustomPresets()
    {
        string path = PresetsFilePath();
        if (!File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
            var loaded = new List<CustomWeatherPreset>();
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.Object) continue;
                string id = el.TryGetProperty("id", out var idP) && idP.ValueKind == JsonValueKind.String ? (idP.GetString() ?? "") : "";
                string name = el.TryGetProperty("name", out var nP) && nP.ValueKind == JsonValueKind.String ? (nP.GetString() ?? "") : "";
                if (string.IsNullOrWhiteSpace(id)) id = Guid.NewGuid().ToString("N")[..8];
                if (string.IsNullOrWhiteSpace(name)) name = "Custom Preset";
                string scope = el.TryGetProperty("scope", out var scP) && scP.ValueKind == JsonValueKind.String ? (scP.GetString() ?? "global") : "global";
                string areaId = el.TryGetProperty("areaId", out var aP) && aP.ValueKind == JsonValueKind.String ? (aP.GetString() ?? "") : "";
                string areaName = el.TryGetProperty("areaName", out var anP) && anP.ValueKind == JsonValueKind.String ? (anP.GetString() ?? "") : "";
                string tKey = el.TryGetProperty("timeKey", out var tP) && tP.ValueKind == JsonValueKind.String ? (tP.GetString() ?? "") : "";
                string wKey = el.TryGetProperty("weatherKey", out var wP) && wP.ValueKind == JsonValueKind.String ? (wP.GetString() ?? "") : "";
                string aoKey = el.TryGetProperty("aoKey", out var aoP) && aoP.ValueKind == JsonValueKind.String ? (aoP.GetString() ?? "") : "";
                int tags = el.TryGetProperty("tags", out var tgP) && tgP.TryGetInt32(out int tg) ? tg : (int)(VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal);
                int chance = el.TryGetProperty("chancePct", out var cP) && cP.TryGetInt32(out int ch) ? Math.Clamp(ch, 0, 100) : 100;
                int weight = el.TryGetProperty("weight", out var wtP) && wtP.TryGetInt32(out int wt) ? Math.Clamp(wt, 1, 500) : 100;
                bool enabled = !el.TryGetProperty("enabled", out var enP) || enP.ValueKind != JsonValueKind.False;
                loaded.Add(new(id, name, scope, areaId, areaName, tKey, wKey, aoKey, tags, chance, weight, enabled));
            }
            lock (_presetGate)
            {
                _customPresets.Clear();
                _customPresets.AddRange(loaded);
            }
        }
        catch (Exception ex)
        {
            _log($"failed to load custom_presets.json: {ex.Message}");
        }
    }

    void SaveCustomPresets()
    {
        var snapshot = SnapshotPresets();
        string path = PresetsFilePath();
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
        using (var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartArray();
            foreach (var p in snapshot)
            {
                w.WriteStartObject();
                w.WriteString("id", p.Id);
                w.WriteString("name", p.Name);
                w.WriteString("scope", p.Scope);
                w.WriteString("areaId", p.AreaId);
                w.WriteString("areaName", p.AreaName);
                w.WriteString("timeKey", p.TimeKey);
                w.WriteString("weatherKey", p.WeatherKey);
                w.WriteString("aoKey", p.AoKey);
                w.WriteNumber("tags", p.Tags);
                w.WriteNumber("chancePct", p.ChancePct);
                w.WriteNumber("weight", p.Weight);
                w.WriteBoolean("enabled", p.Enabled);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        File.Move(tmp, path, overwrite: true);
    }

    WeatherStateSync BuildStateSync(Player player, InstanceState? instance, InstanceRoll? roll, bool openPanel)
    {
        var profile = ProfileFor(player.Layout);
        roll ??= instance is not null ? GetOrCreateInstanceRoll(instance, player.Layout) : null;
        return new WeatherStateSync(
            Rev: Interlocked.Increment(ref _stateRev),
            AreaId: profile.Id,
            AreaName: profile.Name,
            AreaIsIndoor: profile.IsIndoor,
            AreaClimate: profile.Climate.ToString(),
            ActiveTimeKey: roll?.Time?.Key ?? "",
            ActiveWeatherKey: roll?.Weather?.Key ?? "",
            ActiveAoKey: roll?.Ao?.Key ?? "",
            ActiveKeptDefault: roll?.KeptDefault ?? true,
            ActiveSummary: roll is null ? "None" : DescribeRoll(roll),
            OpenPanel: openPanel,
            Times: [.. _timePresets.Select(p => new WeatherPresetOption(p.Key, p.Name, (int)p.Tags))],
            Weathers: [.. _weatherPresets.Select(p => new WeatherPresetOption(p.Key, p.Name, (int)p.Tags))],
            Aos: [.. _aoPresets.Select(p => new WeatherPresetOption(p.Key, p.Name, (int)p.Tags))],
            Presets: SnapshotPresets(),
            ToggleKeybind: (Keybinds.Toggle ?? "Ctrl+Shift+W").Trim());
    }

    Task OnPluginReadyAsync(IClientChannel channel)
    {
        var player = channel.Player;
        if (player.Closed || player.LeavingArea) return Task.CompletedTask;
        return _bridge.SendStateSyncAsync(channel, BuildStateSync(player, player.Instance, null, openPanel: false));
    }

    async Task HandleUiActionAsync(IClientChannel channel, WeatherActionRequest req)
    {
        Player player = channel.Player;
        if (player.Closed || player.LeavingArea) return;

        if (string.Equals(req.Action, "sync", StringComparison.OrdinalIgnoreCase))
        {
            await _bridge.SendStateSyncAsync(channel, BuildStateSync(player, player.Instance, null, openPanel: false));
            return;
        }

        if (player.Instance is not { } instance)
        {
            await _bridge.SendToastAsync(channel, "Dynamic Weather", "No active area instance.", "warning");
            return;
        }

        var roll = InstanceRolls.GetOrCreateValue(instance);
        var pState = PlayerStates.GetOrCreateValue(player);

        switch (req.Action.ToLowerInvariant())
        {
            case "preview":
            {
                bool hadEnv;
                lock (roll.Gate)
                {
                    hadEnv = roll.EnvironmentsApplied;
                    roll.Version++;
                    roll.Evaluated = true;
                    roll.Time = string.IsNullOrEmpty(req.TimeKey) ? null : _timePresets.FirstOrDefault(p => p.Key.Equals(req.TimeKey, StringComparison.OrdinalIgnoreCase));
                    roll.Weather = string.IsNullOrEmpty(req.WeatherKey) ? null : _weatherPresets.FirstOrDefault(p => p.Key.Equals(req.WeatherKey, StringComparison.OrdinalIgnoreCase));
                    roll.Ao = string.IsNullOrEmpty(req.AoKey) ? null : _aoPresets.FirstOrDefault(p => p.Key.Equals(req.AoKey, StringComparison.OrdinalIgnoreCase));
                    if (roll.Weather is { ReplacesLighting: true })
            roll.Time = null;

        roll.KeptDefault = roll.Time is null && roll.Weather is null && roll.Ao is null;
                    roll.EnvironmentsApplied = false;
                }
                await ApplyLiveAsync(player, pState, roll, clearEnvironmentsIfEmpty: hadEnv && roll.KeptDefault || (hadEnv && roll.Time is null && roll.Weather is null), fastTransition: true);
                await _bridge.SendStateSyncAsync(channel, BuildStateSync(player, instance, roll, openPanel: false));
                break;
            }
            case "clear":
            {
                lock (roll.Gate)
                {
                    roll.Version++;
                    roll.Evaluated = true;
                    roll.KeptDefault = true;
                    roll.Time = null;
                    roll.Weather = null;
                    roll.Ao = null;
                    roll.EnvironmentsApplied = false;
                }
                await ApplyLiveAsync(player, pState, roll, clearEnvironmentsIfEmpty: true, fastTransition: true);
                await _bridge.SendStateSyncAsync(channel, BuildStateSync(player, instance, roll, openPanel: false));
                break;
            }
            case "roll":
            case "roll_force":
            {
                bool force = string.Equals(req.Action, "roll_force", StringComparison.OrdinalIgnoreCase);
                var profile = ProfileFor(player.Layout);
                var rolled = RollForArea(profile, Random.Shared, forceChange: force);
                bool hadEnv;
                lock (roll.Gate)
                {
                    hadEnv = roll.EnvironmentsApplied;
                    roll.Version++;
                    roll.Evaluated = true;
                    roll.KeptDefault = rolled.KeptDefault;
                    roll.Time = rolled.Time;
                    roll.Weather = rolled.Weather;
                    roll.Ao = rolled.Ao;
                    roll.EnvironmentsApplied = false;
                }
                await ApplyLiveAsync(player, pState, roll, clearEnvironmentsIfEmpty: hadEnv, fastTransition: true);
                await _bridge.SendStateSyncAsync(channel, BuildStateSync(player, instance, roll, openPanel: false));
                break;
            }
            case "apply_preset":
            {
                CustomWeatherPreset? found;
                lock (_presetGate)
                    found = _customPresets.FirstOrDefault(p => p.Id.Equals(req.PresetId ?? "", StringComparison.OrdinalIgnoreCase));
                if (found is null)
                {
                    await _bridge.SendToastAsync(channel, "Dynamic Weather", "Preset not found.", "warning");
                    return;
                }
                bool hadEnv;
                lock (roll.Gate)
                {
                    hadEnv = roll.EnvironmentsApplied;
                    roll.Version++;
                    roll.Evaluated = true;
                    ApplyCustomPresetToRoll(found, roll);
                    roll.EnvironmentsApplied = false;
                }
                await ApplyLiveAsync(player, pState, roll, clearEnvironmentsIfEmpty: hadEnv, fastTransition: true);
                await _bridge.SendStateSyncAsync(channel, BuildStateSync(player, instance, roll, openPanel: false));
                await _bridge.SendToastAsync(channel, "Dynamic Weather", $"Applied '{found.Name}'.");
                break;
            }
            case "save_preset":
            {
                if (req.Preset is not { } raw) return;
                string scope = string.Equals(raw.Scope, "area", StringComparison.OrdinalIgnoreCase) ? "area" : "global";
                string id = string.IsNullOrWhiteSpace(raw.Id) ? Guid.NewGuid().ToString("N")[..8] : raw.Id.Trim();
                string name = string.IsNullOrWhiteSpace(raw.Name) ? "Custom Weather" : raw.Name.Trim();
                var profile = ProfileFor(player.Layout);
                string areaId = scope == "area" ? (string.IsNullOrWhiteSpace(raw.AreaId) ? profile.Id : raw.AreaId.Trim()) : "";
                string areaName = scope == "area" ? (string.IsNullOrWhiteSpace(raw.AreaName) ? profile.Name : raw.AreaName.Trim()) : "";
                var saved = new CustomWeatherPreset(
                    Id: id,
                    Name: name,
                    Scope: scope,
                    AreaId: areaId,
                    AreaName: areaName,
                    TimeKey: raw.TimeKey ?? "",
                    WeatherKey: raw.WeatherKey ?? "",
                    AoKey: raw.AoKey ?? "",
                    Tags: raw.Tags == 0 ? (int)(VibeTag.Indoor | VibeTag.Outdoor | VibeTag.Normal) : raw.Tags,
                    ChancePct: Math.Clamp(raw.ChancePct, 0, 100),
                    Weight: Math.Clamp(raw.Weight, 1, 500),
                    Enabled: raw.Enabled);

                lock (_presetGate)
                {
                    int existing = _customPresets.FindIndex(p => p.Id.Equals(saved.Id, StringComparison.OrdinalIgnoreCase));
                    if (existing >= 0) _customPresets[existing] = saved;
                    else _customPresets.Add(saved);
                }
                SaveCustomPresets();
                await _bridge.SendStateSyncAsync(channel, BuildStateSync(player, instance, roll, openPanel: false));
                await _bridge.SendToastAsync(channel, "Dynamic Weather", $"Saved preset '{saved.Name}' ({saved.Scope}, {saved.ChancePct}%).");
                break;
            }
            case "delete_preset":
            {
                bool removed = false;
                lock (_presetGate)
                    removed = _customPresets.RemoveAll(p => p.Id.Equals(req.PresetId ?? "", StringComparison.OrdinalIgnoreCase)) > 0;
                if (removed) SaveCustomPresets();
                await _bridge.SendStateSyncAsync(channel, BuildStateSync(player, instance, roll, openPanel: false));
                if (removed) await _bridge.SendToastAsync(channel, "Dynamic Weather", "Deleted preset.");
                break;
            }
        }
    }

    // ---- /weather Command ----

    async Task Command(Player player, string[] args)
    {
        var chat = Program.PlayerOf(player);
        const string Usage = "/weather [ui | presets | roll [force] | clear | list [time|weather|ao|indoor|outdoor|cold|hot|normal|wild|relaxing] | set <key|none> | default <on|off|0-100> | aomode <stack|weather|off>]";

        if (args.Length == 0)
        {
            var profile = ProfileFor(player.Layout);
            var current = player.Instance is not null ? GetOrCreateInstanceRoll(player.Instance, player.Layout) : null;
            string tags = $"{(profile.IsIndoor ? "indoor" : "outdoor")}, {profile.Climate.ToString().ToLowerInvariant()}";
            string defStr = DefaultArea.Enabled ? $"{DefaultArea.ChancePct}%" : "off";
            string aoStr = AoParticles.Enabled ? $"{AoParticles.Mode} ({AoParticles.ChancePct}%)" : "off";
            await chat.Tell($"Dynamic Weather [{profile.Name} ({tags})]: {(current is null ? "none" : DescribeRoll(current))}. Default keep={defStr}, .ao={aoStr}, Custom presets={_customPresets.Count}. {Usage}");
            return;
        }

        string sub = args[0].ToLowerInvariant();
        if (sub is "ui" or "gui")
        {
            if (_bridge.HasPlugin(player) && Client.For(player) is { Connected: true } ch)
                await _bridge.SendStateSyncAsync(ch, BuildStateSync(player, player.Instance, null, openPanel: true));
            else
                await chat.Tell("Dynamic Weather Studio client UI requires LECE + dynamicweather.Client.dll (or press Ctrl+Shift+W once installed).");
            return;
        }

        if (sub == "presets")
        {
            var all = SnapshotPresets();
            if (all.Count == 0)
            {
                await chat.Tell("No custom presets saved yet. Open /weather ui (Ctrl+Shift+W) to create area or global presets.");
                return;
            }
            var lines = all.Take(20).Select(p => p.Scope == "area"
                ? $"[{p.Name}] Area={p.AreaName} ({p.ChancePct}%)"
                : $"[{p.Name}] Global ({p.ChancePct}%)");
            await chat.Tell($"Saved presets ({all.Count}): " + string.Join(", ", lines));
            return;
        }
        if (sub == "list")
        {
            string filter = args.Length > 1 ? args[1].ToLowerInvariant() : "";
            var names = new List<string>();
            bool includeTime = filter is "" or "time" or "indoor" or "outdoor" or "cold" or "hot" or "normal" or "wild" or "relaxing";
            bool includeWeather = filter is "" or "weather" or "env" or "indoor" or "outdoor" or "cold" or "hot" or "normal" or "wild" or "relaxing";
            bool includeAo = filter is "" or "ao" or "particles" or "indoor" or "outdoor" or "cold" or "hot" or "normal" or "wild" or "relaxing";

            bool MatchesTag(VibeTag t) => filter switch
            {
                "indoor" => (t & VibeTag.Indoor) != 0,
                "outdoor" => (t & VibeTag.Outdoor) != 0,
                "cold" => (t & VibeTag.Cold) != 0,
                "hot" => (t & VibeTag.Hot) != 0,
                "normal" => (t & VibeTag.Normal) != 0,
                "wild" => (t & VibeTag.Wild) != 0,
                "relaxing" => (t & VibeTag.Relaxing) != 0,
                "time" or "weather" or "env" or "ao" or "particles" or "" => true,
                _ => false,
            };

            if (includeTime && filter is not ("weather" or "env" or "ao" or "particles"))
                foreach (var p in _timePresets)
                    if (MatchesTag(p.Tags) || p.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        names.Add($"[time] {p.Key}");
            if (includeWeather && filter is not ("time" or "ao" or "particles"))
                foreach (var p in _weatherPresets)
                    if (MatchesTag(p.Tags) || p.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        names.Add($"[env] {p.Key}");
            if (includeAo && filter is not ("time" or "weather" or "env"))
                foreach (var p in _aoPresets)
                    if (MatchesTag(p.Tags) || p.Key.Contains(filter, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        names.Add($"[ao] {p.Key}");

            await chat.Tell($"Dynamic Weather ({names.Count} match(es)): " + string.Join(", ", names.Take(35)) + (names.Count > 35 ? " ..." : ""));
            return;
        }

        if (player.Instance is not { } instance)
        {
            await chat.Tell("No active instance.");
            return;
        }

        if (sub == "clear")
        {
            var roll = InstanceRolls.GetOrCreateValue(instance);
            lock (roll.Gate)
            {
                roll.Version++;
                roll.Evaluated = true;
                roll.KeptDefault = true;
                roll.Time = null;
                roll.Weather = null;
                roll.Ao = null;
                roll.EnvironmentsApplied = false;
            }
            await ApplyLiveAsync(player, PlayerStates.GetOrCreateValue(player), roll, clearEnvironmentsIfEmpty: true);
            await chat.Tell("Dynamic Weather: cleared to area default.");
            return;
        }

        if (sub == "roll")
        {
            bool force = args.Length > 1 && args[1].Equals("force", StringComparison.OrdinalIgnoreCase);
            var profile = ProfileFor(player.Layout);
            var rolled = RollForArea(profile, Random.Shared, forceChange: force);
            var roll = InstanceRolls.GetOrCreateValue(instance);
            bool hadEnv;
            lock (roll.Gate)
            {
                hadEnv = roll.EnvironmentsApplied;
                roll.Version++;
                roll.Evaluated = true;
                roll.KeptDefault = rolled.KeptDefault;
                roll.Time = rolled.Time;
                roll.Weather = rolled.Weather;
                roll.Ao = rolled.Ao;
                roll.EnvironmentsApplied = false;
            }
            await ApplyLiveAsync(player, PlayerStates.GetOrCreateValue(player), roll, clearEnvironmentsIfEmpty: hadEnv);
            await chat.Tell($"Dynamic Weather rolled: {DescribeRoll(roll)}");
            return;
        }

        if (sub == "set" && args.Length >= 2)
        {
            string target = string.Join(' ', args.Skip(1)).Trim();
            if (target.Equals("none", StringComparison.OrdinalIgnoreCase) || target.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                await Command(player, ["clear"]);
                return;
            }

            EnvPreset? matchedTime = _timePresets.FirstOrDefault(p => p.Key.Equals(target, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
            EnvPreset? matchedWeather = _weatherPresets.FirstOrDefault(p => p.Key.Equals(target, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(target, StringComparison.OrdinalIgnoreCase));
            AoPreset? matchedAo = _aoPresets.FirstOrDefault(p => p.Key.Equals(target, StringComparison.OrdinalIgnoreCase) || p.Name.Equals(target, StringComparison.OrdinalIgnoreCase));

            if (matchedTime is null && matchedWeather is null && matchedAo is null)
            {
                await chat.Tell($"Unknown preset '{target}'. Use /weather list.");
                return;
            }

            var roll = InstanceRolls.GetOrCreateValue(instance);
            lock (roll.Gate)
            {
                roll.Version++;
                roll.Evaluated = true;
                roll.KeptDefault = false;
                if (matchedTime is not null) roll.Time = matchedTime;
                if (matchedWeather is not null) roll.Weather = matchedWeather;
                if (matchedAo is not null) roll.Ao = matchedAo;
                roll.EnvironmentsApplied = false;
            }
            await ApplyLiveAsync(player, PlayerStates.GetOrCreateValue(player), roll, clearEnvironmentsIfEmpty: false);
            await chat.Tell($"Dynamic Weather set: {DescribeRoll(roll)}");
            return;
        }

        if (sub == "default" && args.Length >= 2 && _context is not null)
        {
            string val = args[1].ToLowerInvariant();
            DefaultAreaSettings updated = val switch
            {
                "on" => DefaultArea with { Enabled = true },
                "off" => DefaultArea with { Enabled = false },
                _ when int.TryParse(val, out int pct) => new(Enabled: pct > 0, ChancePct: Math.Clamp(pct, 0, 100)),
                _ => DefaultArea,
            };
            _context.SaveSettings(_s with { DefaultArea = updated });
            await chat.Tell($"Dynamic Weather default keep: {(updated.Enabled ? $"{updated.ChancePct}%" : "off")}");
            return;
        }

        if (sub == "aomode" && args.Length >= 2 && _context is not null)
        {
            string val = args[1].ToLowerInvariant();
            AoParticleSettings updated = val switch
            {
                "off" => AoParticles with { Enabled = false },
                "stack" => AoParticles with { Enabled = true, Mode = "stack" },
                "weather" or "countasweather" => AoParticles with { Enabled = true, Mode = "countAsWeather" },
                _ => AoParticles,
            };
            _context.SaveSettings(_s with { AoParticles = updated });
            await chat.Tell($"Dynamic Weather .ao mode: {(updated.Enabled ? updated.Mode : "off")}");
            return;
        }

        await chat.Tell(Usage);
    }
}
