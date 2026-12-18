using System.Text.Json.Serialization;

namespace LocalExile.UniqueEmporium;

/// <summary>
/// Wire constants and DTOs for the LECE HostRuleset (0xA0) NMOD channel between <c>uniqueemporium</c> server scripts
/// and <c>uniqueemporium.Client.dll</c> for The Ouroboros Wheel passive node picker.
/// </summary>
public static class OuroborosWheelProtocol
{
    public const string Channel = "uniqueemporium";
    public const string SystemChannel = "__host";
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";
    public const string PollType = "WheelPoll";
    public const string ActionType = "WheelAction";
    public const string StatePushType = "WheelStatePush";
    public const string MirrorPushType = "MirrorStatePush";
    public const string MonolithPushType = "MonolithStatePush";
    public const string GroundSymbolsPushType = "GroundSymbolsPush";
    public const int MaxSelectedNodes = 3;
}

public sealed record OuroborosNodeDto(
    ushort GraphId,
    string Name,
    string Kind,
    string Summary,
    bool Selected);

public sealed record OuroborosStateDto(
    bool Connected,
    bool Visible,
    bool WheelActive,
    string Filter,
    string Search,
    int Page,
    int TotalPages,
    int TotalMatches,
    string StatusText,
    List<OuroborosNodeDto> SelectedNodes,
    List<OuroborosNodeDto> Candidates,
    string? ToggleKeybind = null);

public sealed record OuroborosActionDto(
    string Kind,
    ushort GraphId = 0,
    string Filter = "notables",
    int Page = 0,
    string Search = "");

public sealed record MegalomaniaMirrorInfoDto(
    uint ItemId,
    int ActiveEchoes,
    int MaxEchoes,
    int ActiveTreeNotables,
    List<string> Lines,
    uint InventoryId = 0,
    int GridX = -1,
    int GridY = -1);

public sealed record MegalomaniaMirrorStateDto(
    List<MegalomaniaMirrorInfoDto> Jewels);

public sealed record MonolithInfoDto(
    uint ItemId,
    string Title,
    int ScalePct,
    int TransformedCount,
    List<string> Lines,
    uint InventoryId = 0,
    int GridX = -1,
    int GridY = -1);

public sealed record MonolithStateDto(
    List<MonolithInfoDto> Jewels);

public sealed record GroundSymbolItemDto(
    uint EntityId,
    string Name,
    int GridX,
    int GridY);

public sealed record GroundSymbolsStateDto(
    bool Enabled,
    List<GroundSymbolItemDto> Items);
