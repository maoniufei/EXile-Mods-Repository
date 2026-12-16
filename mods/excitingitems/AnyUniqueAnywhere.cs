using System.Collections;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

/// <summary>Allows normal unique drops from any source to roll any equippable unique in the game (including
/// boss, pinnacle, replica, and league uniques) before Twisted Replica rolling is decided.</summary>
sealed record AnyUniqueChoices(
    bool Enabled = false,
    bool RespectDropLevel = false,
    bool IncludeReplicas = true,
    bool IncludeCorrupted = true);

public sealed partial class ExcitingItemsMod
{
    readonly ConditionalWeakTable<Item, object> _skipAnyUnique = new();

    sealed record BossDropMeta(double BestChance, bool AllUber, bool IsPinnacle);

    sealed record AnyUniqueEntry(
        string Key,
        string DisplayName,
        int Tier,
        double RawWeight,
        bool IsReplica,
        bool IsCorrupted,
        bool IsEncounterOnly,
        bool IsAtlas,
        int BaseDropLevel,
        UniqueCatalog.Definition Rep,
        UniqueCatalog.Definition[] Definitions);

    sealed class AnyUniquePoolCache(
        ItemCatalog catalog,
        UniqueCatalog uniques,
        ItemDrops drops,
        object? snapshot,
        List<AnyUniqueEntry> entries,
        Dictionary<uint, List<UniqueCatalog.Definition>> byNameWord)
    {
        public ItemCatalog Catalog => catalog;
        public UniqueCatalog Uniques => uniques;
        public ItemDrops Drops => drops;
        public object? Snapshot => snapshot;
        public List<AnyUniqueEntry> Entries => entries;
        public Dictionary<uint, List<UniqueCatalog.Definition>> ByNameWord => byNameWord;
    }

    sealed class VaalforgedSharesCache(
        DateTime settingsStamp,
        DateTime userStamp,
        Dictionary<string, double> shares)
    {
        public DateTime SettingsStamp => settingsStamp;
        public DateTime UserStamp => userStamp;
        public Dictionary<string, double> Shares => shares;
    }

