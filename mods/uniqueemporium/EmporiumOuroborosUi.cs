using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using LocalExile.UniqueEmporium;

public sealed partial class UniqueEmporiumMod
{
    static readonly ConcurrentDictionary<string, List<ushort>> OuroborosSelections = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, (bool Visible, string Filter, string Search, int Page)> OuroborosUiPrefs = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, IClientChannel> OuroborosChannels = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, bool> OuroborosPlugins = new(StringComparer.Ordinal);
    static readonly ConditionalWeakTable<Player, StrongBox<long>> LastGroundSymbolPollTick = new();
    static readonly JsonSerializerOptions JsonReadOptions = new() { PropertyNameCaseInsensitive = true };
    static long _nmodSeq;

    static void RegisterOuroborosUiHooks(string owner)
    {
        LoadOuroborosSelections();

        Client.OnRuleset(owner, Client.DefaultRulesetId, async (channel, payload) =>
        {
            if (!TryDecodeNmod(payload.Span, out string envChannel, out string messageType, out string json))
                return false;

            if (envChannel == OuroborosWheelProtocol.SystemChannel && messageType == OuroborosWheelProtocol.ClientHandshakeType)
            {
                bool hasPlugin = ParseHasPlugin(json);
                if (hasPlugin)
                {
                    OuroborosPlugins[channel.ConnectionId] = true;
                    OuroborosChannels[channel.ConnectionId] = channel;
                }

                if (!HasExternalGatewayBus())
                {
                    await SendNmodAsync(channel, OuroborosWheelProtocol.SystemChannel, OuroborosWheelProtocol.ServerHandshakeType, SerializeServerHandshakeJson());
                }

                if (hasPlugin)
                {
                    await PushOuroborosStateAsync(channel.Player, channel);
                    await PushMegalomaniaMirrorStateAsync(channel.Player, channel);
                    await PushMonolithStateAsync(channel.Player, channel);
                    await PushGroundSymbolsIfChangedAsync(channel.Player, channel, force: true);
                }
                return false; // Let other mods also observe handshake
            }

            if (!string.Equals(envChannel, OuroborosWheelProtocol.Channel, StringComparison.OrdinalIgnoreCase))
                return false;

            OuroborosPlugins[channel.ConnectionId] = true;
            OuroborosChannels[channel.ConnectionId] = channel;

            if (messageType == OuroborosWheelProtocol.PollType)
            {
                await PushOuroborosStateAsync(channel.Player, channel);
                await PushMegalomaniaMirrorStateAsync(channel.Player, channel);
                await PushMonolithStateAsync(channel.Player, channel);
                await PushGroundSymbolsIfChangedAsync(channel.Player, channel, force: true);
                return true;
            }

            if (messageType == OuroborosWheelProtocol.ActionType)
            {
                var action = JsonSerializer.Deserialize<OuroborosActionDto>(json, JsonReadOptions);
                if (action is not null)
                    await HandleOuroborosActionAsync(channel.Player, action, channel);
                return true;
            }

            return false;
        });

        GameEvents.PlayerEntered.Add(owner, async player =>
        {
            EnsureFiltersSyncedOnEnter();
            var ch = Client.For(player);
            if (ch.Connected && OuroborosPlugins.ContainsKey(ch.ConnectionId))
            {
                OuroborosChannels[ch.ConnectionId] = ch;
                await PushOuroborosStateAsync(player, ch);
                await PushMegalomaniaMirrorStateAsync(player, ch);
                await PushMonolithStateAsync(player, ch);
                await PushGroundSymbolsIfChangedAsync(player, ch, force: true);
            }
            if (IsOuroborosWheelActive(player) && GetOuroborosSelectedNodes(player).Count > 0)
            {
                await Task.Delay(250);
                if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
                await SendOuroborosPassivesAsync(player);
            }
        });

        GameEvents.AreaTick.Add(owner, GameEvents.Always(async (player, _) =>
        {
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
            var box = LastGroundSymbolPollTick.GetOrCreateValue(player);
            long now = Environment.TickCount64;
            if (now - box.Value < 250) return;
            box.Value = now;
            await PushGroundSymbolsIfChangedAsync(player);
        }));
    }

