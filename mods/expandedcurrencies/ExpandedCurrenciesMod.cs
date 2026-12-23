using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.ExpandedCurrencies;

/// <summary>
/// Dynamic, mod-extensible Expanded Currencies stash for unspecialized vanilla currencies and custom mod orbs.
/// Works standalone with optional LECE native UI (over HostRuleset 0xA0) and <c>/ec</c> chat fallback.
/// </summary>
public sealed class ExpandedCurrenciesMod : IMod, IDisposable
{
    const string StorageKey = "expandedcurrencies.counts";
    const string LegacyStorageKey = "qol.expanded-currencies";

    // Canonical AppDomain keys (plus legacy qol aliases so existing mods continue registering without changes).
    const string ModsMapKey = "localexile.expandedcurrencies.mods";
    const string RegisterKey = "localexile.expandedcurrencies.register";
    const string UnregisterKey = "localexile.expandedcurrencies.unregister";
    const string TryDepositKey = "localexile.expandedcurrencies.tryDeposit";
    const string TryDepositItemKey = "localexile.expandedcurrencies.tryDepositItem";

    const string LegacyModsMapKey = "localexile.qol.expandedcurrency.mods";
    const string LegacyRegisterKey = "localexile.qol.expandedcurrency.register";
    const string LegacyUnregisterKey = "localexile.qol.expandedcurrency.unregister";

    const byte MainRow = PlayerInventories.MainInventory;
    const byte ExpandedRow = PlayerInventories.ExpandedInventory;
    const int CatalogChunkSize = 30;

    sealed record KeybindChoices(string Toggle = "");
    sealed record Choices(bool QuickStash = true, string[]? Keep = null, KeybindChoices? Keybinds = null);

    sealed record SlotDef(
        string Id,
        string Name,
        string Category,
        string ModId,
        string Icon,
        string Description,
        int StackLimit,
        int SortOrder,
        uint TypeHash);

    sealed record CatalogSnapshot(
        List<SlotDef> Slots,
        List<ExpandedSlotMeta> SlotMetas,
        Dictionary<string, SlotDef> ById,
        Dictionary<uint, SlotDef> ByHash,
        ItemCatalog Source,
        int BuiltForVersion,
        int CatalogVersion);

    readonly NativeBridgeProtocol _bridge = new();
    readonly object _catalogLock = new();

    Action<string> _log = _ => { };
    Choices _choices = new();
    HashSet<string> _keepNames = new(StringComparer.OrdinalIgnoreCase);

    int _registryVersion = 1;
    long _stateVersion = 1;
    int _catalogVersion;
    CatalogSnapshot? _catalog;

    Action<string, string, string?, string?, string?, int>? _registerDelegate;
    Action<string>? _unregisterDelegate;
    Func<Player, InventoryItem, Task<bool>>? _tryDepositDelegate;
    Func<Player, Item, Task<bool>>? _tryDepositItemDelegate;

    public void Load(IModContext mod)
    {
        string id = mod.Manifest.Id;
        _log = mod.Log;
        _choices = mod.Settings<Choices>();
        _keepNames = new HashSet<string>(
            (_choices.Keep ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var canonicalMap = SharedModMap(ModsMapKey);
        var legacyMap = SharedModMap(LegacyModsMapKey);

        _registerDelegate = (modId, metadataId, displayName, category, description, sortOrder) =>
        {
            if (string.IsNullOrWhiteSpace(modId) || string.IsNullOrWhiteSpace(metadataId)) return;
            var list = canonicalMap.GetOrAdd(modId, _ => []);
            lock (list)
            {
                list.RemoveAll(e => e.MetadataId.Equals(metadataId, StringComparison.OrdinalIgnoreCase));
                list.Add((metadataId.Trim(), displayName?.Trim() ?? "", category?.Trim() ?? "Mod Orbs", description?.Trim() ?? "", sortOrder));
            }
            Interlocked.Increment(ref _registryVersion);
            Interlocked.Increment(ref _stateVersion);
        };

        _unregisterDelegate = modId =>
        {
            if (string.IsNullOrWhiteSpace(modId)) return;
            bool removed = canonicalMap.TryRemove(modId, out _);
            removed |= legacyMap.TryRemove(modId, out _);
            if (removed)
            {
                Interlocked.Increment(ref _registryVersion);
                Interlocked.Increment(ref _stateVersion);
            }
        };

        _tryDepositDelegate = TryDepositExternalAsync;
        _tryDepositItemDelegate = TryDepositItemExternalAsync;

        AppDomain.CurrentDomain.SetData(RegisterKey, _registerDelegate);
        AppDomain.CurrentDomain.SetData(UnregisterKey, _unregisterDelegate);
        AppDomain.CurrentDomain.SetData(TryDepositKey, _tryDepositDelegate);
        AppDomain.CurrentDomain.SetData(TryDepositItemKey, _tryDepositItemDelegate);
        AppDomain.CurrentDomain.SetData(LegacyRegisterKey, _registerDelegate);
        AppDomain.CurrentDomain.SetData(LegacyUnregisterKey, _unregisterDelegate);

        if (_choices.QuickStash)
        {
            GameEvents.Packet(InstanceStash.MoveToTabId).Add(id, HandleMoveToTabAsync);
            GameEvents.Packet(InstanceStash.MoveToAffinityTabId).Add(id, HandleMoveToAffinityAsync);
        }

        Client.OnRuleset(id, Client.DefaultRulesetId, (channel, payload) =>
            _bridge.TryHandleRulesetAsync(channel, payload, HandleActionAsync, OnPluginReadyAsync));

        GameEvents.PlayerLeaving.Add(id, (player, _) =>
        {
            _bridge.Remove(player);
            return Task.CompletedTask;
        });

        GameEvents.Command(
            id,
            "ec",
            "/ec [status | deposit | list [筛选] | take <名称> [数量|stack] | catalog [筛选]]（扩展通货仓库）",
            HandleChatCommandAsync);

        _log($"loaded (quickStash={_choices.QuickStash}, keep={_keepNames.Count})");
    }

    public void Dispose()
    {
        ClearDomainDelegate(RegisterKey, _registerDelegate);
        ClearDomainDelegate(UnregisterKey, _unregisterDelegate);
        ClearDomainDelegate(TryDepositKey, _tryDepositDelegate);
        ClearDomainDelegate(TryDepositItemKey, _tryDepositItemDelegate);
        ClearDomainDelegate(LegacyRegisterKey, _registerDelegate);
        ClearDomainDelegate(LegacyUnregisterKey, _unregisterDelegate);
        _registerDelegate = null;
        _unregisterDelegate = null;
        _tryDepositDelegate = null;
        _tryDepositItemDelegate = null;
    }

    static void ClearDomainDelegate(string key, object? ours)
    {
        if (ours is not null && ReferenceEquals(AppDomain.CurrentDomain.GetData(key), ours))
            AppDomain.CurrentDomain.SetData(key, null);
    }

    static ConcurrentDictionary<string, List<(string MetadataId, string DisplayName, string Category, string Description, int SortOrder)>> SharedModMap(string key)
    {
        if (AppDomain.CurrentDomain.GetData(key) is ConcurrentDictionary<string, List<(string, string, string, string, int)>> existing)
            return existing;
        var created = new ConcurrentDictionary<string, List<(string, string, string, string, int)>>(StringComparer.OrdinalIgnoreCase);
        AppDomain.CurrentDomain.SetData(key, created);
        return created;
    }

    // ---- Vanilla / mod currency catalog ----

    static readonly HashSet<string> NonFungibleCurrencyIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "Metadata/Items/Currency/CurrencyImprint",
        "Metadata/Items/Currency/CurrencyItemisedCapturedMonster",
        "Metadata/Items/Currency/CurrencyItemisedNecropolisCorpse",
        "Metadata/Items/Currency/CurrencyItemisedProphecy",
        "Metadata/Items/Currency/CurrencyItemisedSextantModifier",
        "Metadata/Items/Currency/CurrencyAddGemExperience",
        "Metadata/Items/Currency/CurrencySkillGemToken",
        "Metadata/Items/Currency/CurrencyIncursionCorrupt1",
        "Metadata/Items/Currency/CurrencyIncursionCorrupt2",
        "Metadata/Items/Currency/CurrencyIncursionCorruptGem",
        // CurrencyLabyrinthEnchant ("Enchant"/符咒) is a single StackableCurrency row whose only
        // item-types components are Base/Usable/Stack/RenderItem: it carries no per-instance
        // enchantment data, so it is a normal count-based currency and belongs in the catalog.
        // CurrencyStashTabLayout has no row for it, so this is the only place it can be kept.
        "Metadata/Items/Currency/LocalExileSealedCosmetic",
        "Metadata/Items/Deepwater/DeepwaterBottledItem",
    };

    static readonly HashSet<string> SpecializedElsewhereIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "Metadata/Items/Currency/CurrencyCorruptMonolith",      // Remnant of Corruption (Essence tab)
        "Metadata/Items/Currency/MushruneCorrupt",              // Tainted Oil (Blight tab)
        "Metadata/Items/Currency/CurrencyJewelleryQualityVaal", // Tainted Catalyst (Metamorph/Ultimatum tab)
    };

