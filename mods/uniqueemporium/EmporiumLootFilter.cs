using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public sealed partial class UniqueEmporiumMod
{
    internal const string EmporiumMarkerId = "LocalExileEmporiumMarker";
    internal const string EmporiumMarkerName = "Emporium";

    const string EmporiumFilterStart = "# >>> uniqueemporium (LocalExile mod): always show Unique Emporium drops >>>";
    const string EmporiumFilterEnd = "# <<< uniqueemporium <<<";
    const string EmporiumOwnFilter = "LocalExile Unique Emporium.filter";
    const string EmporiumOnlineCopySuffix = " (Emporium).filter";
    const string ExcitingOnlineCopySuffix = " (Exciting).filter";

    static readonly ConcurrentDictionary<string, string> LastGroundSymbolSignature = new(StringComparer.Ordinal);
    static int _filtersSyncedAfterLoad;

    internal static ModCatalog.Mod? EmporiumMarker(ItemCatalog catalog) =>
        catalog.Mods.ById(EmporiumMarkerId);

    static void RegisterEmporiumMarkerOverlay(string owner, ContentRowMap? rowMap)
    {
        if (Program.Items is not { } items || items.Mods.ById(EmporiumMarkerId) is not null)
            return;

        var entry = rowMap?.Find("Mods", "mod_localexileemporiummarker");
        if (entry is not { RowIndex: >= 0, Hash16: > 0 })
        {
            Log("uniqueemporium: LocalExileEmporiumMarker not in content-row-map.json yet; loot-filter enchantment bypass skipped until LECE merges datPatches on client restart.");
            return;
        }

        ModCatalog.RegisterOverlay(
            owner,
            new ModCatalog.Mod(
                entry.RowIndex,
                EmporiumMarkerId,
                entry.Hash16.Value,
                EmporiumMarkerName,
                Domain: 1,
                GenerationType: 10,
                Level: 1,
                [])
            {
                Ranges = items.Mods.Ranges,
                ModType = "LocalExileEmporiumMarker",
            });
    }

    internal static Item ApplyEmporiumMarker(Item item, ItemCatalog catalog)
    {
        if (!Settings.LootFilter.BypassLootFilter) return item;
        if (EmporiumMarker(catalog) is not { } marker) return item;
        if (item.Mods.Any(m => m.Hash == marker.Hash)) return item;
        return item with { Mods = [.. item.Mods, new ItemMod(ModSection.Enchant, marker.Hash, [])] };
    }

    static string[] EmporiumFilterRule() =>
    [
        "Show",
        $"    HasEnchantment \"{EmporiumMarkerName}\"",
        "    SetFontSize 45",
        "    SetTextColor 255 232 150 255",
        "    SetBorderColor 255 170 40 255",
        "    SetBackgroundColor 46 16 72 255",
        "    PlayAlertSound 6 300",
        "    PlayEffect Brown",
        "    MinimapIcon 0 Orange Diamond",
    ];

    internal static string SyncLootFilters()
    {
        try
        {
            var lf = Settings.LootFilter;
            string games = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile");
            string folder = !string.IsNullOrWhiteSpace(lf.FilterFolder) ? lf.FilterFolder.Trim() : games;
            if (!Directory.Exists(folder))
                return $"uniqueemporium: no loot filter folder at {folder}";

            bool wanted = lf.BypassLootFilter && EmporiumMarker(Program.Items) is not null;
            string own = Path.Combine(folder, EmporiumOwnFilter);
            string[] block = [EmporiumFilterStart, .. EmporiumFilterRule(), EmporiumFilterEnd];

            static bool CutBlock(List<string> lines)
            {
                int from = lines.FindIndex(l => l.Trim() == EmporiumFilterStart);
                int to = lines.FindIndex(l => l.Trim() == EmporiumFilterEnd);
                if (from < 0 || to < from) return false;
                lines.RemoveRange(from, to - from + 1);
                if (from < lines.Count && lines[from].Trim().Length == 0) lines.RemoveAt(from);
                return true;
            }

            static string[] InsertAfterCommentsOrTop(List<string> lines, string[] insertBlock)
            {
                var updated = new List<string>(lines);
                CutBlock(updated);
                updated.InsertRange(0, insertBlock.Append(""));
                return [.. updated];
            }

            var filters = Directory.GetFiles(folder, "*.filter")
                .Where(f => !f.Equals(own, StringComparison.OrdinalIgnoreCase)
                    && !f.EndsWith(EmporiumOnlineCopySuffix, StringComparison.OrdinalIgnoreCase))
                .ToList();

            int changed = 0;
            foreach (string file in filters)
            {
                var lines = File.ReadAllLines(file).ToList();
                string before = string.Join('\n', lines);
                string[] nextLines = wanted ? InsertAfterCommentsOrTop(lines, block) : [.. (CutBlock(lines) ? lines : lines)];
                string after = string.Join('\n', nextLines);
                if (after == before) continue;
                File.WriteAllLines(file, nextLines);
                changed++;
            }

            // OnlineFilters copies: only write "<name> (Emporium).filter" when an "(Exciting).filter" copy does not already exist
            // (Exciting copies are handled in the main loop above so both bypass rules stack cleanly).
            int onlineCopies = 0;
            var keptOnline = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string onlineDir = Path.Combine(folder, "OnlineFilters");
            if (wanted && Directory.Exists(onlineDir))
            {
                foreach (string src in Directory.GetFiles(onlineDir))
                {
                    string baseName = Path.GetFileName(src);
                    if (baseName.Length == 0) continue;
                    string excitingCopy = Path.Combine(folder, baseName + ExcitingOnlineCopySuffix);
                    if (File.Exists(excitingCopy)) continue;

                    string empCopy = Path.Combine(folder, baseName + EmporiumOnlineCopySuffix);
                    keptOnline.Add(empCopy);
                    string[] combined = [.. block, "", .. File.ReadAllLines(src)];
                    if (!File.Exists(empCopy) || !File.ReadAllLines(empCopy).SequenceEqual(combined))
                    {
                        File.WriteAllLines(empCopy, combined);
                        changed++;
                    }
                    onlineCopies++;
                }
            }

            foreach (string copy in Directory.GetFiles(folder, "*" + EmporiumOnlineCopySuffix))
            {
                if (keptOnline.Contains(copy)) continue;
                File.Delete(copy);
                changed++;
            }

            if (wanted && filters.Count == 0 && onlineCopies == 0)
            {
                if (!File.Exists(own) || !File.ReadAllLines(own).SequenceEqual(block))
                {
                    File.WriteAllLines(own, block);
                    changed++;
                }
            }
            else if (File.Exists(own))
            {
                File.Delete(own);
                changed++;
            }

            return $"uniqueemporium: loot filters in {folder}: {filters.Count} found, {onlineCopies} online copy(ies), {changed} changed (bypass={(wanted ? "on" : "off")})";
        }
        catch (Exception ex)
        {
            return $"uniqueemporium: loot filters not updated: {ex.Message}";
        }
    }

    internal static void EnsureFiltersSyncedOnEnter()
    {
        if (Interlocked.Exchange(ref _filtersSyncedAfterLoad, 1) != 0) return;
        string summary = SyncLootFilters();
        Log(summary);
    }

    internal static async Task PushGroundSymbolsIfChangedAsync(Player player, IClientChannel? channel = null, bool force = false)
    {
        if (player.Closed || player.LeavingArea || !player.Connection.PlayerSent) return;
        var ch = channel ?? Client.For(player);
        if (!ch.Connected || !OuroborosPlugins.ContainsKey(ch.ConnectionId)) return;

        bool enabled = Settings.LootFilter.ShowGroundSymbol;
        var items = new List<LocalExile.UniqueEmporium.GroundSymbolItemDto>();
        if (enabled && player.Instance?.Ground is { } ground)
        {
            foreach (var (id, lying) in ground.All())
            {
                if (EmporiumNameOf(lying.Item) is { } name)
                    items.Add(new(id, name, lying.GridX, lying.GridY));
            }
            items.Sort((a, b) => a.EntityId.CompareTo(b.EntityId));
        }

        string sig = enabled
            ? "1:" + string.Join('|', items.Select(i => $"{i.EntityId}@{i.GridX},{i.GridY}"))
            : "0:";

        if (!force && LastGroundSymbolSignature.TryGetValue(ch.ConnectionId, out string? prev) && prev == sig)
            return;

        LastGroundSymbolSignature[ch.ConnectionId] = sig;
        var payload = new LocalExile.UniqueEmporium.GroundSymbolsStateDto(enabled, items);
        await SendNmodAsync(
            ch,
            LocalExile.UniqueEmporium.OuroborosWheelProtocol.Channel,
            LocalExile.UniqueEmporium.OuroborosWheelProtocol.GroundSymbolsPushType,
            JsonSerializer.Serialize(payload));
    }
}