    internal static bool IsOuroborosWheelActive(Player player)
    {
        var tree = Program.Passives;
        var clusterAlloc = player.Character.ClusterPassives;
        foreach (var (_, entry) in ActiveJewels(player))
        {
            if (EmporiumNameOf(entry.Item) != Uniques.OuroborosWheel) continue;
            int slot = entry.X;
            if (ClusterJewelLayout.For(slot, entry.Item) is { } layout)
            {
                int allocCount = 0;
                foreach (var (offset, kind) in layout.ByOffset)
                {
                    ushort gid = (ushort)(layout.Base + offset);
                    if (!clusterAlloc.Contains(gid)) continue;
                    allocCount++;
                    if (kind == ClusterJewelLayout.Kind.Socket)
                        return true;
                }
                if (allocCount >= 4) return true;
            }
            // Fallback for sockets where ClusterJewelLayout has not measured shape
            var children = tree.ClusterSlots(slot);
            if (children.Count == 0) return true;
            foreach (int childCell in children)
            {
                if (tree.ClusterNodeForSlot(childCell) is { } endNode && clusterAlloc.Contains(endNode))
                    return true;
            }
            int allocCluster = children.Count(c => tree.ClusterNodeForSlot(c) is { } n && clusterAlloc.Contains(n));
            if (allocCluster >= 4) return true;
        }
        return false;
    }

    internal static IReadOnlyList<ushort> GetOuroborosSelectedNodes(Player player)
    {
        string charName = Program.CharacterName(player);
        if (string.IsNullOrEmpty(charName)) return [];
        if (OuroborosSelections.TryGetValue(charName, out var list))
            return [.. list];
        return [];
    }

    internal static async Task OpenOuroborosUiAsync(Player player)
    {
        string charName = Program.CharacterName(player);
        if (string.IsNullOrEmpty(charName)) return;
        var pref = OuroborosUiPrefs.GetOrAdd(charName, _ => (false, "notables", "", 0));
        OuroborosUiPrefs[charName] = (true, pref.Filter, pref.Search, pref.Page);

        var ch = Client.For(player);
        if (ch.Connected && OuroborosPlugins.ContainsKey(ch.ConnectionId))
        {
            await PushOuroborosStateAsync(player, ch);
        }
        else
        {
            Tell(player, "The Ouroboros Wheel: LECE client UI unavailable (install uniqueemporium.Client.dll); use '/emporium wheel add <name>' or '/emporium wheel list'.");
        }
    }

    internal static bool ToggleOuroborosNode(Player player, ushort graphId, out string message)
    {
        string charName = Program.CharacterName(player);
        if (string.IsNullOrEmpty(charName)) { message = "Character not ready."; return false; }

        var node = Program.Passives.Find(graphId);
        if (node is null || node.IsKeystone || node.IsAscendancy || node.IsJewelSocket || node.IsStart || node.IsMastery)
        {
            message = "The Ouroboros Wheel only allocates Small or Notable passive skills on the main tree.";
            return false;
        }

        var list = OuroborosSelections.GetOrAdd(charName, _ => []);
        bool active = IsOuroborosWheelActive(player);
        string activeTag = active ? "ACTIVE on tree" : "saved — allocate end jewel socket on The Ouroboros Wheel to activate";
        if (list.Contains(graphId))
        {
            list.Remove(graphId);
            SaveOuroborosSelections();
            player.Character.StatsChanged?.Invoke(StatInput.Passives);
            message = $"Removed '{node.Name}' from The Ouroboros Wheel ({list.Count}/{OuroborosWheelProtocol.MaxSelectedNodes}, {activeTag}).";
            return true;
        }

        if (list.Count >= OuroborosWheelProtocol.MaxSelectedNodes)
        {
            message = $"The Ouroboros Wheel already has {OuroborosWheelProtocol.MaxSelectedNodes} passives linked. Remove one first.";
            return false;
        }

        list.Add(graphId);
        SaveOuroborosSelections();
        player.Character.StatsChanged?.Invoke(StatInput.Passives);
        message = $"Linked '{node.Name}' via The Ouroboros Wheel ({list.Count}/{OuroborosWheelProtocol.MaxSelectedNodes}, {activeTag}).";
        return true;
    }

    internal static void ClearOuroborosNodes(Player player)
    {
        string charName = Program.CharacterName(player);
        if (string.IsNullOrEmpty(charName)) return;
        OuroborosSelections[charName] = [];
        SaveOuroborosSelections();
        player.Character.StatsChanged?.Invoke(StatInput.Passives);
    }

