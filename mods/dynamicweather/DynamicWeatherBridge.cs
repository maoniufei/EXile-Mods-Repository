using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.DynamicWeather;

/// <summary>
/// Zero-dependency LECE <c>HostRuleset</c> (<c>0xA0</c>) <c>NMOD</c> envelope bridge for <c>dynamicweather</c>.
/// Uses <see cref="Utf8JsonWriter"/> and <see cref="JsonDocument"/> directly so <c>System.Text.Json</c> never caches
/// mod types across reloads and coexists cleanly with every other LECE mod.
/// </summary>
internal sealed class DynamicWeatherBridge
{
    public const byte HostRulesetId = Client.DefaultRulesetId;
    public const uint EnvelopeMagic = 0x4E4D4F44; // "NMOD"
    public const ushort ProtocolVersion = 1;
    public const string SystemChannel = "__host";
    public const string ModChannel = DynamicWeatherProtocol.ChannelName;
    public const string ClientHandshakeType = "ClientHandshake";
    public const string ServerHandshakeType = "ServerHandshake";
    const string GatewayBusDomainKey = "LocalExile.NativeMods.GatewayBus.v1";

    readonly ConditionalWeakTable<Player, ClientState> _clients = new();
    long _sequence;

    sealed class ClientState
    {
        public bool HasPlugin;
    }

    public bool HasPlugin(Player player) =>
        _clients.TryGetValue(player, out var state) && state.HasPlugin;

    public void Remove(Player player) => _clients.Remove(player);

    public async Task<bool> TryHandleRulesetAsync(
        IClientChannel channel,
        ReadOnlyMemory<byte> payload,
        Func<IClientChannel, WeatherActionRequest, Task> onAction,
        Func<IClientChannel, Task> onPluginReady)
    {
        if (!TryDecodeEnvelope(payload.Span, out string envChannel, out string messageType, out string payloadJson))
            return false;

        if (string.Equals(envChannel, SystemChannel, StringComparison.Ordinal)
            && string.Equals(messageType, ClientHandshakeType, StringComparison.Ordinal))
        {
            bool hasPlugin = ParseHasPlugin(payloadJson);
            if (hasPlugin)
                _clients.GetOrCreateValue(channel.Player).HasPlugin = true;

            if (!HasExternalGatewayBus())
            {
                await SendEnvelopeAsync(channel, SystemChannel, ServerHandshakeType, SerializeServerHandshakeJson(),
                    "dynamicweather: LECE ServerHandshake").ConfigureAwait(false);
            }

            if (hasPlugin)
                await onPluginReady(channel).ConfigureAwait(false);

            // Always return false so other LECE server mods also receive ClientHandshake.
            return false;
        }

        if (!string.Equals(envChannel, ModChannel, StringComparison.OrdinalIgnoreCase))
            return false;

        _clients.GetOrCreateValue(channel.Player).HasPlugin = true;

        if (string.Equals(messageType, DynamicWeatherProtocol.ActionRequestType, StringComparison.Ordinal))
        {
            var req = ReadActionRequest(payloadJson);
            if (req is not null)
                await onAction(channel, req).ConfigureAwait(false);
        }

        return true;
    }

    public Task SendStateSyncAsync(IClientChannel channel, WeatherStateSync state)
    {
        if (!channel.Connected || channel.Player.Closed || channel.Player.LeavingArea)
            return Task.CompletedTask;

        var buffer = new ArrayBufferWriter<byte>(8192);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("rev", state.Rev);
            w.WriteString("areaId", state.AreaId);
            w.WriteString("areaName", state.AreaName);
            w.WriteBoolean("areaIsIndoor", state.AreaIsIndoor);
            w.WriteString("areaClimate", state.AreaClimate);
            w.WriteString("activeTimeKey", state.ActiveTimeKey);
            w.WriteString("activeWeatherKey", state.ActiveWeatherKey);
            w.WriteString("activeAoKey", state.ActiveAoKey);
            w.WriteBoolean("activeKeptDefault", state.ActiveKeptDefault);
            w.WriteString("activeSummary", state.ActiveSummary);
            w.WriteBoolean("openPanel", state.OpenPanel);
            w.WriteString("toggleKeybind", state.ToggleKeybind);

            WriteOptions(w, "times", state.Times);
            WriteOptions(w, "weathers", state.Weathers);
            WriteOptions(w, "aos", state.Aos);

            w.WriteStartArray("presets");
            foreach (var p in state.Presets)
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
            w.WriteEndObject();
        }