    static readonly HashSet<string> ExcludedAnyUniqueClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Map", "MapKey", "AtlasRelic", "Relic", "SanctumRelic", "SanctumSpecialRelic",
        "QuestItem", "StackableCurrency", "MapFragment", "MiscMapItem"
    };

    static readonly HashSet<string> AnyUniqueT1Chase = new(StringComparer.OrdinalIgnoreCase)
    {
        "Original Sin", "Progenesis", "Nimis", "Sublime Vision", "Ashes of the Stars",
        "Crystallised Omniscience", "Forbidden Flame", "Forbidden Flesh", "Voices",
        "The Adorned", "Hateforge", "Stasis Prison", "Stranglegasp", "Uul-Netol's Vow",
        "Wine of the Prophet", "Svalinn", "The Light of Meaning", "Bound By Destiny",
        "The Utmost", "Oriath's End", "The Eternity Shroud", "Replica Headhunter",
        "Replica Alberon's Warpath", "Replica Farrul's Fur", "Emperor's Mastery",
        "Emperor's Might", "Emperor's Cunning", "Emperor's Wit", "That Which Was Taken",
        "Eyes of the Greatwolf", "Amanamu's Gaze", "Tecrod's Gaze", "Ulaman's Gaze",
        "Kingmaker", "Starcaller", "Atziri's Rule"
    };

    static readonly HashSet<string> AnyUniqueT2Chase = new(StringComparer.OrdinalIgnoreCase)
    {
        "Watcher's Eye", "Melding of the Flesh", "Bottled Faith", "Rational Doctrine",
        "Aul's Uprising", "The Saviour", "Voidforge", "Starforge", "Echoforge",
        "Atziri's Disfavour", "Atziri's Reflection", "Atziri's Acuity", "The Celestial Brace",
        "Festering Resentment", "The Tempest Rising", "Dying Sun", "Thread of Hope",
        "Impossible Escape", "Dissolution of the Flesh", "Annihilation's Approach",
        "Ravenous Passion", "The Gluttonous Tide", "Hands of the High Templar",
        "Crown of the Inward Eye", "Indigon", "Impresence", "Leadership's Price",
        "Farrul's Fur", "Shroud of the Lightless", "Precursor's Emblem",
        "Garb of the Ephemeral", "Doppelgänger Guise", "Brutal Restraint", "Elegant Hubris",
        "Glorious Vanity", "Lethal Pride", "Militant Faith", "Balance of Terror",
        "Calamitous Visions", "Replica Badge of the Brotherhood",
        "Replica Shroud of the Lightless", "Replica Atziri's Acuity"
    };

    static readonly string[] PinnacleBossMarkers =
    [
        "TheShaperBoss", "TheElder", "AtlasExile5", "MavenBrainBoss",
        "CleansingBoss", "ConsumeBoss", "Atziri", "SynthesisVenarius",
        "IgnoranceBoss", "AngerBoss", "BenevolenceBoss", "BlackStar", "DoomBoss"
    ];

    // Vanilla fallback relative weights by tier T0..T5 for encounter-only or unweighted uniques.
    static readonly double[] AnyUniqueTierDefaultWeights = [0.0012, 0.005, 0.02, 0.08, 0.25, 0.65];

    AnyUniquePoolCache? _anyUniquePool;
    VaalforgedSharesCache? _vfSharesCache;
    readonly object _anyUniqueLock = new();

    static object? CurrentDropSnapshot()
    {
        var type = typeof(GameEvents).Assembly.GetType("DropDataProvider");
        object? provider = type?.GetProperty("Default")?.GetValue(null);
        return provider?.GetType().GetProperty("Current")?.GetValue(provider);
    }

    static bool IsPinnacleBossId(string bossId)
    {
        foreach (string marker in PinnacleBossMarkers)
            if (bossId.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    (Dictionary<string, string> RawTiers, Dictionary<string, BossDropMeta> BossMeta) ReadSnapshotMetadata(object? snapshot)
    {
        var rawTiers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var bossMeta = new Dictionary<string, BossDropMeta>(StringComparer.OrdinalIgnoreCase);
        if (snapshot is null) return (rawTiers, bossMeta);

        try
        {
            var snapType = snapshot.GetType();
            if (snapType.GetProperty("UniqueDropLevelsOrEmpty")?.GetValue(snapshot) is IDictionary tierDict)
            {
                foreach (DictionaryEntry de in tierDict)
                {
                    if (de.Key is string k && de.Value is { } row
                        && row.GetType().GetProperty("Tier")?.GetValue(row) is string t)
                    {
                        rawTiers[UniqueCatalog.NameKey(k)] = t;
                    }
                }
            }

            var groupTotals = new Dictionary<(string BossId, string PoolGroup), double>();
            var poolRows = new List<(string BossId, string PoolGroup, string ItemId, double Weight, bool Uber)>();

            if (snapType.GetProperty("BossPoolsOrEmpty")?.GetValue(snapshot) is IDictionary poolsDict)
            {
                foreach (DictionaryEntry de in poolsDict)
                {
                    if (de.Value is not IEnumerable list) continue;
                    foreach (object? row in list)
                    {
                        if (row is null) continue;
                        var rt = row.GetType();
                        string bossId = rt.GetProperty("BossId")?.GetValue(row) as string ?? "";
                        string poolGroup = rt.GetProperty("PoolGroup")?.GetValue(row) as string ?? "";
                        string itemId = rt.GetProperty("ItemId")?.GetValue(row) as string ?? "";
                        object? wObj = rt.GetProperty("WeightOrChance")?.GetValue(row);
                        bool uber = rt.GetProperty("UberOnly")?.GetValue(row) is bool u && u;
                        if (wObj is null || bossId.Length == 0 || itemId.Length == 0) continue;
                        double w = Convert.ToDouble(wObj, CultureInfo.InvariantCulture);
                        var key = (bossId, poolGroup);
                        groupTotals[key] = groupTotals.GetValueOrDefault(key) + w;
                        if (!itemId.StartsWith("Metadata/", StringComparison.Ordinal))
                            poolRows.Add((bossId, poolGroup, itemId, w, uber));
                    }
                }
            }

            foreach (var (bossId, poolGroup, itemId, w, uber) in poolRows)
            {
                double ch = poolGroup.Contains("independent", StringComparison.OrdinalIgnoreCase)
                    ? w
                    : w / Math.Max(1e-9, groupTotals.GetValueOrDefault((bossId, poolGroup)));
                bool pin = IsPinnacleBossId(bossId);
                string key = UniqueCatalog.NameKey(itemId);
                if (!bossMeta.TryGetValue(key, out var prev))
                {
                    bossMeta[key] = new BossDropMeta(ch, uber, pin);
                }
                else
                {
                    bossMeta[key] = new BossDropMeta(
                        Math.Max(prev.BestChance, ch),
                        prev.AllUber && uber,
                        prev.IsPinnacle || pin);
                }
            }

            if (snapType.GetProperty("BossItems")?.GetValue(snapshot) is IDictionary itemsDict)
            {
                foreach (DictionaryEntry de in itemsDict)
                {
                    if (de.Value is not { } row) continue;
                    var rt = row.GetType();
                    if (rt.GetProperty("Enabled")?.GetValue(row) is bool en && !en) continue;
                    string bossId = rt.GetProperty("BossId")?.GetValue(row) as string ?? "";
                    string itemId = rt.GetProperty("ItemId")?.GetValue(row) as string ?? "";
                    object? chObj = rt.GetProperty("Chance")?.GetValue(row);
                    if (chObj is null || bossId.Length == 0 || itemId.Length == 0
                        || itemId.StartsWith("Metadata/", StringComparison.Ordinal))
                        continue;
                    double ch = Convert.ToDouble(chObj, CultureInfo.InvariantCulture);
                    bool pin = IsPinnacleBossId(bossId);
                    string key = UniqueCatalog.NameKey(itemId);
                    if (!bossMeta.TryGetValue(key, out var prev))
                    {
                        bossMeta[key] = new BossDropMeta(ch, false, pin);
                    }
                    else
                    {
                        bossMeta[key] = new BossDropMeta(
                            Math.Max(prev.BestChance, ch),
                            false,
                            prev.IsPinnacle || pin);
                    }
                }
            }
        }
        catch (Exception e)
        {
            _log($"AnyUniqueAnywhere: boss metadata skipped: {e.Message}");
        }

        return (rawTiers, bossMeta);
    }

    static int ClassifyAnyUniqueTier(string name, string rawTier, double rawWeight, BossDropMeta? boss)
    {
        if (rawTier.Length == 2 && rawTier[0] == 'T' && rawTier[1] is >= '0' and <= '5')
            return rawTier[1] - '0';
        if (rawTier == "TF")
            return 1;
        if (AnyUniqueT1Chase.Contains(name))
            return 1;
        if (AnyUniqueT2Chase.Contains(name))
            return 2;

        if (boss is { } b)
        {
            if (b.AllUber && b.BestChance <= 0.06) return 1;
            if (b.AllUber && b.BestChance <= 0.20) return 2;
            if (b.IsPinnacle && b.BestChance <= 0.05) return 1;
            if (b.IsPinnacle && b.BestChance <= 0.20) return 2;
            if (b.BestChance <= 0.03) return 1;
            if (b.BestChance <= 0.12) return 2;
            if (b.IsPinnacle) return 3;
            return b.BestChance <= 0.35 ? 3 : 4;
        }

        if (rawWeight > 0)
        {
            if (rawWeight <= 0.004) return 1;
            if (rawWeight <= 0.015) return 2;
            if (rawWeight <= 0.08) return 3;
            if (rawWeight <= 0.25) return 4;
            return 5;
        }

        return 3;
    }

    AnyUniquePoolCache GetAnyUniquePool(Player player)
    {
        var catalog = Game.ItemsFor(player);
        var uniques = Game.UniquesFor(player);
        var drops = Game.DropsFor(player);
        object? snapshot = CurrentDropSnapshot();

        var cached = _anyUniquePool;
        if (cached is not null
            && ReferenceEquals(cached.Catalog, catalog)
            && ReferenceEquals(cached.Uniques, uniques)
            && ReferenceEquals(cached.Drops, drops)
            && ReferenceEquals(cached.Snapshot, snapshot))
        {
            return cached;
        }

        lock (_anyUniqueLock)
        {
            cached = _anyUniquePool;
            if (cached is not null
                && ReferenceEquals(cached.Catalog, catalog)
                && ReferenceEquals(cached.Uniques, uniques)
                && ReferenceEquals(cached.Drops, drops)
                && ReferenceEquals(cached.Snapshot, snapshot))
            {
                return cached;
            }

            var (rawTiers, bossMeta) = ReadSnapshotMetadata(snapshot);
            var byWord = new Dictionary<uint, List<UniqueCatalog.Definition>>();
            var groups = new Dictionary<string, List<(UniqueCatalog.Definition Def, ItemCatalog.BaseType Type)>>(StringComparer.OrdinalIgnoreCase);

            foreach (var def in uniques.All)
            {
                if (uniques.NameWord(def) is uint nw)
                {
                    if (!byWord.TryGetValue(nw, out var wordList)) byWord[nw] = wordList = [];
                    wordList.Add(def);
                }

                if (catalog.Find(def.BaseTypeId) is not { Supported: true } bt) continue;
                if (ExcludedAnyUniqueClasses.Contains(bt.Class)) continue;

                string key = UniqueCatalog.NameKey(def.Name);
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
                list.Add((def, bt));
            }

            var entries = new List<AnyUniqueEntry>(groups.Count);
            foreach (var (key, list) in groups)
            {
                var (rep, repType) = list[0];
                string rawTier = rawTiers.GetValueOrDefault(key, "");
                double rawWeight = drops.UniqueWeight(rep.Name);
                bossMeta.TryGetValue(key, out var boss);
                int tier = ClassifyAnyUniqueTier(rep.Name, rawTier, rawWeight, boss);
                bool isReplica = rep.Name.StartsWith("Replica ", StringComparison.OrdinalIgnoreCase);
                bool isAtlas = list.Any(x => x.Type.Tags.Contains("atlas_base_type"));
                int baseDropLevel = list.Min(x => Math.Max(1, x.Type.DropLevel));
                entries.Add(new AnyUniqueEntry(
                    key,
                    rep.Name,
                    tier,
                    rawWeight,
                    isReplica,
                    rep.Corrupted,
                    rep.EncounterOnly,
                    isAtlas,
                    baseDropLevel,
                    rep,
                    [.. list.Select(x => x.Def)]));
            }

            return _anyUniquePool = new AnyUniquePoolCache(catalog, uniques, drops, snapshot, entries, byWord);
        }
    }

    static DateTime FileStamp(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;

    Dictionary<string, double>? ReadVaalforgedUniqueShares(out bool active)
    {
        if (!Program.ServerMods.IsLoaded("vaalforged-drop"))
        {
            active = false;
            return null;
        }
        active = true;

        string modsRoot = Directory.GetParent(_folder)?.FullName ?? Path.Combine("Mods", "Binaries");
        string settingsPath = Path.Combine(modsRoot, "vaalforged-drop", "settings.json");
        string userPath = Path.Combine("data", "mods", "vaalforged-drop.json");
        DateTime sStamp = FileStamp(settingsPath);
        DateTime uStamp = FileStamp(userPath);

        var cached = _vfSharesCache;
        if (cached is not null && cached.SettingsStamp == sStamp && cached.UserStamp == uStamp)
            return cached.Shares;

        var shares = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(settingsPath))
            {
                using var sDoc = JsonDocument.Parse(File.ReadAllText(settingsPath));
                if (sDoc.RootElement.TryGetProperty("settings", out var sRoot)
                    && sRoot.TryGetProperty("uniques", out var uProp)
                    && uProp.TryGetProperty("default", out var defObj)
                    && defObj.ValueKind == JsonValueKind.Object)
                {
                    foreach (var p in defObj.EnumerateObject())
                        if (p.Value.TryGetDouble(out double v) && v > 0)
                            shares[UniqueCatalog.NameKey(p.Name)] = v;
                }
            }

            if (File.Exists(userPath))
            {
                using var uDoc = JsonDocument.Parse(File.ReadAllText(userPath));
                bool freeMode = uDoc.RootElement.TryGetProperty("freeMode", out var fm)
                    && fm.ValueKind == JsonValueKind.True;
                if (freeMode && uDoc.RootElement.TryGetProperty("uniques", out var uObj)
                    && uObj.ValueKind == JsonValueKind.Object)
                {
                    shares.Clear();
                    foreach (var p in uObj.EnumerateObject())
                        if (p.Value.TryGetDouble(out double v) && v > 0)
                            shares[UniqueCatalog.NameKey(p.Name)] = v;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _log($"AnyUniqueAnywhere: vaalforged-drop settings not read: {e.Message}");
            return null;
        }

        if (shares.Count == 0) return null;
        _vfSharesCache = new VaalforgedSharesCache(sStamp, uStamp, shares);
        return shares;
    }

    static bool IsEligibleAnyUnique(AnyUniqueEntry entry, AnyUniquePoolCache pool, int itemLevel, bool inMap, AnyUniqueChoices c)
    {
        if (!c.IncludeReplicas && entry.IsReplica) return false;
        if (!c.IncludeCorrupted && entry.IsCorrupted) return false;
        if (!c.RespectDropLevel) return true;
        if (!inMap && entry.IsAtlas) return false;
        if (!entry.IsEncounterOnly)
            return pool.Drops.IsDropEligibleUnique(entry.Rep, itemLevel);
        int floor = Math.Min(68, Math.Max(1, entry.BaseDropLevel));
        return itemLevel >= floor;
    }

    static T? PickWeighted<T>(List<(T Item, double Weight)> list, Random rng)
    {
        double total = 0;
        for (int i = 0; i < list.Count; i++)
            if (list[i].Weight > 0) total += list[i].Weight;
        if (total <= 0) return default;
        double at = rng.NextDouble() * total;
        for (int i = 0; i < list.Count; i++)
        {
            double w = list[i].Weight;
            if (w <= 0) continue;
            if (at < w) return list[i].Item;
            at -= w;
        }
        return list[^1].Item;
    }

    (Item Item, string Name, int Tier)? RollAnyUniqueAnywhere(Player player, int itemLevel, Random rng, AnyUniqueChoices c)
    {
        var pool = GetAnyUniquePool(player);
        bool inMap = Game.MapRunOf(player) is not null;
        var eligible = new List<AnyUniqueEntry>(pool.Entries.Count);
        foreach (var e in pool.Entries)
            if (IsEligibleAnyUnique(e, pool, itemLevel, inMap, c))
                eligible.Add(e);
        if (eligible.Count == 0) return null;

        var vfShares = ReadVaalforgedUniqueShares(out bool vfActive);
        AnyUniqueEntry? chosen = null;

        if (vfActive && vfShares is { Count: > 0 })
        {
            double[] tierShares = new double[6];
            for (int t = 0; t <= 5; t++)
            {
                if (vfShares.TryGetValue($"Tier {t}", out double ts) && ts > 0)
                    tierShares[t] = ts;
            }

            var namedShares = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in vfShares)
            {
                if (!k.StartsWith("Tier ", StringComparison.OrdinalIgnoreCase) && v > 0)
                    namedShares[UniqueCatalog.NameKey(k)] = v;
            }

            var byTier = new List<AnyUniqueEntry>[6];
            for (int t = 0; t <= 5; t++) byTier[t] = [];
            int[] namedCount = new int[6];
            double[] namedSum = new double[6];

            foreach (var e in eligible)
            {
                byTier[e.Tier].Add(e);
                if (namedShares.TryGetValue(e.Key, out double nw) && nw > 0)
                {
                    namedCount[e.Tier]++;
                    namedSum[e.Tier] += nw;
                    tierShares[e.Tier] += nw;
                }
            }

            var tierOptions = new List<(int Tier, double Weight)>(6);
            for (int t = 0; t <= 5; t++)
                if (byTier[t].Count > 0 && tierShares[t] > 0)
                    tierOptions.Add((t, tierShares[t]));

            if (tierOptions.Count > 0)
            {
                int pickedTier = PickWeighted(tierOptions, rng);
                var candidates = byTier[pickedTier];
                bool namedOnlyTier = namedCount[pickedTier] > 0
                    && tierShares[pickedTier] <= namedSum[pickedTier] + 1e-9;
                double fallbackNamed = namedOnlyTier
                    ? namedSum[pickedTier] / namedCount[pickedTier]
                    : AnyUniqueTierDefaultWeights[pickedTier];

                var weighted = new List<(AnyUniqueEntry Entry, double Weight)>(candidates.Count);
                foreach (var e in candidates)
                {
                    double w;
                    if (namedShares.TryGetValue(e.Key, out double nw))
                        w = nw;
                    else if (namedOnlyTier)
                        w = fallbackNamed;
                    else if (e.IsEncounterOnly || e.RawWeight <= 0)
                    {
                        double baseW = AnyUniqueTierDefaultWeights[pickedTier];
                        w = e.RawWeight > 0 ? Math.Clamp(e.RawWeight, baseW * 0.25, baseW * 4.0) : baseW;
                    }
                    else
                        w = e.RawWeight;

                    if (w > 0) weighted.Add((e, w));
                }
                chosen = PickWeighted(weighted, rng);
            }
        }

        if (chosen is null)
        {
            var weighted = new List<(AnyUniqueEntry Entry, double Weight)>(eligible.Count);
            foreach (var e in eligible)
            {
                double w = (e.RawWeight > 0 && !e.IsEncounterOnly)
                    ? e.RawWeight
                    : AnyUniqueTierDefaultWeights[e.Tier];
                if (w > 0) weighted.Add((e, w));
            }
            chosen = PickWeighted(weighted, rng);
        }

        if (chosen is null) return null;

        for (int tries = 0; tries < 3; tries++)
        {
            var def = chosen.Definitions[rng.Next(chosen.Definitions.Length)];
            if (pool.Uniques.Create(def with { ItemLevel = (byte)Math.Clamp(itemLevel, 1, 100) }, rng) is not { } created)
                continue;
            var outType = pool.Catalog.ByHash(created.TypeHash);
            if (outType is null) continue;
            created = UniqueCatalog.WithUniqueSockets(created, outType, pool.Catalog, rng, naturalDropSockets: true);
            created = created with { Identified = false };
            _skipAnyUnique.AddOrUpdate(created, new object());
            return (created, chosen.DisplayName, chosen.Tier);
        }

        return null;
    }

    Item? TryAnyUniqueAnywhere(Player player, Item item, Random rng)
    {
        var c = _choices.AnyUniqueAnywhere ?? new();
        if (!c.Enabled) return null;
        if (item.Rarity != ItemRarity.Unique || item.Identified || !string.IsNullOrEmpty(item.Note)) return null;
        if (_skipAnyUnique.TryGetValue(item, out _)) return null;

        var catalog = Game.ItemsFor(player);
        if (item.Mods.Any(m => catalog.Mods.ByHash(m.Hash) is { Id: { } id } && id.StartsWith("LocalExileEmporium", StringComparison.Ordinal)))
        {
            _skipAnyUnique.AddOrUpdate(item, new object());
            return null;
        }
        if (catalog.ByHash(item.TypeHash) is not { } type || ExcludedAnyUniqueClasses.Contains(type.Class))
            return null;

        var pool = GetAnyUniquePool(player);
        bool existingEncounterOnly = false;
        foreach (uint nw in item.NameWords)
        {
            if (pool.ByNameWord.TryGetValue(nw, out var defs))
            {
                var match = defs.FirstOrDefault(d => d.BaseTypeId == type.Id) ?? defs.FirstOrDefault();
                if (match is { EncounterOnly: true })
                {
                    existingEncounterOnly = true;
                    break;
                }
            }
        }
        if (existingEncounterOnly)
        {
            _skipAnyUnique.AddOrUpdate(item, new object());
            return null;
        }

        int level = item.ItemLevel > 0
            ? item.ItemLevel
            : Math.Clamp(Game.MapRunOf(player)?.Area.Level ?? ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        if (RollAnyUniqueAnywhere(player, level, rng, c) is not { } made)
        {
            _skipAnyUnique.AddOrUpdate(item, new object());
            return null;
        }

        _skipAnyUnique.AddOrUpdate(item, new object());
        return made.Item;
    }

    async Task AnyUniqueCommand(Player player, string[] args)
    {
        var who = Program.PlayerOf(player);
        var c = _choices.AnyUniqueAnywhere ?? new();
        var pool = GetAnyUniquePool(player);

        if (args.Length > 1 && args[1].Equals("roll", StringComparison.OrdinalIgnoreCase))
        {
            int level = Math.Clamp(Game.MapRunOf(player)?.Area.Level ?? Math.Max(68, (int)who.Level), 1, 100);
            if (RollAnyUniqueAnywhere(player, level, Random.Shared, c) is not { } made)
            {
                await who.Tell("Exciting Items: could not roll a unique from the Any Unique Anywhere pool.");
                return;
            }
            await GiveItem(player, made.Item, made.Name);
            await who.Tell($"Exciting Items: rolled {made.Name} (Tier {made.Tier}) at your feet.");
            return;
        }

        var vfShares = ReadVaalforgedUniqueShares(out bool vfActive);
        int[] counts = new int[6];
        bool inMap = Game.MapRunOf(player) is not null;
        int levelNow = Math.Clamp(Game.MapRunOf(player)?.Area.Level ?? ServerLevels.AreaLevel(player.Layout.Id), 1, 100);
        foreach (var e in pool.Entries)
            if (IsEligibleAnyUnique(e, pool, levelNow, inMap, c))
                counts[e.Tier]++;

        string mode = vfActive && vfShares is not null ? "Vaalforged Drop weights" : "Vanilla weights";
        await who.Tell($"Exciting Items — Any Unique Anywhere: {(c.Enabled ? "ON" : "OFF")} ({mode}); " +
            $"T0={counts[0]}, T1={counts[1]}, T2={counts[2]}, T3={counts[3]}, T4={counts[4]}, T5={counts[5]} " +
            $"(replicas={(c.IncludeReplicas ? "yes" : "no")}, corrupted={(c.IncludeCorrupted ? "yes" : "no")}, levelFloor={(c.RespectDropLevel ? "yes" : "no")}). Use /exciting anyunique roll to test-drop one.");
    }
}