    internal static byte[] SpliceGrantedNodes(byte[] passivesPacket, IReadOnlyCollection<ushort> extraGranted)
    {
        if (extraGranted.Count == 0 || passivesPacket.Length < 14) return passivesPacket;
        if ((passivesPacket[11] & 0x02) != 0) return passivesPacket; // PassiveNoListsFlag

        int nodesCount = BinaryPrimitives.ReadUInt16BigEndian(passivesPacket.AsSpan(12, 2));
        int grantedCountOffset = 14 + nodesCount * 2;
        if (grantedCountOffset + 2 > passivesPacket.Length) return passivesPacket;

        int existingGrantedCount = BinaryPrimitives.ReadUInt16BigEndian(passivesPacket.AsSpan(grantedCountOffset, 2));
        int grantedListStart = grantedCountOffset + 2;
        int afterGrantedOffset = grantedListStart + existingGrantedCount * 2;
        if (afterGrantedOffset > passivesPacket.Length) return passivesPacket;

        var merged = new HashSet<ushort>();
        for (int i = 0; i < existingGrantedCount; i++)
            merged.Add(BinaryPrimitives.ReadUInt16LittleEndian(passivesPacket.AsSpan(grantedListStart + i * 2, 2)));
        foreach (ushort id in extraGranted)
            merged.Add(id);

        ushort[] sorted = [.. merged.Order()];
        int tailLen = passivesPacket.Length - afterGrantedOffset;
        byte[] result = new byte[grantedCountOffset + 2 + sorted.Length * 2 + tailLen];

        passivesPacket.AsSpan(0, grantedCountOffset).CopyTo(result);
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(grantedCountOffset, 2), checked((ushort)sorted.Length));
        for (int i = 0; i < sorted.Length; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(grantedListStart + i * 2, 2), sorted[i]);
        passivesPacket.AsSpan(afterGrantedOffset, tailLen).CopyTo(result.AsSpan(grantedListStart + sorted.Length * 2));
        return result;
    }

    internal static async Task SendOuroborosPassivesAsync(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        try
        {
            var allocated = new HashSet<ushort>(player.Character.Passives);
            var extra = IsOuroborosWheelActive(player)
                ? GetOuroborosSelectedNodes(player).Where(id => !allocated.Contains(id)).ToList()
                : [];
            byte[] baseMsg = Game.PassivesMessage(player).Bytes;
            byte[] bytes = extra.Count > 0 ? SpliceGrantedNodes(baseMsg, extra) : baseMsg;
            await Program.Send(player, bytes, "uniqueemporium: 0x0033 Ouroboros Wheel granted passives");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    internal static async Task RefreshOuroborosEffectsAsync(Player player)
    {
        player.Character.StatsChanged?.Invoke(StatInput.Passives);
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        try
        {
            await Game.SendCharacterStats(player, PlayerStatChange.Build);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        await SendOuroborosPassivesAsync(player);
    }

    static readonly ConcurrentDictionary<string, string> LastOuroborosTreeDigests = new(StringComparer.OrdinalIgnoreCase);

    internal static void NotifyOuroborosWheelActiveChanged(Player player)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        string charName = Program.CharacterName(player);
        if (string.IsNullOrEmpty(charName)) return;

        bool active = IsOuroborosWheelActive(player);
        var selected = GetOuroborosSelectedNodes(player);
        string sig = $"{(active ? 1 : 0)}:{player.Character.Passives.Count}:{player.Character.ClusterPassives.Count}:{string.Join(",", selected)}";
        if (LastOuroborosTreeDigests.TryGetValue(charName, out var prev) && string.Equals(prev, sig, StringComparison.Ordinal))
            return;

        LastOuroborosTreeDigests[charName] = sig;
        if (!active && selected.Count == 0 && prev is null) return;

        _ = Task.Run(async () =>
        {
            await Task.Delay(120);
            if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
            await SendOuroborosPassivesAsync(player);
            var ch = Client.For(player);
            if (ch.Connected && OuroborosPlugins.ContainsKey(ch.ConnectionId))
                await PushOuroborosStateAsync(player, ch);
        });
    }

    static async Task HandleOuroborosActionAsync(Player player, OuroborosActionDto action, IClientChannel channel)
    {
        string charName = Program.CharacterName(player);
        if (string.IsNullOrEmpty(charName)) return;
        var pref = OuroborosUiPrefs.GetOrAdd(charName, _ => (false, "notables", "", 0));
        bool refreshTree = false;

        switch ((action.Kind ?? "").ToLowerInvariant())
        {
            case "open":
                OuroborosUiPrefs[charName] = (true, pref.Filter, pref.Search, pref.Page);
                break;
            case "close":
                OuroborosUiPrefs[charName] = (false, pref.Filter, pref.Search, pref.Page);
                break;
            case "toggle_visible":
                OuroborosUiPrefs[charName] = (!pref.Visible, pref.Filter, pref.Search, pref.Page);
                break;
            case "filter":
                string rawFilter = (action.Filter ?? "").ToLowerInvariant();
                string nextFilter = rawFilter is "all" or "notables" or "small" or "selected" ? rawFilter : "notables";
                OuroborosUiPrefs[charName] = (true, nextFilter, pref.Search, 0);
                break;
            case "search":
                OuroborosUiPrefs[charName] = (true, pref.Filter, (action.Search ?? "").Trim(), 0);
                break;
            case "page":
                OuroborosUiPrefs[charName] = (true, pref.Filter, pref.Search, Math.Max(0, action.Page));
                break;
            case "toggle_node":
                refreshTree = ToggleOuroborosNode(player, action.GraphId, out string msg);
                Tell(player, msg);
                break;
            case "clear":
                ClearOuroborosNodes(player);
                OuroborosUiPrefs[charName] = (true, pref.Filter, pref.Search, pref.Page);
                refreshTree = true;
                Tell(player, "Cleared The Ouroboros Wheel linked passives.");
                break;
        }

        if (refreshTree)
            await RefreshOuroborosEffectsAsync(player);

        await PushOuroborosStateAsync(player, channel);
    }

    static async Task PushOuroborosStateAsync(Player player, IClientChannel channel)
    {
        string charName = Program.CharacterName(player);
        var pref = OuroborosUiPrefs.GetOrAdd(charName, _ => (false, "notables", "", 0));
        var selectedIds = OuroborosSelections.GetOrAdd(charName, _ => []);
        bool active = IsOuroborosWheelActive(player);

        var tree = Program.Passives;
        var selectedDtos = new List<OuroborosNodeDto>();
        foreach (ushort id in selectedIds)
        {
            if (tree.Find(id) is { } n)
                selectedDtos.Add(ToDto(n, true));
        }

        string[] searchTerms = string.IsNullOrWhiteSpace(pref.Search)
            ? []
            : pref.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var candidatesPool = BuildEligibleOuroborosNodes()
            .Where(n => pref.Filter switch
            {
                "all" => true,
                "selected" => selectedIds.Contains(n.GraphId),
                "small" => !n.IsNotable,
                _ => n.IsNotable,
            })
            .Where(n => MatchesSearchTerms(n, searchTerms))
            .ToList();

        const int pageSize = 12;
        int totalPages = Math.Max(1, (candidatesPool.Count + pageSize - 1) / pageSize);
        int page = Math.Clamp(pref.Page, 0, totalPages - 1);
        var pageItems = candidatesPool
            .Skip(page * pageSize)
            .Take(pageSize)
            .Select(n => ToDto(n, selectedIds.Contains(n.GraphId)))
            .ToList();

        string status = active
            ? $"Wheel Active ({selectedIds.Count}/{OuroborosWheelProtocol.MaxSelectedNodes} linked)"
            : $"Socket The Ouroboros Wheel & allocate end jewel socket ({selectedIds.Count}/{OuroborosWheelProtocol.MaxSelectedNodes} saved)";

        var state = new OuroborosStateDto(
            Connected: true,
            Visible: pref.Visible,
            WheelActive: active,
            Filter: pref.Filter,
            Search: pref.Search,
            Page: page,
            TotalPages: totalPages,
            TotalMatches: candidatesPool.Count,
            StatusText: status,
            SelectedNodes: selectedDtos,
            Candidates: pageItems,
            ToggleKeybind: (Settings.Keybinds?.OuroborosWheel ?? "Ctrl+Shift+O").Trim());

        await SendNmodAsync(channel, OuroborosWheelProtocol.Channel, OuroborosWheelProtocol.StatePushType, JsonSerializer.Serialize(state));
    }

    static bool MatchesSearchTerms(PassiveTree.Node n, string[] terms)
    {
        if (terms.Length == 0) return true;
        string kind = n.IsNotable ? "Notable" : "Small";
        string summary = FormatNodeSummary(n);
        for (int i = 0; i < terms.Length; i++)
        {
            string t = terms[i];
            if (!n.Name.Contains(t, StringComparison.OrdinalIgnoreCase)
                && !kind.Contains(t, StringComparison.OrdinalIgnoreCase)
                && !summary.Contains(t, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    static string FormatNodeSummary(PassiveTree.Node n) =>
        n.Stats.Count > 0
            ? string.Join(", ", n.Stats.Take(3).Select(s => FormatReadableStat(s.Key, s.Value)))
            : "Passive";

    static OuroborosNodeDto ToDto(PassiveTree.Node n, bool selected)
    {
        string kind = n.IsNotable ? "Notable" : "Small";
        return new OuroborosNodeDto(n.GraphId, n.Name, kind, FormatNodeSummary(n), selected);
    }

    static string StatLabel(uint statId) => Program.Stats.Name(statId) is { Length: > 0 } n ? n : $"Stat#{statId}";

    static readonly ConcurrentDictionary<string, string> LastMirrorDigests = new(StringComparer.Ordinal);

    internal static string FormatReadableStat(uint statId, int value)
    {
        string raw = StatLabel(statId).Replace("_+%", "%").Replace("_%", "%").Replace('_', ' ').Trim();
        if (raw.EndsWith('%'))
        {
            string body = raw.TrimEnd('%').Trim();
            return $"{value:+#;-#;0}% {body}";
        }
        return $"{value:+#;-#;0} {raw}";
    }

    internal static List<MegalomaniaMirrorInfoDto> BuildMegalomaniaMirrorDtos(Player player)
    {
        var inv = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        var tree = Program.Passives;
        var clusterAlloc = player.Character.ClusterPassives;
        var allocated = new HashSet<ushort>(player.Character.Passives);
        var result = new List<MegalomaniaMirrorInfoDto>();

        void InspectInventory(byte row)
        {
            foreach (var entry in inv.Items(row))
            {
                if (EmporiumNameOf(entry.Item) != Uniques.MegalomaniasMirror) continue;

                var (clusterNotables, treeNotables, allNotables) = ResolveMegalomaniaNotables(entry.Item, catalog, tree);
                bool socketActive = false;
                int fullTree = 0;
                int echoes = 0;

                if (row == PlayerInventories.PassiveJewels)
                {
                    int slot = entry.X;
                    socketActive = tree.JewelNodeForSlot(slot) is ushort jNode && allocated.Contains(jNode)
                        || (tree.ClusterNodeForSlot(slot) is ushort cNode && clusterAlloc.Contains(cNode));
                    if (socketActive)
                        (fullTree, echoes, _) = EvaluateMegalomaniaMirror(entry.Item, slot, clusterAlloc, catalog, tree);
                }

                var lines = new List<string>();
                if (allNotables.Count == 0)
                {
                    lines.Add("No notables rolled yet.");
                }
                else
                {
                    foreach (var n in allNotables)
                    {
                        bool isTree = treeNotables.Any(t => t.GraphId == n.GraphId);
                        string kindTag = isTree ? "Tree" : "Cluster";
                        string halfSummary = n.Stats.Count > 0
                            ? string.Join(", ", n.Stats.Select(s => FormatReadableStat(s.Key, ScaleHalfStat(s.Value))))
                            : "Special Effect";
                        lines.Add($"50% {n.Name} [{kindTag}]: {halfSummary}");
                    }
                    if (treeNotables.Count > 0)
                        lines.Add($"Tree Notables active on small nodes: {fullTree}/{treeNotables.Count} (100% power)");
                }

                uint invId = PlayerInventories.InventoryId(row);
                result.Add(new MegalomaniaMirrorInfoDto(entry.Id, echoes, 6, fullTree, lines, invId, entry.X, entry.Y));
            }
        }

        InspectInventory(PlayerInventories.PassiveJewels);
        InspectInventory(PlayerInventories.MainInventory);
        return result;
    }

    internal static async Task PushMegalomaniaMirrorStateAsync(Player player, IClientChannel? channel = null)
    {
        channel ??= Client.For(player);
        if (!channel.Connected || !OuroborosPlugins.ContainsKey(channel.ConnectionId)) return;

        var jewels = BuildMegalomaniaMirrorDtos(player);
        string payloadJson = JsonSerializer.Serialize(new MegalomaniaMirrorStateDto(jewels));
        LastMirrorDigests[channel.ConnectionId] = payloadJson;
        await SendNmodAsync(channel, OuroborosWheelProtocol.Channel, OuroborosWheelProtocol.MirrorPushType, payloadJson);
    }

    internal static void NotifyMegalomaniaMirrorChanged(Player player)
    {
        var ch = Client.For(player);
        if (!ch.Connected || !OuroborosPlugins.ContainsKey(ch.ConnectionId)) return;
        var jewels = BuildMegalomaniaMirrorDtos(player);
        string payloadJson = JsonSerializer.Serialize(new MegalomaniaMirrorStateDto(jewels));
        if (LastMirrorDigests.TryGetValue(ch.ConnectionId, out var prev) && string.Equals(prev, payloadJson, StringComparison.Ordinal))
            return;
        LastMirrorDigests[ch.ConnectionId] = payloadJson;
        _ = SendNmodAsync(ch, OuroborosWheelProtocol.Channel, OuroborosWheelProtocol.MirrorPushType, payloadJson);
    }

    static readonly ConcurrentDictionary<string, string> LastMonolithDigests = new(StringComparer.Ordinal);

    internal static List<MonolithInfoDto> BuildMonolithDtos(Player player)
    {
        var inv = Game.ItemsOf(player);
        var tree = Program.Passives;
        var allocated = new HashSet<ushort>(player.Character.Passives);
        var activeJewels = ActiveJewels(player).ToList();
        var claimedMinors = new HashSet<ushort>();
        var fracturedByItemId = EvaluateFracturedMonolith(player, activeJewels, allocated, tree, claimedMinors)
            .ToDictionary(x => x.ItemId, x => x.Transforms);
        var shatteredByItemId = EvaluateShatteredMonolith(player, activeJewels, allocated, tree, claimedMinors)
            .ToDictionary(x => x.ItemId, x => x.Transforms);

        var result = new List<MonolithInfoDto>();

        void InspectInventory(byte row)
        {
            foreach (var entry in inv.Items(row))
            {
                string? name = EmporiumNameOf(entry.Item);
                bool isFractured = name == Uniques.ShardFracturedMonolith;
                bool isShattered = name == Uniques.ShardShatteredMonolith;
                if (!isFractured && !isShattered) continue;

                string title = isFractured ? "Fractured Monolith" : "Shattered Monolith";
                int scalePct = isFractured ? 40 : 25;
                double scale = isFractured ? 0.40 : 0.25;
                var map = isFractured ? fracturedByItemId : shatteredByItemId;

                var lines = new List<string>();
                int transformedCount = 0;

                if (map.TryGetValue(entry.Id, out var transforms))
                {
                    transformedCount = transforms.Count;
                    if (transformedCount == 0)
                    {
                        lines.Add("No allocated Minor Passives in Large Radius (or no scalable Notable allocated yet).");
                    }
                    else
                    {
                        foreach (var grp in transforms.GroupBy(t => t.Notable.GraphId))
                        {
                            var notable = grp.First().Notable;
                            int count = grp.Count();
                            var scaledStats = notable.Stats
                                .Select(s => (s.Key, Part: (int)Math.Round(s.Value * scale, MidpointRounding.AwayFromZero)))
                                .Where(x => x.Part != 0)
                                .ToList();
                            string summary = string.Join(", ", scaledStats.Select(x => FormatReadableStat(x.Key, x.Part)));
                            string targetNote = isFractured
                                ? $"{count}x Minor -> {scalePct}% {notable.Name}: {summary}"
                                : $"{count}x Minor -> {scalePct}% {notable.Name} (nearest to socket): {summary}";
                            lines.Add(targetNote);
                        }

                        var gainedTotals = new Dictionary<uint, int>();
                        var replacedTotals = new Dictionary<uint, int>();
                        foreach (var (minor, notable) in transforms)
                        {
                            foreach (var (k, v) in minor.Stats)
                            {
                                if (v != 0)
                                    replacedTotals[k] = replacedTotals.GetValueOrDefault(k) - v;
                            }
                            foreach (var (k, v) in notable.Stats)
                            {
                                int part = (int)Math.Round(v * scale, MidpointRounding.AwayFromZero);
                                if (part != 0)
                                    gainedTotals[k] = gainedTotals.GetValueOrDefault(k) + part;
                            }
                        }

                        var gainedFormatted = gainedTotals
                            .Where(kv => kv.Value != 0)
                            .OrderByDescending(kv => Math.Abs(kv.Value))
                            .Take(8)
                            .Select(kv => FormatReadableStat(kv.Key, kv.Value))
                            .ToList();
                        if (gainedFormatted.Count > 0)
                            lines.Add("Total Gained: " + string.Join(", ", gainedFormatted));

                        var replacedFormatted = replacedTotals
                            .Where(kv => kv.Value != 0)
                            .OrderByDescending(kv => Math.Abs(kv.Value))
                            .Take(8)
                            .Select(kv => FormatReadableStat(kv.Key, kv.Value))
                            .ToList();
                        if (replacedFormatted.Count > 0)
                            lines.Add("Replaced: " + string.Join(", ", replacedFormatted));
                    }
                }
                else
                {
                    lines.Add("Socket in an allocated Large-radius Passive Tree socket to transform nearby Minor Passives.");
                }

                uint invId = PlayerInventories.InventoryId(row);
                result.Add(new MonolithInfoDto(entry.Id, title, scalePct, transformedCount, lines, invId, entry.X, entry.Y));
            }
        }

        InspectInventory(PlayerInventories.PassiveJewels);
        InspectInventory(PlayerInventories.MainInventory);
        return result;
    }

    internal static async Task PushMonolithStateAsync(Player player, IClientChannel? channel = null)
    {
        channel ??= Client.For(player);
        if (!channel.Connected || !OuroborosPlugins.ContainsKey(channel.ConnectionId)) return;

        var jewels = BuildMonolithDtos(player);
        string payloadJson = JsonSerializer.Serialize(new MonolithStateDto(jewels));
        LastMonolithDigests[channel.ConnectionId] = payloadJson;
        await SendNmodAsync(channel, OuroborosWheelProtocol.Channel, OuroborosWheelProtocol.MonolithPushType, payloadJson);
    }

    internal static void NotifyMonolithChanged(Player player)
    {
        var ch = Client.For(player);
        if (!ch.Connected || !OuroborosPlugins.ContainsKey(ch.ConnectionId)) return;
        var jewels = BuildMonolithDtos(player);
        string payloadJson = JsonSerializer.Serialize(new MonolithStateDto(jewels));
        if (LastMonolithDigests.TryGetValue(ch.ConnectionId, out var prev) && string.Equals(prev, payloadJson, StringComparison.Ordinal))
            return;
        LastMonolithDigests[ch.ConnectionId] = payloadJson;
        _ = SendNmodAsync(ch, OuroborosWheelProtocol.Channel, OuroborosWheelProtocol.MonolithPushType, payloadJson);
    }

    static List<PassiveTree.Node>? _eligibleWheelNodes;
    static List<PassiveTree.Node> BuildEligibleOuroborosNodes()
    {
        if (_eligibleWheelNodes is not null) return _eligibleWheelNodes;
        var tree = Program.Passives;
        var list = new List<PassiveTree.Node>();
        var seen = new HashSet<ushort>();
        foreach (var row in PassiveGraphs.Nodes("normal"))
        {
            ushort id = (ushort)row.Int("id");
            if (!seen.Add(id)) continue;
            if (tree.Find(id) is not { } n) continue;
            if (n.IsKeystone || n.IsAscendancy || n.IsJewelSocket || n.IsStart || n.IsMastery || n.IsExpansion || n.IsProxy)
                continue;
            if (string.IsNullOrWhiteSpace(n.Name)) continue;
            list.Add(n);
        }
        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return _eligibleWheelNodes = list;
    }

    static bool TryDecodeNmod(ReadOnlySpan<byte> frame, out string envChannel, out string messageType, out string json)
    {
        envChannel = ""; messageType = ""; json = "";
        if (frame.Length < 10) return false;
        if (frame[0] != 'N' || frame[1] != 'M' || frame[2] != 'O' || frame[3] != 'D') return false;
        int pos = 6; // skip NMOD + u16 version
        if (!TryReadStr(frame, ref pos, out envChannel)) return false;
        if (!TryReadStr(frame, ref pos, out messageType)) return false;
        if (pos + 4 > frame.Length) return false;
        int jsonLen = (int)BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(pos, 4));
        pos += 4;
        if (jsonLen < 0 || pos + jsonLen > frame.Length) return false;
        json = Encoding.UTF8.GetString(frame.Slice(pos, jsonLen));
        return true;
    }

    static bool TryReadStr(ReadOnlySpan<byte> frame, ref int pos, out string value)
    {
        value = "";
        if (pos + 2 > frame.Length) return false;
        ushort len = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(pos, 2));
        pos += 2;
        if (pos + len > frame.Length) return false;
        value = Encoding.UTF8.GetString(frame.Slice(pos, len));
        pos += len;
        return true;
    }

    static bool HasExternalGatewayBus()
    {
        if (AppDomain.CurrentDomain.GetData("LocalExile.NativeMods.GatewayBus.v1") is not ConcurrentDictionary<string, object> state)
            return false;
        if (!state.TryGetValue("participants", out object? raw)
            || raw is not ConcurrentDictionary<string, object[]> participants)
            return false;
        return !participants.IsEmpty;
    }

    static string SerializeServerHandshakeJson()
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("serverVersion", "LocalExile-3.29.3d");
            w.WriteString("bridgeVersion", "1.3.0");
            w.WriteNumber("protocolVersion", 1);
            w.WriteNumber("hostRulesetId", Client.DefaultRulesetId);
            w.WriteNumber("preferredTransport", 1);
            w.WriteStartArray("requiredMods");
            w.WriteEndArray();
            w.WriteStartArray("serverCapabilities");
            w.WriteStringValue(OuroborosWheelProtocol.Channel);
            w.WriteEndArray();
            w.WriteNull("expectedContentRowMapDigest");
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    static bool ParseHasPlugin(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;

            if (doc.RootElement.TryGetProperty("installedMods", out var mods) && mods.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in mods.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.Object
                        && entry.TryGetProperty("id", out var idProp)
                        && idProp.ValueKind == JsonValueKind.String
                        && string.Equals(idProp.GetString(), ModId, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            return doc.RootElement.TryGetProperty("hasPlugin", out var hp)
                && (hp.ValueKind == JsonValueKind.True || hp.ValueKind == JsonValueKind.False)
                && hp.GetBoolean();
        }
        catch { return false; }
    }

    static Task SendNmodAsync(IClientChannel channel, string envChannel, string messageType, string json)
    {
        if (!channel.Connected || channel.Player.Closed || channel.Player.LeavingArea)
            return Task.CompletedTask;

        long seq = Interlocked.Increment(ref _nmodSeq);
        byte[] chanBytes = Encoding.UTF8.GetBytes(envChannel);
        byte[] typeBytes = Encoding.UTF8.GetBytes(messageType);
        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);

        int total = 4 + 2 + 2 + chanBytes.Length + 2 + typeBytes.Length + 4 + jsonBytes.Length + 8;
        byte[] packet = new byte[total];
        Span<byte> span = packet.AsSpan();
        int offset = 0;

        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), 0x4E4D4F44u); offset += 4; // "NMOD"
        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), 1); offset += 2;

        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), (ushort)chanBytes.Length); offset += 2;
        chanBytes.CopyTo(span.Slice(offset, chanBytes.Length)); offset += chanBytes.Length;

        BinaryPrimitives.WriteUInt16BigEndian(span.Slice(offset, 2), (ushort)typeBytes.Length); offset += 2;
        typeBytes.CopyTo(span.Slice(offset, typeBytes.Length)); offset += typeBytes.Length;

        BinaryPrimitives.WriteUInt32BigEndian(span.Slice(offset, 4), (uint)jsonBytes.Length); offset += 4;
        jsonBytes.CopyTo(span.Slice(offset, jsonBytes.Length)); offset += jsonBytes.Length;

        BinaryPrimitives.WriteInt64BigEndian(span.Slice(offset, 8), seq);
        return channel.SendRuleset(Client.DefaultRulesetId, packet, $"uniqueemporium: {messageType}");
    }

    static void LoadOuroborosSelections()
    {
        try
        {
            string path = Path.Combine(ModContext?.Folder ?? ".", "data", "ouroboros-wheel.json");
            if (!File.Exists(path)) return;
            var loaded = JsonSerializer.Deserialize<Dictionary<string, List<ushort>>>(File.ReadAllText(path));
            if (loaded is null) return;
            foreach (var (k, v) in loaded) OuroborosSelections[k] = v;
        }
        catch { }
    }

    static void SaveOuroborosSelections()
    {
        try
        {
            string dir = Path.Combine(ModContext?.Folder ?? ".", "data");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "ouroboros-wheel.json"), JsonSerializer.Serialize(OuroborosSelections));
        }
        catch { }
    }
}