    static readonly HashSet<string> ForceIncludeVanillaIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "Metadata/Items/Currency/CurrencyRerollSkillQualityType",
        "Metadata/Items/Currency/CurrencyRerollSupportQualityType",
        "Metadata/Items/Currency/ReflectiveMist",
        "Metadata/Items/Currency/ReflectiveMistWeak",
        "Metadata/Items/Currency/SentinelCurrencyArmour",
        "Metadata/Items/Currency/SentinelCurrencyWeapon",
        "Metadata/Items/Currency/SentinelCurrencyJewellery",
        "Metadata/Items/Currency/CurrencyHeistWeaponEnchant",
        "Metadata/Items/Currency/CurrencyHeistArmourEnchant",
        "Metadata/Items/Currency/CurrencyImprintOrb",
        "Metadata/Items/Currency/CurrencyLabyrinthEnchantCorrupt",
        "Metadata/Items/Currency/CurrencyScryingOrb",
        "Metadata/Items/MapFragments/VoidbornVaultKey",
        "Metadata/Items/MapFragments/ClassicVaultKey",
        "Metadata/Items/MapFragments/340VaultKey",
        "Metadata/Items/MapFragments/VaalVaultKey",
        "Metadata/Items/MapFragments/UberVenariusVaultKey",
        "Metadata/Items/MapFragments/UberEaterOfWorldsVaultKey",
        "Metadata/Items/MapFragments/UberMavenVaultKey",
        "Metadata/Items/MapFragments/UberSearingExarchVaultKey",
        "Metadata/Items/MapFragments/UberSirusVaultKey",
        "Metadata/Items/MapFragments/UberShaperVaultKey",
        "Metadata/Items/MapFragments/UberUberElderVaultKey",
        "Metadata/Items/MapFragments/UberNeglectVaultKey",
        "Metadata/Items/MapFragments/UberBenevolenceVaultKey",
        "Metadata/Items/MapFragments/UberIgnoranceVaultKey",
    };

    static readonly Dictionary<string, string> VanillaDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Metadata/Items/MapFragments/VoidbornVaultKey"] = "Opens the Voidborn Reliquary in a personal Map Device (964 weighted foil uniques).",
        ["Metadata/Items/MapFragments/ClassicVaultKey"] = "Opens the Ancient Reliquary in a personal Map Device (36 weighted foil uniques).",
        ["Metadata/Items/MapFragments/340VaultKey"] = "Opens the Timeworn Reliquary in a personal Map Device (38 weighted foil uniques).",
        ["Metadata/Items/MapFragments/VaalVaultKey"] = "Opens the Vaal Reliquary in a personal Map Device (34 weighted corrupted foil uniques).",
        ["Metadata/Items/MapFragments/UberVenariusVaultKey"] = "Opens the Forgotten Reliquary (Uber Venarius) in a personal Map Device (14 weighted foil uniques).",
        ["Metadata/Items/MapFragments/UberEaterOfWorldsVaultKey"] = "Opens the Visceral Reliquary (Uber Eater of Worlds) in a personal Map Device (7 weighted foil uniques).",
        ["Metadata/Items/MapFragments/UberMavenVaultKey"] = "Opens the Shiny Reliquary (Uber Maven) in a personal Map Device (10 weighted foil uniques).",
        ["Metadata/Items/MapFragments/UberSearingExarchVaultKey"] = "Opens the Archive Reliquary (Uber Searing Exarch) in a personal Map Device (8 weighted foil uniques).",
        ["Metadata/Items/MapFragments/UberSirusVaultKey"] = "Opens the Oubliette Reliquary (Uber Sirus) in a personal Map Device (7 weighted foil uniques).",
        ["Metadata/Items/MapFragments/UberShaperVaultKey"] = "Opens the Cosmic Reliquary (Uber Shaper) in a personal Map Device (9 weighted foil uniques).",
        ["Metadata/Items/MapFragments/UberUberElderVaultKey"] = "Opens the Decaying Reliquary (Uber Elder) in a personal Map Device (11 weighted foil uniques).",
        ["Metadata/Items/MapFragments/UberNeglectVaultKey"] = "Opens the Lonely Reliquary (Uber Incarnation of Neglect) in a personal Map Device (6 weighted foil uniques).",
        ["Metadata/Items/MapFragments/UberBenevolenceVaultKey"] = "Opens the Reverent Reliquary (Uber Incarnation of Dread) in a personal Map Device (5 weighted foil uniques).",
        ["Metadata/Items/MapFragments/UberIgnoranceVaultKey"] = "Opens the Traumatic Reliquary (Uber Incarnation of Fear) in a personal Map Device (3 weighted foil uniques).",
    };

    static HashSet<int> LoadVanillaSlottedBaseRows()
    {
        var slotted = new HashSet<int>();
        void CollectCol(string tableName, string col)
        {
            if (GameServer.Core.ClientTables.TableOrNull(tableName) is not { } tbl || !tbl.HasColumn(col)) return;
            foreach (var row in tbl)
            {
                if (row.IntOrNull(col) is int v and >= 0) slotted.Add(v);
            }
        }
        CollectCol("CurrencyStashTabLayout", "StoredItem");
        CollectCol("BlightStashTabLayout", "StoredItem");
        CollectCol("DeliriumStashTabLayout", "StoredItem");
        CollectCol("DelveStashTabLayout", "StoredItem");
        CollectCol("EssenceStashTabLayout", "StoredItem");
        CollectCol("MetamorphosisStashTabLayout", "StoredItem");
        CollectCol("ExpeditionStorageLayout", "StoredItem");
        CollectCol("HeistStorageLayout", "StoredItem");
        CollectCol("DeepwaterLockerLayout", "BaseItemType");
        CollectCol("DivinationCardStashTabLayout", "StoredItem");

        if (GameServer.Core.ClientTables.TableOrNull("FragmentStashTabLayout") is { } fragTbl && fragTbl.HasColumn("StoredItems"))
        {
            foreach (var row in fragTbl)
            {
                foreach (int v in row.Ints("StoredItems"))
                    if (v >= 0) slotted.Add(v);
            }
        }
        return slotted;
    }

    static Dictionary<int, string> LoadVisualDdsByRow()
    {
        var map = new Dictionary<int, string>();
        if (GameServer.Core.ClientTables.TableOrNull("ItemVisualIdentity") is not { } tbl) return map;
        foreach (var row in tbl)
        {
            string? dds = row.TextOrNull("DDSFile");
            if (!string.IsNullOrEmpty(dds)) map[row.Index] = dds;
        }
        return map;
    }

    static Dictionary<int, (int VisualRow, int StackSize, string Description, bool IsGold)> LoadCurrencyMetaByBaseRow()
    {
        var visualByBase = new Dictionary<int, int>();
        if (GameServer.Core.ClientTables.TableOrNull("BaseItemTypes") is { } bitTbl)
        {
            foreach (var row in bitTbl)
                if (row.IntOrNull("ItemVisualIdentity") is int v and >= 0)
                    visualByBase[row.Index] = v;
        }
        var meta = new Dictionary<int, (int, int, string, bool)>();
        if (GameServer.Core.ClientTables.TableOrNull("CurrencyItems") is { } curTbl)
        {
            foreach (var row in curTbl)
            {
                if (row.IntOrNull("BaseItemTypesKey") is not int bRow || bRow < 0) continue;
                int stack = row.IntOrNull("StackSize") ?? 1;
                string desc = row.TextOrNull("Description") ?? "";
                bool isGold = (row.IntOrNull("IsGold") ?? 0) != 0;
                meta[bRow] = (visualByBase.GetValueOrDefault(bRow, -1), Math.Max(1, stack), desc, isGold);
            }
        }
        foreach (var (bRow, vRow) in visualByBase)
            if (!meta.ContainsKey(bRow)) meta[bRow] = (vRow, 1, "", false);
        return meta;
    }

    static (Dictionary<string, string> IconsById, Dictionary<string, (int StackSize, string Description)> MetaById)
        LoadLeceCurrencyOverlays(Dictionary<int, string> ddsByVisual)
    {
        var iconsById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var metaById = new Dictionary<string, (int StackSize, string Description)>(StringComparer.OrdinalIgnoreCase);

        var stockVisualDdsById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (GameServer.Core.ClientTables.TableOrNull("ItemVisualIdentity") is { } visTbl)
        {
            foreach (var row in visTbl)
            {
                string? id = row.TextOrNull("Id");
                string? dds = row.TextOrNull("DDSFile");
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(dds))
                    stockVisualDdsById.TryAdd(id, dds);
            }
        }

        var stockBaseDdsById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (GameServer.Core.ClientTables.TableOrNull("BaseItemTypes") is { } bitTbl)
        {
            foreach (var row in bitTbl)
            {
                string? id = row.TextOrNull("Id");
                if (string.IsNullOrEmpty(id)) continue;
                if (row.IntOrNull("ItemVisualIdentity") is int vRow && ddsByVisual.TryGetValue(vRow, out var dds))
                    stockBaseDdsById.TryAdd(id, dds);
            }
        }

        var patchFiles = new List<string>();
        void CollectPatches(string rootDir, string subPattern)
        {
            if (!Directory.Exists(rootDir)) return;
            try
            {
                var found = Directory.GetFiles(rootDir, "*.datpatch.json", SearchOption.AllDirectories)
                    .Where(p => p.Contains(subPattern, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);
                patchFiles.AddRange(found);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        CollectPatches(Path.Combine(GameServer.Core.ServerConfig.ClientFolder, "Mods"), $"{Path.DirectorySeparatorChar}files{Path.DirectorySeparatorChar}patches{Path.DirectorySeparatorChar}");
        CollectPatches(Path.Combine(Directory.GetCurrentDirectory(), "Mods", "Binaries"), $"{Path.DirectorySeparatorChar}client-assets{Path.DirectorySeparatorChar}patches{Path.DirectorySeparatorChar}");

        foreach (string patchPath in patchFiles)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(patchPath));
                if (!doc.RootElement.TryGetProperty("tables", out var tables) || tables.ValueKind != JsonValueKind.Object)
                    continue;

                var visDdsByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var visDdsById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (TryGetAppendArray(tables, "ItemVisualIdentity", out var visAppend))
                {
                    foreach (var entry in visAppend.EnumerateArray())
                    {
                        string? key = TryGetString(entry, "key");
                        if (!entry.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object)
                            continue;
                        string? dds = TryGetString(fields, "DDSFile");
                        if (string.IsNullOrEmpty(dds) && TryGetString(entry, "cloneFromId") is { } cloneVis
                            && stockVisualDdsById.TryGetValue(cloneVis, out var clonedDds))
                            dds = clonedDds;
                        if (string.IsNullOrEmpty(dds)) continue;
                        if (!string.IsNullOrEmpty(key)) visDdsByKey.TryAdd(key, dds);
                        if (TryGetString(fields, "Id") is { } visId) visDdsById.TryAdd(visId, dds);
                    }
                }

                var baseIdByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (TryGetAppendArray(tables, "BaseItemTypes", out var bitAppend))
                {
                    foreach (var entry in bitAppend.EnumerateArray())
                    {
                        string? key = TryGetString(entry, "key");
                        if (!entry.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object)
                            continue;
                        string? baseId = TryGetString(fields, "Id");
                        if (string.IsNullOrEmpty(baseId)) continue;
                        if (!string.IsNullOrEmpty(key)) baseIdByKey.TryAdd(key, baseId);

                        string? dds = ResolveBaseVisualDds(fields, visDdsByKey, visDdsById, stockVisualDdsById, ddsByVisual);
                        if (string.IsNullOrEmpty(dds) && TryGetString(entry, "cloneFromId") is { } cloneBase
                            && stockBaseDdsById.TryGetValue(cloneBase, out var clonedBaseDds))
                            dds = clonedBaseDds;

                        if (!string.IsNullOrEmpty(dds))
                            iconsById.TryAdd(baseId, dds);
                    }
                }

                if (TryGetAppendArray(tables, "CurrencyItems", out var curAppend))
                {
                    foreach (var entry in curAppend.EnumerateArray())
                    {
                        if (!entry.TryGetProperty("fields", out var fields) || fields.ValueKind != JsonValueKind.Object)
                            continue;
                        string? bKeyRef = TryGetString(fields, "BaseItemTypesKey");
                        if (string.IsNullOrEmpty(bKeyRef)) continue;
                        string? baseId = bKeyRef.StartsWith("$ref:BaseItemTypes:", StringComparison.OrdinalIgnoreCase)
                            ? baseIdByKey.GetValueOrDefault(bKeyRef["$ref:BaseItemTypes:".Length..])
                            : (bKeyRef.StartsWith("$lookup:BaseItemTypes:", StringComparison.OrdinalIgnoreCase)
                                ? bKeyRef["$lookup:BaseItemTypes:".Length..]
                                : null);
                        if (string.IsNullOrEmpty(baseId)) continue;

                        int stack = fields.TryGetProperty("StackSize", out var ssEl) && ssEl.ValueKind == JsonValueKind.Number && ssEl.TryGetInt32(out int sVal)
                            ? Math.Max(1, sVal) : 1;
                        string desc = TryGetString(fields, "Description") ?? "";
                        metaById.TryAdd(baseId, (stack, desc));
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
        }

        return (iconsById, metaById);
    }

    static string? ResolveBaseVisualDds(
        JsonElement fields,
        Dictionary<string, string> visDdsByKey,
        Dictionary<string, string> visDdsById,
        Dictionary<string, string> stockVisualDdsById,
        Dictionary<int, string> ddsByVisual)
    {
        if (!fields.TryGetProperty("ItemVisualIdentity", out var visProp))
            return null;
        if (visProp.ValueKind == JsonValueKind.Number && visProp.TryGetInt32(out int vRow) && ddsByVisual.TryGetValue(vRow, out var rowDds))
            return rowDds;
        if (visProp.ValueKind != JsonValueKind.String)
            return null;

        string? raw = visProp.GetString();
        if (string.IsNullOrEmpty(raw)) return null;
        if (raw.StartsWith("$ref:ItemVisualIdentity:", StringComparison.OrdinalIgnoreCase))
            return visDdsByKey.GetValueOrDefault(raw["$ref:ItemVisualIdentity:".Length..]);
        if (raw.StartsWith("$lookup:ItemVisualIdentity:", StringComparison.OrdinalIgnoreCase))
        {
            string visId = raw["$lookup:ItemVisualIdentity:".Length..];
            return visDdsById.GetValueOrDefault(visId) ?? stockVisualDdsById.GetValueOrDefault(visId);
        }
        return null;
    }

    static bool TryGetAppendArray(JsonElement tables, string tableName, out JsonElement append)
    {
        if (tables.TryGetProperty(tableName, out var tbl)
            && tbl.ValueKind == JsonValueKind.Object
            && tbl.TryGetProperty("append", out append)
            && append.ValueKind == JsonValueKind.Array)
            return true;
        append = default;
        return false;
    }

    static string? TryGetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    static (string Category, int Order) ClassifyVanillaCurrency(string id)
    {
        if (id.StartsWith("Metadata/Items/Deepwater/", StringComparison.OrdinalIgnoreCase))
            return ("Ducats", 1100);
        if (id.StartsWith("Metadata/Items/Currency/ScoutingReports/", StringComparison.OrdinalIgnoreCase))
            return ("Reports", 1300);
        if (id.StartsWith("Metadata/Items/Currency/KalguuranRune", StringComparison.OrdinalIgnoreCase))
            return ("Runes", 1400);
        if (id.StartsWith("Metadata/Items/Currency/Runegraft", StringComparison.OrdinalIgnoreCase))
            return ("Runes", 1450);
        if (id.StartsWith("Metadata/Items/Currency/AncestralOmen", StringComparison.OrdinalIgnoreCase))
            return ("Omens", 1500);
        if (id.Contains("Tattoo", StringComparison.OrdinalIgnoreCase))
            return ("Tattoos", 1600);
        if (id.StartsWith("Metadata/Items/Currency/LocalExile", StringComparison.OrdinalIgnoreCase))
            return ("Mod Orbs", 500);
        if (id.StartsWith("Metadata/Items/Currency/SentinelCurrency", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Metadata/Items/Currency/ReflectiveMist", StringComparison.OrdinalIgnoreCase)
            || id.Contains("QualityType", StringComparison.OrdinalIgnoreCase)
            || id.Contains("HeistWeaponEnchant", StringComparison.OrdinalIgnoreCase)
            || id.Contains("HeistArmourEnchant", StringComparison.OrdinalIgnoreCase)
            || id.Contains("ImprintOrb", StringComparison.OrdinalIgnoreCase))
            return ("Special", 1200);
        if (id.Equals("Metadata/Items/Currency/CurrencyScryingOrb", StringComparison.OrdinalIgnoreCase))
            return ("Special", 1190);
        if (id.StartsWith("Metadata/Items/MapFragments/", StringComparison.OrdinalIgnoreCase)
            && id.EndsWith("VaultKey", StringComparison.OrdinalIgnoreCase))
            return ("Special", 1220);
        return ("Special", 1250);
    }

    static bool IsExcludedVanillaId(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (name.Contains("[DNT]", StringComparison.OrdinalIgnoreCase)
            || name.Contains("UNUSED", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Playtest", StringComparison.OrdinalIgnoreCase)) return true;
        if (NonFungibleCurrencyIds.Contains(id) || SpecializedElsewhereIds.Contains(id)) return true;
        if (id.Contains("Quest", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Royale", StringComparison.OrdinalIgnoreCase)
            || id.Contains("HardMode", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Microtransaction", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Dummy", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Test", StringComparison.OrdinalIgnoreCase)
            || id.Contains("IncursionVial", StringComparison.OrdinalIgnoreCase)
            || id.Contains("BestiaryNet", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Sanctum", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Crucible", StringComparison.OrdinalIgnoreCase)
            || id.Contains("AzmeriDust", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Classic/", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("AfflictionOrbGeneric", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    CatalogSnapshot EnsureCatalog(ItemCatalog catalog)
    {
        int ver = Volatile.Read(ref _registryVersion);
        var current = Volatile.Read(ref _catalog);
        if (current is not null && current.BuiltForVersion == ver && ReferenceEquals(current.Source, catalog) && current.Slots.Count > 0)
            return current;

        lock (_catalogLock)
        {
            ver = Volatile.Read(ref _registryVersion);
            current = Volatile.Read(ref _catalog);
            if (current is not null && current.BuiltForVersion == ver && ReferenceEquals(current.Source, catalog) && current.Slots.Count > 0)
                return current;

            var slotted = LoadVanillaSlottedBaseRows();
            var ddsByVisual = LoadVisualDdsByRow();
            var curMeta = LoadCurrencyMetaByBaseRow();
            var (leceIconsById, leceCurMeta) = LoadLeceCurrencyOverlays(ddsByVisual);

            var slots = new List<SlotDef>();
            var byId = new Dictionary<string, SlotDef>(StringComparer.OrdinalIgnoreCase);
            var byHash = new Dictionary<uint, SlotDef>();

            void AddSlot(ItemCatalog.BaseType bt, string modId, string? displayName, string category, string? description, int sortOrder)
            {
                if (!bt.Supported || byId.ContainsKey(bt.Id)) return;
                bool hasMeta = curMeta.TryGetValue(bt.Row, out var m);
                string icon = hasMeta && m.VisualRow >= 0 && ddsByVisual.TryGetValue(m.VisualRow, out var dds)
                    ? dds
                    : leceIconsById.GetValueOrDefault(bt.Id, "");
                bool hasLeceMeta = leceCurMeta.TryGetValue(bt.Id, out var lm);
                string desc = !string.IsNullOrWhiteSpace(description)
                    ? description!
                    : (hasMeta && !string.IsNullOrWhiteSpace(m.Description)
                        ? m.Description
                        : (hasLeceMeta ? lm.Description : ""));
                string name = !string.IsNullOrWhiteSpace(displayName) ? displayName! : bt.Name;
                int stack = Math.Max(1, bt.MaxStack > 0 ? bt.MaxStack : (hasMeta ? m.StackSize : (hasLeceMeta ? lm.StackSize : 1)));
                var def = new SlotDef(bt.Id, name, category, modId, icon, CleanDesc(desc), stack, sortOrder, bt.Hash);
                slots.Add(def);
                byId[bt.Id] = def;
                byHash[bt.Hash] = def;
            }

            void AddModMap(ConcurrentDictionary<string, List<(string MetadataId, string DisplayName, string Category, string Description, int SortOrder)>> map)
            {
                foreach (var (modId, entries) in map)
                {
                    List<(string MetadataId, string DisplayName, string Category, string Description, int SortOrder)> snap;
                    lock (entries) snap = [.. entries];
                    foreach (var e in snap)
                    {
                        if (catalog.Find(e.MetadataId) is { Supported: true } bt)
                        {
                            string cat = string.IsNullOrWhiteSpace(e.Category) ? "Mod Orbs" : e.Category;
                            AddSlot(bt, modId, e.DisplayName, cat, e.Description, e.SortOrder);
                        }
                    }
                }
            }

            // 1. Mod-registered custom currencies first (canonical + legacy AppDomain maps).
            AddModMap(SharedModMap(ModsMapKey));
            AddModMap(SharedModMap(LegacyModsMapKey));

            // 2. Any other LocalExile custom stackable currencies + unspecialized vanilla currencies.
            foreach (var bt in catalog.All)
            {
                if (!bt.Supported || byId.ContainsKey(bt.Id)) continue;
                if (bt.Width != 1 || bt.Height != 1) continue;
                if (bt.Id.StartsWith("Metadata/Items/Currency/LocalExile", StringComparison.OrdinalIgnoreCase))
                {
                    if (NonFungibleCurrencyIds.Contains(bt.Id) || bt.Id.EndsWith("Test", StringComparison.OrdinalIgnoreCase))
                        continue;
                    AddSlot(bt, "mod", bt.Name, "Mod Orbs", "", 500);
                    continue;
                }

                bool forced = ForceIncludeVanillaIds.Contains(bt.Id);
                if (!forced)
                {
                    if (slotted.Contains(bt.Row)) continue;
                    if (bt.Class is not ("StackableCurrency" or "Currency" or "CursedDucat")) continue;
                    if (IsExcludedVanillaId(bt.Id, bt.Name)) continue;
                    if (curMeta.TryGetValue(bt.Row, out var cm) && cm.IsGold) continue;
                }

                var (cat, order) = ClassifyVanillaCurrency(bt.Id);
                AddSlot(bt, "vanilla", bt.Name, cat, VanillaDescriptions.GetValueOrDefault(bt.Id, ""), order);
            }

            slots.Sort((a, b) =>
            {
                int c = a.SortOrder.CompareTo(b.SortOrder);
                if (c != 0) return c;
                c = string.Compare(a.Category, b.Category, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            // Localization coverage diagnostics. Missing entries still fall back to the game's own
            // display text; they never block or alter item identity, counts or stash operations.
            var missingNames = slots.Where(s => string.Equals(s.ModId, "vanilla", StringComparison.OrdinalIgnoreCase)
                && !ExpandedCurrenciesZh.HasName(s.Id)).Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (missingNames.Count > 0)
                _log($"zh-CN catalog names missing for {missingNames.Count} item(s): {string.Join(", ", missingNames.Take(8))}");
            var missingDescriptions = slots.Where(s => string.Equals(s.ModId, "vanilla", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrEmpty(s.Description) && !ExpandedCurrenciesZh.HasDescription(s.Id))
                .Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (missingDescriptions.Count > 0)
                _log($"zh-CN catalog descriptions missing for {missingDescriptions.Count} item(s): {string.Join(", ", missingDescriptions.Take(8))}");

            var metas = new List<ExpandedSlotMeta>(slots.Count);
            foreach (var s in slots)
                metas.Add(new ExpandedSlotMeta(s.Id, s.Name, s.Category, s.ModId, s.Icon, s.Description, s.StackLimit));

            int nextCatalogVersion = ++_catalogVersion;
            var published = new CatalogSnapshot(slots, metas, byId, byHash, catalog, ver, nextCatalogVersion);
            Volatile.Write(ref _catalog, published);

            int modSlots = slots.Count(s => !string.Equals(s.ModId, "vanilla", StringComparison.OrdinalIgnoreCase));
            _log($"catalog ready ({slots.Count} slots: {modSlots} mod orbs, {slots.Count - modSlots} vanilla, {leceIconsById.Count} LECE icon overlay(s))");
            return published;
        }
    }

    static string CleanDesc(string s) =>
        string.IsNullOrEmpty(s) ? "" : s.Replace("\r", "").Replace("\n", " ").Trim();

    static bool IsFungibleCurrencyItem(Item item, string modId) =>
        item.Rarity == ItemRarity.Normal
        && !item.Corrupted
        && !item.Mirrored
        && item.Mods.Count == 0
        && item.Sockets.Count == 0
        && (item.ScryingAreaHash is null or 0)
        // A registering mod may put display text in Item.Note (Exciting Items' Scribe's Chisel
        // always carries its tag instructions there). Vanilla currencies keep the empty-Note
        // requirement so a player's price note is not dropped by this count-only stash.
        && (string.IsNullOrEmpty(item.Note) || !string.Equals(modId, "vanilla", StringComparison.OrdinalIgnoreCase));

    static bool CanUseStash(Player player) =>
        player.StashOpen && !player.Closed && !player.LeavingArea && player.PlayerLife > 0;

    bool TryGetSlot(Player player, Item item, out SlotDef slot)
    {
        slot = null!;
        var snap = EnsureCatalog(Game.ItemsFor(player));
        return snap.ByHash.TryGetValue(item.TypeHash, out slot!) && IsFungibleCurrencyItem(item, slot.ModId);
    }

    // ---- Persistence via AccountStash.ModuleData (zero STJ type caching, migrates legacy qol key) ----

    static Dictionary<string, long> ParseCountsJson(string? raw)
    {
        var counts = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return counts;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return counts;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt64(out long v) && v > 0)
                    counts[prop.Name] = v;
            }
        }
        catch (JsonException)
        {
        }
        return counts;
    }

    static string SerializeCountsJson(Dictionary<string, long> counts)
    {
        var buffer = new ArrayBufferWriter<byte>(Math.Max(64, counts.Count * 48));
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            foreach (var (k, v) in counts)
            {
                if (v > 0) w.WriteNumber(k, v);
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    static Dictionary<string, long> ReadCounts(AccountStash stash)
    {
        var counts = ParseCountsJson(stash.ModuleData(StorageKey));
        string? legacy = stash.ModuleData(LegacyStorageKey);
        if (!string.IsNullOrWhiteSpace(legacy))
        {
            foreach (var (k, v) in ParseCountsJson(legacy))
                counts[k] = counts.GetValueOrDefault(k) + v;
        }
        return counts;
    }

    static void ApplyCountDeltasInTx(AccountStash stash, IReadOnlyDictionary<string, long> deltas, bool rejectUnderflow = false)
    {
        Dictionary<string, long>? migrated = null;
        string? legacy = stash.ModuleData(LegacyStorageKey);
        if (!string.IsNullOrWhiteSpace(legacy))
        {
            migrated = ParseCountsJson(legacy);
            stash.ChangeModuleData(LegacyStorageKey, _ => "");
        }

        stash.ChangeModuleData(StorageKey, old =>
        {
            var counts = ParseCountsJson(old);
            if (migrated is not null)
            {
                foreach (var (k, v) in migrated)
                    counts[k] = counts.GetValueOrDefault(k) + v;
            }
            foreach (var (k, d) in deltas)
            {
                long next = counts.GetValueOrDefault(k) + d;
                if (rejectUnderflow && next < 0)
                    throw new InvalidOperationException($"Expanded Currencies balance underflow for '{k}'");
                if (next <= 0) counts.Remove(k);
                else counts[k] = next;
            }
            return SerializeCountsJson(counts);
        });
    }

    void MarkStateChanged() => Interlocked.Increment(ref _stateVersion);

    // ---- External deposit hook (called softly by qol Deposit All or other mods via AppDomain) ----

    async Task<bool> TryDepositExternalAsync(Player player, InventoryItem it)
    {
        if (!CanUseStash(player)) return false;
        if (!TryGetSlot(player, it.Item, out var slot)) return false;
        var items = Game.ItemsOf(player);
        var stash = Game.PersonalStashOf(player);

        var (row, removed, amount) = Saves.Atomically(() =>
        {
            if (items.RowOf(it.Id) is not byte r) return ((byte)0, (InventoryItem?)null, 0L);
            if (items.Remove(r, it.Id) is not { } rem) return ((byte)0, (InventoryItem?)null, 0L);
            long amt = Math.Max(1, (int)rem.Item.StackSize);
            ApplyCountDeltasInTx(stash, new Dictionary<string, long>(1, StringComparer.OrdinalIgnoreCase) { [slot.Id] = amt });
            return (r, (InventoryItem?)rem, amt);
        });
        if (removed is null) return false;

        MarkStateChanged();
        await Program.Send(player,
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), [removed.Id], []),
            $"expandedcurrencies: deposited {amount}x {slot.Name}").ConfigureAwait(false);
        await PushCountsIfReadyAsync(player).ConfigureAwait(false);
        return true;
    }

    /// <summary>Direct item deposit hook (called by QoL auto-stash when picking up a ground drop directly).</summary>
    async Task<bool> TryDepositItemExternalAsync(Player player, Item item)
    {
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return false;
        if (!TryGetSlot(player, item, out var slot)) return false;
        long amount = Math.Max(1, (int)item.StackSize);
        var stash = Game.PersonalStashOf(player);
        Saves.Atomically(() => ApplyCountDeltasInTx(stash, new Dictionary<string, long>(1, StringComparer.OrdinalIgnoreCase) { [slot.Id] = amount }));
        MarkStateChanged();
        await PushCountsIfReadyAsync(player).ConfigureAwait(false);
        return true;
    }

    // ---- Server-side Ctrl+LMB / Ctrl+RMB packet interception ----

    async Task<bool> HandleMoveToTabAsync(Player player, byte[] bytes)
    {
        if (!CanUseStash(player)) return false;
        var move = InstanceStash.ReadMoveToTab(bytes);
        if (move.Kind != InstanceStash.Personal) return false;
        bool moveAll = (move.Flags & InstanceStash.MoveAllOfType) != 0;
        return await TryQuickStashAsync(player, move.ItemId, moveAll, affinityNotify: null).ConfigureAwait(false);
    }

    async Task<bool> HandleMoveToAffinityAsync(Player player, byte[] bytes)
    {
        if (!CanUseStash(player)) return false;
        var move = InstanceStash.ReadMoveToAffinityTab(bytes);
        bool moveAll = (move.Flags & InstanceStash.MoveAllOfType) != 0;
        (ushort Tab, byte Affinity)? notify = move.Tabs is [var first, ..] ? first : null;
        return await TryQuickStashAsync(player, move.ItemId, moveAll, notify).ConfigureAwait(false);
    }

    async Task<bool> TryQuickStashAsync(Player player, uint itemId, bool moveAll, (ushort Tab, byte Affinity)? affinityNotify)
    {
        if (!CanUseStash(player)) return false;
        var items = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        var snap = EnsureCatalog(catalog);
        var stash = Game.PersonalStashOf(player);

        var (row, slotName, gone, total) = Saves.Atomically(() =>
        {
            if (items.RowOf(itemId) is not byte r || r is not (MainRow or ExpandedRow))
                return ((byte)0, "", (List<uint>?)null, 0L);
            var clicked = items.Items(r).FirstOrDefault(i => i.Id == itemId);
            if (clicked is null || !snap.ByHash.TryGetValue(clicked.Item.TypeHash, out var slot) || !IsFungibleCurrencyItem(clicked.Item, slot.ModId))
                return ((byte)0, "", (List<uint>?)null, 0L);

            var targets = moveAll
                ? items.Items(r).Where(i => i.Item.TypeHash == clicked.Item.TypeHash && IsFungibleCurrencyItem(i.Item, slot.ModId)).ToList()
                : [clicked];

            var removedIds = new List<uint>(targets.Count);
            long sum = 0;
            foreach (var t in targets)
            {
                if (items.Remove(r, t.Id) is { } removed)
                {
                    removedIds.Add(removed.Id);
                    sum += Math.Max(1, (int)removed.Item.StackSize);
                }
            }
            if (removedIds.Count == 0 || sum <= 0) return ((byte)0, "", (List<uint>?)null, 0L);
            ApplyCountDeltasInTx(stash, new Dictionary<string, long>(1, StringComparer.OrdinalIgnoreCase) { [slot.Id] = sum });
            return (r, slot.Name, removedIds, sum);
        });
        if (gone is null || gone.Count == 0) return false;

        MarkStateChanged();
        await Program.Send(player,
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), gone, []),
            $"expandedcurrencies: quick-stashed {total}x {slotName}").ConfigureAwait(false);

        if (affinityNotify is var (tab, aff))
        {
            await Program.Send(player,
                InstanceStash.EncodeAffinityMoveResult(true, tab, 0, aff, InstanceStash.Personal),
                $"expandedcurrencies: affinity ack for {slotName}").ConfigureAwait(false);
        }

        await PushCountsIfReadyAsync(player).ConfigureAwait(false);
        return true;
    }

    // ---- Deposit / Put / Take core operations ----

    async Task<(long Units, int Kinds, string Message)> DepositAllAsync(Player player)
    {
        if (!player.StashOpen) return (0, 0, "请先打开仓库。");
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return (0, 0, "当前无法使用仓库。");
        var items = Game.ItemsOf(player);
        var snap = EnsureCatalog(Game.ItemsFor(player));
        var stash = Game.PersonalStashOf(player);

        var (deltas, totalUnits, changesByRow) = Saves.Atomically(() =>
        {
            var d = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            long units = 0;
            byte[] scanRows = [MainRow, ExpandedRow];
            var rows = new List<(byte Row, List<uint> Gone)>();

            foreach (byte row in scanRows)
            {
                var gone = new List<uint>();
                foreach (var it in items.Items(row).ToList())
                {
                    if (!snap.ByHash.TryGetValue(it.Item.TypeHash, out var slot) || !IsFungibleCurrencyItem(it.Item, slot.ModId)) continue;
                    if (_keepNames.Contains(slot.Name) || _keepNames.Contains(ExpandedCurrenciesZh.Name(slot.Id, slot.Name))) continue;
                    if (items.Remove(row, it.Id) is not { } removed) continue;
                    long amt = Math.Max(1, (int)removed.Item.StackSize);
                    gone.Add(removed.Id);
                    d[slot.Id] = d.GetValueOrDefault(slot.Id) + amt;
                    units += amt;
                }
                if (gone.Count > 0) rows.Add((row, gone));
            }

            if (units > 0)
                ApplyCountDeltasInTx(stash, d);
            return (d, units, rows);
        });

        if (totalUnits == 0)
            return (0, 0, "背包中没有可存入的扩展通货。");

        MarkStateChanged();
        foreach (var (row, gone) in changesByRow)
        {
            await Program.Send(player,
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), gone, []),
                $"expandedcurrencies: deposited {totalUnits} units ({deltas.Count} kinds)").ConfigureAwait(false);
        }

        await PushCountsIfReadyAsync(player).ConfigureAwait(false);
        string msg = $"已存入 {totalUnits} 个扩展通货（共 {deltas.Count} 种）。";
        return (totalUnits, deltas.Count, msg);
    }

    async Task PutOneTypeAsync(Player player, string metadataId, bool allStacks)
    {
        if (!player.StashOpen)
        {
            await NotifyPlayerAsync(player, "请先打开仓库。", "warning").ConfigureAwait(false);
            return;
        }
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return;
        var snap = EnsureCatalog(Game.ItemsFor(player));
        if (!snap.ById.TryGetValue(metadataId, out var slot)) return;
        var items = Game.ItemsOf(player);
        var stash = Game.PersonalStashOf(player);

        var (changesByRow, total) = Saves.Atomically(() =>
        {
            byte[] scanRows = [MainRow, ExpandedRow];
            var rows = new List<(byte Row, List<uint> Gone)>();
            long sum = 0;

            foreach (byte row in scanRows)
            {
                var matches = items.Items(row)
                    .Where(i => i.Item.TypeHash == slot.TypeHash && IsFungibleCurrencyItem(i.Item, slot.ModId))
                    .ToList();
                if (matches.Count == 0) continue;
                if (!allStacks) matches = [matches[0]];
                var gone = new List<uint>(matches.Count);
                foreach (var it in matches)
                {
                    if (items.Remove(row, it.Id) is { } removed)
                    {
                        gone.Add(removed.Id);
                        sum += Math.Max(1, (int)removed.Item.StackSize);
                    }
                }
                if (gone.Count > 0)
                {
                    rows.Add((row, gone));
                    if (!allStacks) break;
                }
            }

            if (sum > 0)
                ApplyCountDeltasInTx(stash, new Dictionary<string, long>(1, StringComparer.OrdinalIgnoreCase) { [slot.Id] = sum });
            return (rows, sum);
        });

        if (total == 0) return;

        MarkStateChanged();
        foreach (var (row, gone) in changesByRow)
        {
            await Program.Send(player,
                InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), items.NextRevision(row), gone, []),
                $"expandedcurrencies: stored {total}x {slot.Name}").ConfigureAwait(false);
        }

        await PushCountsIfReadyAsync(player).ConfigureAwait(false);
    }

    async Task<(long Taken, string? Error)> TakeAsync(Player player, string metadataId, int requested)
    {
        if (!player.StashOpen) return (0, "请先打开仓库。");
        if (player.Closed || player.LeavingArea || player.PlayerLife == 0) return (0, "当前无法使用仓库。");
        var catalog = Game.ItemsFor(player);
        var snap = EnsureCatalog(catalog);
        if (catalog.Find(metadataId) is not { Supported: true } baseType)
            return (0, $"未知通货“{metadataId}”。");
        string currencyName = ExpandedCurrenciesZh.Name(baseType.Id, baseType.Name);
        string storedModId = snap.ById.TryGetValue(baseType.Id, out var storedSlot) ? storedSlot.ModId : "vanilla";

        var stash = Game.PersonalStashOf(player);
        var items = Game.ItemsOf(player);
        int maxPerStack = Math.Clamp(baseType.MaxStack > 0 ? baseType.MaxStack : 1, 1, ushort.MaxValue);
        int want = requested <= 0 ? Math.Min(maxPerStack, 20) : requested;

        var (placedTotal, error, goneList, addedList) = Saves.Atomically(() =>
        {
            var counts = ReadCounts(stash);
            long have = counts.GetValueOrDefault(baseType.Id);
            if (have <= 0) return (0L, $"没有已存储的{currencyName}。", (List<uint>?)null, (List<InventoryItem>?)null);

            long toTake = Math.Min(have, Math.Min(want, maxPerStack));
            if (toTake <= 0) return (0L, (string?)null, (List<uint>?)null, (List<InventoryItem>?)null);

            var added = new List<InventoryItem>();
            var gone = new List<uint>();
            long placed = 0;

            if (maxPerStack > 1)
            {
                foreach (var existing in items.Items(MainRow).ToList())
                {
                    if (placed >= toTake) break;
                    if (existing.Item.TypeHash != baseType.Hash || !IsFungibleCurrencyItem(existing.Item, storedModId)) continue;
                    int room = maxPerStack - existing.Item.StackSize;
                    if (room <= 0) continue;
                    int add = (int)Math.Min(room, toTake - placed);
                    var updated = existing.Item with { StackSize = (ushort)(existing.Item.StackSize + add) };
                    if (items.Change(MainRow, existing.Id, _ => updated) is { } changed)
                    {
                        gone.Add(existing.Id);
                        added.Add(changed);
                        placed += add;
                    }
                }
            }

            if (placed < toTake)
            {
                int rem = (int)(toTake - placed);
                if (items.FreeCell(MainRow, baseType.Width, baseType.Height, Game.ShapeOf) is var (fx, fy))
                {
                    var created = ItemCatalog.Create(baseType) with { StackSize = (ushort)rem };
                    added.Add(items.Add(MainRow, fx, fy, created));
                    placed += rem;
                }
            }

            if (placed <= 0)
                return (0L, "背包已满。", (List<uint>?)null, (List<InventoryItem>?)null);

            ApplyCountDeltasInTx(stash, new Dictionary<string, long>(1, StringComparer.OrdinalIgnoreCase) { [baseType.Id] = -placed }, rejectUnderflow: true);
            return (placed, (string?)null, gone, added);
        });

        if (error is not null || placedTotal <= 0 || goneList is null || addedList is null)
            return (0, error);

        MarkStateChanged();
        await Program.Send(player,
            InstanceItems.InventoryChange(PlayerInventories.InventoryId(MainRow), items.NextRevision(MainRow), goneList, addedList),
            $"expandedcurrencies: withdrew {placedTotal}x {baseType.Name}").ConfigureAwait(false);

        await PushCountsIfReadyAsync(player).ConfigureAwait(false);
        return (placedTotal, null);
    }

    // ---- LECE HostRuleset message handlers ----

    async Task OnPluginReadyAsync(IClientChannel channel)
    {
        // The client keeps its catalog across area connections. Its Load/AreaEntered sync sends the version it
        // already has, and HandleActionAsync only sends the 285-slot catalog (10 chunks, ~333 KB) when it is stale.
        // Always passing 0 here made every area connection resend the whole catalog inside the handshake,
        // blocking the server for ~1.2-1.3 s and producing a large network spike. Push only the small counts
        // snapshot on handshake; a fresh client has no catalog version and its own sync requests the catalog.
        await SendCatalogAndCountsAsync(channel, clientCatalogVersion: 0, includeCatalog: false).ConfigureAwait(false);
    }

    async Task HandleActionAsync(IClientChannel channel, ExpandedActionRequest req)
    {
        Player player = channel.Player;
        if (player.Closed || player.LeavingArea) return;

        switch (req.Action.ToLowerInvariant())
        {
            case "sync":
                await SendCatalogAndCountsAsync(channel, req.CatalogVersion).ConfigureAwait(false);
                break;
            case "deposit":
            {
                var (_, _, msg) = await DepositAllAsync(player).ConfigureAwait(false);
                await _bridge.SendToastAsync(channel, ExpandedCurrenciesZh.Title, msg).ConfigureAwait(false);
                break;
            }
            case "take":
                if (!string.IsNullOrEmpty(req.Id))
                {
                    var (_, err) = await TakeAsync(player, req.Id, req.Count).ConfigureAwait(false);
                    if (err is not null)
                        await _bridge.SendToastAsync(channel, ExpandedCurrenciesZh.Title, err, "warning").ConfigureAwait(false);
                }
                break;
            case "put":
                if (!string.IsNullOrEmpty(req.Id))
                    await PutOneTypeAsync(player, req.Id, req.All).ConfigureAwait(false);
                break;
            case "item":
                if (req.ItemId != 0)
                    await TryQuickStashAsync(player, req.ItemId, req.All, affinityNotify: null).ConfigureAwait(false);
                break;
        }
    }

    async Task SendCatalogAndCountsAsync(IClientChannel channel, int clientCatalogVersion, bool includeCatalog = true)
    {
        Player player = channel.Player;
        if (player.Closed || player.LeavingArea) return;

        var catalog = Game.ItemsFor(player);
        var snap = EnsureCatalog(catalog);

        int ver = snap.CatalogVersion;
        if (includeCatalog && clientCatalogVersion != ver)
        {
            var metas = new List<ExpandedSlotMeta>(snap.SlotMetas.Count);
            foreach (var m in snap.SlotMetas)
            {
                metas.Add(new ExpandedSlotMeta(
                    m.Id,
                    ExpandedCurrenciesZh.Name(m.Id, m.Name),
                    ExpandedCurrenciesZh.Category(m.Cat),
                    m.Mod,
                    m.Icon,
                    ExpandedCurrenciesZh.Description(m.Id, m.Desc),
                    m.MaxStack));
            }
            int totalChunks = Math.Max(1, (metas.Count + CatalogChunkSize - 1) / CatalogChunkSize);
            for (int c = 0; c < totalChunks; c++)
            {
                int start = c * CatalogChunkSize;
                int count = Math.Min(CatalogChunkSize, Math.Max(0, metas.Count - start));
                var slice = metas.GetRange(start, count);
                await _bridge.SendCatalogChunkAsync(channel, ver, c, totalChunks, slice).ConfigureAwait(false);
            }
        }

        await SendCountsAsync(channel, catalog).ConfigureAwait(false);
    }

    async Task PushCountsIfReadyAsync(Player player)
    {
        if (player.Closed || player.LeavingArea || !_bridge.HasPlugin(player)) return;
        await SendCountsAsync(Client.For(player), Game.ItemsFor(player)).ConfigureAwait(false);
    }

    async Task SendCountsAsync(IClientChannel channel, ItemCatalog catalog)
    {
        Player player = channel.Player;
        var snap = EnsureCatalog(catalog);
        var counts = ReadCounts(Game.PersonalStashOf(player));

        int storedKinds = 0;
        long totalUnits = 0;
        List<ExpandedSlotMeta>? extraSlots = null;

        foreach (var (id, count) in counts)
        {
            if (count <= 0) continue;
            storedKinds++;
            totalUnits += count;
            if (!snap.ById.ContainsKey(id) && catalog.Find(id) is { Supported: true } bt)
            {
                extraSlots ??= [];
                extraSlots.Add(new ExpandedSlotMeta(
                    id,
                    ExpandedCurrenciesZh.Name(id, bt.Name),
                    ExpandedCurrenciesZh.Category("Stored"),
                    "saved",
                    "",
                    ExpandedCurrenciesZh.Description(id, ""),
                    Math.Max(1, (int)bt.MaxStack)));
            }
        }

        long rev = Interlocked.Read(ref _stateVersion);
        string toggleKeybind = (_choices.Keybinds?.Toggle ?? "").Trim();
        await _bridge.SendCountsUpdateAsync(channel, rev, snap.CatalogVersion, storedKinds, totalUnits, counts, extraSlots, toggleKeybind).ConfigureAwait(false);
    }

    async Task NotifyPlayerAsync(Player player, string message, string severity = "info")
    {
        if (_bridge.HasPlugin(player))
            await _bridge.SendToastAsync(Client.For(player), ExpandedCurrenciesZh.Title, message, severity).ConfigureAwait(false);
        else
            await Program.PlayerOf(player).Tell($"{ExpandedCurrenciesZh.Title}：{message}").ConfigureAwait(false);
    }

    // ---- Graceful chat fallback (/ec) for players without LECE ----

    async Task HandleChatCommandAsync(Player player, string[] args)
    {
        var tell = Program.PlayerOf(player);
        var catalog = Game.ItemsFor(player);
        var snap = EnsureCatalog(catalog);

        string sub = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
        switch (sub)
        {
            case "status":
            {
                var counts = ReadCounts(Game.PersonalStashOf(player));
                int kinds = 0;
                long units = 0;
                foreach (var (_, v) in counts)
                {
                    if (v > 0) { kinds++; units += v; }
                }
                await tell.Tell($"{ExpandedCurrenciesZh.Title}：已存 {kinds} / {snap.Slots.Count} 种（共 {units:N0} 个）。可用命令：/ec deposit | /ec list [筛选] | /ec take <名称> [数量|stack] | /ec catalog [筛选]").ConfigureAwait(false);
                break;
            }

            case "deposit":
            {
                var (_, _, msg) = await DepositAllAsync(player).ConfigureAwait(false);
                await tell.Tell($"{ExpandedCurrenciesZh.Title}：{msg}").ConfigureAwait(false);
                break;
            }

            case "list":
            {
                string filter = args.Length > 1 ? string.Join(' ', args.Skip(1)) : "";
                var counts = ReadCounts(Game.PersonalStashOf(player));
                var lines = new List<string>();
                foreach (var (id, count) in counts.OrderByDescending(kv => kv.Value))
                {
                    if (count <= 0) continue;
                    string name = snap.ById.TryGetValue(id, out var s) ? s.Name : (catalog.Find(id)?.Name ?? id);
                    string cat = s?.Category ?? "Stored";
                    if (!string.IsNullOrEmpty(filter)
                        && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        && !ExpandedCurrenciesZh.Name(id, name).Contains(filter, StringComparison.OrdinalIgnoreCase)
                        && !cat.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        && !ExpandedCurrenciesZh.Category(cat).Contains(filter, StringComparison.OrdinalIgnoreCase)
                        && !id.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        continue;
                    lines.Add($"  {ExpandedCurrenciesZh.Name(id, name)}：{count:N0}（{ExpandedCurrenciesZh.Category(cat)}）");
                }
                if (lines.Count == 0)
                {
                    await tell.Tell(string.IsNullOrEmpty(filter)
                        ? $"{ExpandedCurrenciesZh.Title}：尚未存储任何通货。"
                        : $"{ExpandedCurrenciesZh.Title}：没有与“{filter}”匹配的已存储通货。").ConfigureAwait(false);
                    break;
                }
                await tell.Tell($"{ExpandedCurrenciesZh.Title}（共 {lines.Count} 项匹配）：").ConfigureAwait(false);
                foreach (string line in lines.Take(25))
                    await tell.Tell(line).ConfigureAwait(false);
                if (lines.Count > 25)
                    await tell.Tell($"  ……还有 {lines.Count - 25} 项（请使用 /ec list <筛选> 缩小范围）。").ConfigureAwait(false);
                break;
            }

            case "catalog":
            {
                string filter = args.Length > 1 ? string.Join(' ', args.Skip(1)) : "";
                var matches = snap.Slots
                    .Where(s => string.IsNullOrEmpty(filter)
                        || s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || ExpandedCurrenciesZh.Name(s.Id, s.Name).Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || s.Category.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || ExpandedCurrenciesZh.Category(s.Category).Contains(filter, StringComparison.OrdinalIgnoreCase))
                    .Take(20)
                    .ToList();
                if (matches.Count == 0)
                {
                    await tell.Tell($"{ExpandedCurrenciesZh.Title}：没有与“{filter}”匹配的目录条目。").ConfigureAwait(false);
                    break;
                }
                await tell.Tell($"{ExpandedCurrenciesZh.Title}目录（显示 {matches.Count} 项，共 {snap.Slots.Count} 项）：").ConfigureAwait(false);
                foreach (var s in matches)
                    await tell.Tell($"  {ExpandedCurrenciesZh.Name(s.Id, s.Name)} [{ExpandedCurrenciesZh.Category(s.Category)}]").ConfigureAwait(false);
                break;
            }

            case "take":
            {
                if (args.Length < 2)
                {
                    await tell.Tell("用法：/ec take <名称> [数量|stack]").ConfigureAwait(false);
                    break;
                }
                int count = 1;
                int nameEnd = args.Length;
                if (args.Length >= 3)
                {
                    string last = args[^1];
                    if (last.Equals("stack", StringComparison.OrdinalIgnoreCase) || last.Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        count = ushort.MaxValue;
                        nameEnd = args.Length - 1;
                    }
                    else if (int.TryParse(last, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
                    {
                        count = parsed;
                        nameEnd = args.Length - 1;
                    }
                }
                string query = string.Join(' ', args[1..nameEnd]).Trim();
                var counts = ReadCounts(Game.PersonalStashOf(player));
                string? targetId = ResolveStoredId(query, counts, catalog, snap);
                if (targetId is null)
                {
                    await tell.Tell($"{ExpandedCurrenciesZh.Title}：没有与“{query}”匹配的已存储通货。").ConfigureAwait(false);
                    break;
                }
                var (taken, err) = await TakeAsync(player, targetId, count).ConfigureAwait(false);
                if (err is not null)
                    await tell.Tell($"{ExpandedCurrenciesZh.Title}：{err}").ConfigureAwait(false);
                else
                {
                    string name = snap.ById.TryGetValue(targetId, out var s) ? s.Name : (catalog.Find(targetId)?.Name ?? targetId);
                    await tell.Tell($"{ExpandedCurrenciesZh.Title}：已取出 {ExpandedCurrenciesZh.Name(targetId, name)} × {taken}。").ConfigureAwait(false);
                }
                break;
            }

            default:
                await tell.Tell("用法：/ec [status | deposit | list [筛选] | take <名称> [数量|stack] | catalog [筛选]]").ConfigureAwait(false);
                break;
        }
    }

    static string? ResolveStoredId(string query, Dictionary<string, long> counts, ItemCatalog catalog, CatalogSnapshot snap)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        if (counts.TryGetValue(query, out long direct) && direct > 0) return query;

        string? partial = null;
        foreach (var (id, count) in counts)
        {
            if (count <= 0) continue;
            string name = snap.ById.TryGetValue(id, out var s) ? s.Name : (catalog.Find(id)?.Name ?? id);
            string displayName = ExpandedCurrenciesZh.Name(id, name);
            if (name.Equals(query, StringComparison.OrdinalIgnoreCase) || displayName.Equals(query, StringComparison.OrdinalIgnoreCase)) return id;
            if (partial is null && (name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || displayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || id.Contains(query, StringComparison.OrdinalIgnoreCase)))
                partial = id;
        }
        return partial;
    }
}