        return SendEnvelopeAsync(
            channel,
            ModChannel,
            DynamicWeatherProtocol.StateSyncType,
            Encoding.UTF8.GetString(buffer.WrittenSpan),
            $"dynamicweather: state rev {state.Rev}");
    }

    public Task SendToastAsync(IClientChannel channel, string title, string message, string severity = "info")
    {
        if (!channel.Connected || channel.Player.Closed || channel.Player.LeavingArea)
            return Task.CompletedTask;

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("title", title);
            w.WriteString("message", message);
            w.WriteString("severity", severity);
            w.WriteEndObject();
        }

        return SendEnvelopeAsync(
            channel,
            ModChannel,
            DynamicWeatherProtocol.ToastNoticeType,
            Encoding.UTF8.GetString(buffer.WrittenSpan),
            $"dynamicweather: toast {title}");
    }

    static void WriteOptions(Utf8JsonWriter w, string name, List<WeatherPresetOption> options)
    {
        w.WriteStartArray(name);
        foreach (var o in options)
        {
            w.WriteStartObject();
            w.WriteString("key", o.Key);
            w.WriteString("name", o.Name);
            w.WriteNumber("tags", o.Tags);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    async Task SendEnvelopeAsync(IClientChannel channel, string envChannel, string messageType, string payloadJson, string logLabel)
    {
        if (!channel.Connected || channel.Player.Closed || channel.Player.LeavingArea) return;
        long seq = Interlocked.Increment(ref _sequence);
        byte[] packet = EncodeEnvelope(envChannel, messageType, payloadJson, seq);
        try
        {
            await channel.SendRuleset(HostRulesetId, packet, logLabel).ConfigureAwait(false);
        }
        catch
        {
            // Ignore transient send errors during disconnect or unload.
        }
    }

    static WeatherActionRequest? ReadActionRequest(string payloadJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string action = Str(root, "action");
            if (string.IsNullOrWhiteSpace(action)) return null;

            CustomWeatherPreset? preset = null;
            if (TryGetPropertyIgnoreCase(root, "preset", out var pEl) && pEl.ValueKind == JsonValueKind.Object)
            {
                preset = new CustomWeatherPreset(
                    Id: Str(pEl, "id"),
                    Name: Str(pEl, "name"),
                    Scope: Str(pEl, "scope"),
                    AreaId: Str(pEl, "areaId"),
                    AreaName: Str(pEl, "areaName"),
                    TimeKey: Str(pEl, "timeKey"),
                    WeatherKey: Str(pEl, "weatherKey"),
                    AoKey: Str(pEl, "aoKey"),
                    Tags: Int(pEl, "tags", 0),
                    ChancePct: Int(pEl, "chancePct", 100),
                    Weight: Int(pEl, "weight", 100),
                    Enabled: Bool(pEl, "enabled", true));
            }

            return new WeatherActionRequest(
                Action: action,
                PresetId: OptStr(root, "presetId"),
                TimeKey: OptStr(root, "timeKey"),
                WeatherKey: OptStr(root, "weatherKey"),
                AoKey: OptStr(root, "aoKey"),
                Preset: preset);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    static string Str(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : "";

    static string? OptStr(JsonElement obj, string name) =>
        TryGetPropertyIgnoreCase(obj, name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    static int Int(JsonElement obj, string name, int fallback) =>
        TryGetPropertyIgnoreCase(obj, name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v) ? v : fallback;

    static bool Bool(JsonElement obj, string name, bool fallback) =>
        TryGetPropertyIgnoreCase(obj, name, out var p) && (p.ValueKind == JsonValueKind.True || p.ValueKind == JsonValueKind.False)
            ? p.GetBoolean()
            : fallback;

    static bool HasExternalGatewayBus()
    {
        if (AppDomain.CurrentDomain.GetData(GatewayBusDomainKey) is not ConcurrentDictionary<string, object> state)
            return false;
        if (!state.TryGetValue("participants", out object? raw)
            || raw is not ConcurrentDictionary<string, object[]> participants)
            return false;
        return !participants.IsEmpty;
    }

    static bool ParseHasPlugin(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !TryGetPropertyIgnoreCase(doc.RootElement, "installedMods", out var mods)
                || mods.ValueKind != JsonValueKind.Array)
                return false;

            foreach (var entry in mods.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object
                    && TryGetPropertyIgnoreCase(entry, "id", out var idProp)
                    && idProp.ValueKind == JsonValueKind.String
                    && string.Equals(idProp.GetString(), DynamicWeatherProtocol.ModId, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
        }
        return false;
    }

    static string SerializeServerHandshakeJson()
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("serverVersion", "LocalExile-3.29.3d");
            w.WriteString("bridgeVersion", "1.3.0");
            w.WriteNumber("protocolVersion", ProtocolVersion);
            w.WriteNumber("hostRulesetId", HostRulesetId);
            w.WriteNumber("preferredTransport", 1);
            w.WriteStartArray("requiredMods");
            w.WriteEndArray();
            w.WriteStartArray("serverCapabilities");
            w.WriteStringValue(ModChannel);
            w.WriteEndArray();
            w.WriteNull("expectedContentRowMapDigest");
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    static byte[] EncodeEnvelope(string envChannel, string messageType, string payloadJson, long seq)
    {
        byte[] chanBytes = Encoding.UTF8.GetBytes(envChannel);
        byte[] typeBytes = Encoding.UTF8.GetBytes(messageType);
        byte[] jsonBytes = Encoding.UTF8.GetBytes(payloadJson);

        int total = 4 + 2 + 2 + chanBytes.Length + 2 + typeBytes.Length + 4 + jsonBytes.Length + 8;
        byte[] buf = new byte[total];
        Span<byte> span = buf.AsSpan();
        int offset = 0;

        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), EnvelopeMagic); offset += 4;
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), ProtocolVersion); offset += 2;

        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), (ushort)chanBytes.Length); offset += 2;
        chanBytes.CopyTo(span.Slice(offset, chanBytes.Length)); offset += chanBytes.Length;

        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), (ushort)typeBytes.Length); offset += 2;
        typeBytes.CopyTo(span.Slice(offset, typeBytes.Length)); offset += typeBytes.Length;

        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), (uint)jsonBytes.Length); offset += 4;
        jsonBytes.CopyTo(span.Slice(offset, jsonBytes.Length)); offset += jsonBytes.Length;

        BinaryPrimitives.WriteInt64BigEndian(span.Slice(offset, 8), seq);
        return buf;
    }

    static bool TryDecodeEnvelope(ReadOnlySpan<byte> data, out string envChannel, out string messageType, out string payloadJson)
    {
        envChannel = "";
        messageType = "";
        payloadJson = "";
        if (data.Length < 22) return false;

        int offset = 0;
        if (BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4)) != EnvelopeMagic)
            return false;
        offset += 4;

        // protocolVersion (u16 BE)
        offset += 2;

        ushort chanLen = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
        offset += 2;
        if (offset + chanLen + 2 > data.Length) return false;
        envChannel = Encoding.UTF8.GetString(data.Slice(offset, chanLen));
        offset += chanLen;

        ushort typeLen = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset, 2));
        offset += 2;
        if (offset + typeLen + 4 > data.Length) return false;
        messageType = Encoding.UTF8.GetString(data.Slice(offset, typeLen));
        offset += typeLen;

        uint payloadLen = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));
        offset += 4;
        if (offset + (long)payloadLen + 8 > data.Length) return false;
        payloadJson = Encoding.UTF8.GetString(data.Slice(offset, (int)payloadLen));
        return true;
    }
}
