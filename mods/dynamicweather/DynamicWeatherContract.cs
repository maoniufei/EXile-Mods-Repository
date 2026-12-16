namespace LocalExile.Mods.DynamicWeather;

/// <summary>Shared LECE HostRuleset wire contract between server and client halves of <c>dynamicweather</c>.</summary>
public static class DynamicWeatherProtocol
{
    public const string ModId = "dynamicweather";
    public const string ChannelName = "dynamicweather";

    public const string ActionRequestType = "ActionRequest";
    public const string StateSyncType = "StateSync";
    public const string ToastNoticeType = "ToastNotice";
}

/// <summary>Built-in preset metadata (Time, .env Weather, or .ao Particle).</summary>
public sealed record WeatherPresetOption(
    string Key,
    string Name,
    int Tags);

/// <summary>Saved area-specific or global custom weather preset.</summary>
public sealed record CustomWeatherPreset(
    string Id,
    string Name,
    string Scope,
    string AreaId,
    string AreaName,
    string TimeKey,
    string WeatherKey,
    string AoKey,
    int Tags,
    int ChancePct,
    int Weight,
    bool Enabled = true);

/// <summary>Client → Server action request over LECE <c>HostRuleset</c> (<c>0xA0</c>).</summary>
public sealed record WeatherActionRequest(
    string Action,
    string? PresetId = null,
    string? TimeKey = null,
    string? WeatherKey = null,
    string? AoKey = null,
    CustomWeatherPreset? Preset = null);

/// <summary>Server → Client state snapshot + catalog + saved presets.</summary>
public sealed record WeatherStateSync(
    long Rev,
    string AreaId,
    string AreaName,
    bool AreaIsIndoor,
    string AreaClimate,
    string ActiveTimeKey,
    string ActiveWeatherKey,
    string ActiveAoKey,
    bool ActiveKeptDefault,
    string ActiveSummary,
    bool OpenPanel,
    List<WeatherPresetOption> Times,
    List<WeatherPresetOption> Weathers,
    List<WeatherPresetOption> Aos,
    List<CustomWeatherPreset> Presets,
    string? ToggleKeybind = null);

/// <summary>Server → Client HUD toast notice.</summary>
public sealed record WeatherToastNotice(
    string Title,
    string Message,
    string Severity = "info");
