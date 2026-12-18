using System.Text.Json;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public sealed partial class UniqueEmporiumMod
{
    public static class Uniques
    {
        public const string OuroborosCoil = "Ouroboros, Coil of the First Wyrm";
        public const string CrownUnbornStar = "Crown of the Unborn Star";
        public const string AtlasUnbound = "The Atlas Unbound";
        public const string PrismFracturedSelf = "Prism of the Fractured Self";
        public const string HeartConduit = "Heart of the Conduit";
        public const string SeventhSeal = "The Seventh Seal";
        public const string VesselNameless = "Vessel of the Nameless";
        public const string ArchitectsLoupe = "The Architect's Loupe";
        public const string RuckusSack = "The Ruckus Sack";
        public const string PariahsCovenant = "The Pariah's Covenant";
        public const string KaleidoscopeFirstLight = "Kaleidoscope of the First Light";
        public const string UndertakersAbacus = "The Undertaker's Abacus";
        public const string SpindleFate = "Spindle of Fate";
        public const string VoidSunder = "Void Sunder";
        public const string MirrorUnmade = "Mirror of the Unmade";
        public const string ChronophagesMaw = "The Chronophage's Maw";
        public const string BellHollow = "Bell of the Hollow";
        public const string TreadsHorizon = "Treads of the Horizon";
        public const string VesselWoe = "The Vessel of Woe";
        public const string CrownFirstSovereign = "Crown of the First Sovereign";
        public const string SundererAtlas = "Sunderer of the Atlas";
        public const string WeaversLoom = "The Weaver's Loom";
        public const string ShardFracturedMonolith = "Shard of the Fractured Monolith";
        public const string ShardShatteredMonolith = "Shard of the Shattered Monolith";
        public const string HeartLeviathan = "Heart of the Leviathan";
        public const string CoinFerryman = "Coin of the Ferryman";
        public const string MastermindsSkeletonKey = "The Mastermind's Skeleton Key";
        public const string TattooAncestralChief = "Tattoo of the Ancestral Chief";
        public const string MegalomaniasMirror = "Megalomania's Mirror";
        public const string OuroborosWheel = "The Ouroboros Wheel";
        public const string CenserApostate = "Censer of the Apostate";
        public const string IdolForgottenPantheon = "Idol of the Forgotten Pantheon";
        public const string CartographersTotem = "The Cartographer's Totem";
    }

    internal sealed record EmporiumEntry(
        string Slug,
        string Name,
        string BaseTypeId,
        string VisualId,
        string FallbackVisualId,
        UniqueCatalog.Definition Definition,
        string MechanicNote,
        string? VariantInfo = null);

    internal static readonly Dictionary<string, EmporiumEntry> ByName = new(StringComparer.OrdinalIgnoreCase);
    internal static readonly Dictionary<uint, EmporiumEntry> ByWordHash = new();
    internal static readonly List<EmporiumEntry> AllEntries = [];
    static readonly List<IDisposable> UniqueOverlayHandles = [];

    static ushort FallbackHash16(uint h32)
    {
        ushort h = (ushort)((h32 ^ (h32 >> 16)) & 0xFFFF);
        return h == 0 ? (ushort)1 : h;
    }

    static void RegisterEmporiumCustomMods(string owner, ContentRowMap? rowMap)
    {
        if (Program.Items is not { } items || ModContext is null) return;
        string path = Path.Combine(ModContext.Folder, "data", "emporium-custom-mods.json");
        if (!File.Exists(path))
        {
            Log($"uniqueemporium: custom mods file not found at {path}; Emporium explicit mods skipped.");
            return;
        }

        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        if (!doc.RootElement.TryGetProperty("mods", out var modsEl) || modsEl.ValueKind != JsonValueKind.Array)
            return;

        var statsTable = ClientTables.TableOrEmpty("Stats");
        var statMeta = new (uint StatId, bool Local, bool Scalable)[statsTable.Count];
        for (int i = 0; i < statsTable.Count; i++)
        {
            var r = statsTable[i];
            statMeta[i] = ((uint)i + 1, r.Bool("IsLocal"), r.BoolOrNull("IsScalable") ?? true);
        }

        var modCatalog = items.Mods;
        int nextModRow = modCatalog.All.Count > 0 ? modCatalog.All.Max(m => m.Row) + 1 : 0;
        var usedHashes = new HashSet<ushort>();
        foreach (var existing in modCatalog.All)
            usedHashes.Add(existing.Hash);

        int added = 0;
        foreach (var m in modsEl.EnumerateArray())
        {
            string id = m.GetProperty("id").GetString() ?? "";
            if (id.Length == 0 || modCatalog.ById(id) is not null) continue;

            string key = m.GetProperty("key").GetString() ?? "";
            int index = m.GetProperty("index").GetInt32();
            int domain = m.GetProperty("domain").GetInt32();
            int s1Row = m.GetProperty("stat1Row").GetInt32();
            int s2Row = m.GetProperty("stat2Row").GetInt32();
            int s2Min = m.GetProperty("stat2Min").GetInt32();
            int s2Max = m.GetProperty("stat2Max").GetInt32();

            var modStats = new List<ModCatalog.ModStat>(2);
            if (s1Row >= 0 && s1Row < statMeta.Length)
            {
                var meta1 = statMeta[s1Row];
                modStats.Add(new ModCatalog.ModStat(meta1.StatId, index, index, meta1.Local) { Scalable = false });
            }
            if (s2Row >= 0 && s2Row < statMeta.Length)
            {
                var meta2 = statMeta[s2Row];
                modStats.Add(new ModCatalog.ModStat(meta2.StatId, s2Min, s2Max, meta2.Local) { Scalable = meta2.Scalable });
            }

            var modEntry = rowMap?.Find("Mods", key);
            int row = modEntry?.RowIndex ?? nextModRow++;
            ushort hash;
            if (modEntry?.Hash16 is { } mh && mh != 0)
            {
                hash = mh;
                usedHashes.Add(hash);
            }
            else
            {
                hash = FallbackHash16(ItemCatalog.ComputeHash32(id));
                while (hash == 0 || !usedHashes.Add(hash))
                    hash++;
            }

            ModCatalog.RegisterOverlay(
                owner,
                new ModCatalog.Mod(row, id, hash, "", domain, GenerationType: 3, Level: 1, modStats)
                {
                    Ranges = modCatalog.Ranges,
                    ModType = "LocalExileEmporium",
                });
            added++;
        }

        if (added > 0)
            Log($"uniqueemporium: registered {added} custom LocalExileEmporium explicit mod overlays.");

        RegisterEmporiumMarkerOverlay(owner, rowMap);
    }

    internal static bool HasLocalExileEmporiumMod(Item? item, ModCatalog mods)
    {
        if (item is null) return false;
        foreach (var im in item.Mods)
        {
            if (mods.ByHash(im.Hash) is { Id: { } id } && id.StartsWith("LocalExileEmporium_", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    internal static int GetEmporiumModValue(Item? item, ItemCatalog catalog, string modId, int fallback)
    {
        if (item is null) return fallback;
        foreach (var im in item.Mods)
        {
            if (catalog.Mods.ByHash(im.Hash) is { Id: { } id } && string.Equals(id, modId, StringComparison.Ordinal))
                return im.Values.Count > 1 ? im.Values[1] : fallback;
        }
        return fallback;
    }

    internal static int GetEquippedEmporiumModValue(Player player, string uniqueName, string modId, int fallback)
    {
        var inv = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        foreach (byte row in ActiveEquipmentAndJewelRows)
        {
            if (row == PlayerInventories.Weapon2 || row == PlayerInventories.Offhand2) continue;
            foreach (var entry in inv.Items(row))
            {
                if (string.Equals(EmporiumNameOf(entry.Item), uniqueName, StringComparison.OrdinalIgnoreCase))
                    return GetEmporiumModValue(entry.Item, catalog, modId, fallback);
            }
        }
        return fallback;
    }

    static void RegisterVisualsAndUniques(string owner)
    {
        ByName.Clear();
        ByWordHash.Clear();
        AllEntries.Clear();

        ContentRowMap? rowMap = null;
        try { rowMap = ContentRowMap.Load(); }
        catch (Exception ex) { Log($"content-row-map unavailable ({ex.Message}); using stock fallback visual hashes when unpatched."); }

        RegisterEmporiumCustomMods(owner, rowMap);

        var catalog = Program.Items;
        var defs = BuildEntries();
        int resolvedVisuals = 0;
        int resolvedWords = 0;

        foreach (var entry in defs)
        {
            var visEntry = rowMap?.Find("ItemVisualIdentity", $"vis_{entry.VisualId.ToLowerInvariant()}");
            ushort resolvedHash = 0;
            if (visEntry?.Hash16 is { } h16 && h16 != 0)
            {
                resolvedHash = h16;
                ItemCatalog.RegisterVisualOverlay(owner, entry.VisualId, h16);
                resolvedVisuals++;
            }
            else if (catalog is not null)
            {
                resolvedHash = catalog.Visual(entry.FallbackVisualId) ?? 0;
            }

            var wordEntry = rowMap?.Find("Words", $"word_{entry.Slug.ToLowerInvariant()}");
            uint wordHash;
            string? customName;
            if (wordEntry?.Hash32 is { } w32 && w32 != 0)
            {
                wordHash = w32;
                customName = null;
                resolvedWords++;
            }
            else
            {
                wordHash = ItemCatalog.ComputeHash32(entry.Name);
                customName = entry.Name;
            }

            var finalDef = entry.Definition with
            {
                CustomName = customName,
                NameWordHash = wordHash,
                VisualIdentityId = resolvedHash != 0 ? entry.VisualId : entry.FallbackVisualId,
                VisualIdentityHash = resolvedHash != 0 ? resolvedHash : null,
            };

            var registered = entry with { Definition = finalDef };
            ByName[entry.Name] = registered;
            ByWordHash[wordHash] = registered;
            ByWordHash.TryAdd(ItemCatalog.ComputeHash32(entry.Name), registered);
            AllEntries.Add(registered);
        }

        ReregisterDropWeights(owner);
        Log($"uniqueemporium: resolved {resolvedVisuals}/{defs.Count} custom visuals and {resolvedWords}/{defs.Count} Words names from content-row-map.json");
    }

    internal static void ReregisterDropWeights(string owner)
    {
        foreach (var handle in UniqueOverlayHandles)
            handle.Dispose();
        UniqueOverlayHandles.Clear();

        if (AllEntries.Count == 0) return;

        double mult = Settings.Drops.Enabled ? Math.Clamp(Settings.Drops.DropRateMultiplier, 0.0, 100.0) : 0.0;
        int minAreaLevel = Math.Clamp(Settings.Drops.MinAreaLevel, 1, 100);

        foreach (var entry in AllEntries)
        {
            double baseNormal = entry.Definition.DropWeight ?? 0.0014;
            double baseRuthless = entry.Definition.RuthlessDropWeight ?? 0.050;
            var activeDef = entry.Definition with { MinDropLevel = minAreaLevel };
            UniqueOverlayHandles.Add(
                UniqueCatalog.RegisterOverlay(
                    owner,
                    activeDef,
                    dropWeight: baseNormal * mult,
                    ruthlessDropWeight: baseRuthless * mult));
        }
    }

    internal static Item? CreateEmporiumItem(Player player, EmporiumEntry entry, Random rng, bool? identified = null)
    {
        var uniques = Game.UniquesFor(player);
        var catalog = Game.ItemsFor(player);
        Item? item = uniques.Create(entry.Definition, rng);
        if (item is null) return null;

        item = item with
        {
            Identified = identified ?? true,
            CustomName = entry.Definition.CustomName,
            NameWords = entry.Definition.NameWordHash is { } wh && wh != 0 ? [wh] : item.NameWords,
        };

        // Ensure exact visual identity matches resolved overlay / fallback
        ushort visHash = entry.Definition.VisualIdentityHash is > 0 and var vh
            ? vh
            : catalog.Visual(entry.Definition.VisualIdentityId ?? entry.FallbackVisualId)
                ?? catalog.Visual(entry.FallbackVisualId)
                ?? item.VisualIdentity;
        if (visHash != 0) item = item with { VisualIdentity = visHash };

        // Per-unique structural setups (sockets, links, corruption, cluster jewel enchants & random notable rolls)
        return ApplyEmporiumStructure(item, catalog, entry.Name, rng);
    }

    internal readonly record struct MegalomaniaPoolEntry(bool IsCluster, ModCatalog.Mod? ClusterMod, ushort TreeGraphId, string Name);

    static readonly Lock MegalomaniaPoolLock = new();
    static ModCatalog? _megalomaniaPoolMods;
    static List<MegalomaniaPoolEntry>? _megalomaniaPool;

    static readonly HashSet<string> OldHardcodedMegalomaniaModIds = new(StringComparer.Ordinal)
    {
        "AfflictionNotableProdigiousDefense__",
        "AfflictionNotableGladiatorsFortitude",
        "AfflictionNotablePowerfulWard",
    };

    internal static List<MegalomaniaPoolEntry> BuildMegalomaniaNotablePool(ItemCatalog catalog)
    {
        lock (MegalomaniaPoolLock)
        {
            if (_megalomaniaPool is not null && ReferenceEquals(_megalomaniaPoolMods, catalog.Mods))
                return _megalomaniaPool;

            var pool = new List<MegalomaniaPoolEntry>();
            var seenClusterNodeIds = new HashSet<string>(StringComparer.Ordinal);
            var seenTreeGraphIds = new HashSet<ushort>();
            var tree = Program.Passives;

            // 1. Megalomaniac cluster notables (AfflictionNotable*)
            foreach (var row in ClientTables.TableOrEmpty("Mods"))
            {
                string? modId = row.TextOrNull("Id");
                if (string.IsNullOrEmpty(modId) || !modId.StartsWith("AfflictionNotable", StringComparison.Ordinal))
                    continue;
                if (catalog.Mods.ById(modId) is not { } mod) continue;

                PassiveTree.Node? resolved = null;
                foreach (var st in mod.Stats)
                {
                    if (ClusterNotableIdsByStat.TryGetValue(st.Id, out string? pid)
                        && tree.FindById(pid) is { Stats.Count: > 0 } node)
                    {
                        resolved = node;
                        break;
                    }
                }
                if (resolved is null || string.IsNullOrWhiteSpace(resolved.Name)) continue;
                if (!seenClusterNodeIds.Add(resolved.Id)) continue;

                pool.Add(new MegalomaniaPoolEntry(true, mod, 0, resolved.Name));
            }

            // 2. Main Passive Skill Tree notables (normal graph)
            foreach (var row in PassiveGraphs.Nodes("normal"))
            {
                ushort id = (ushort)row.Int("id");
                if (!seenTreeGraphIds.Add(id)) continue;
                if (tree.Find(id) is not { IsNotable: true, IsKeystone: false, IsAscendancy: false, IsJewelSocket: false, IsStart: false, IsMastery: false, IsExpansion: false, IsProxy: false } n)
                    continue;
                if (string.IsNullOrWhiteSpace(n.Name) || n.Stats.Count == 0) continue;

                pool.Add(new MegalomaniaPoolEntry(false, null, n.GraphId, n.Name));
            }

            _megalomaniaPoolMods = catalog.Mods;
            _megalomaniaPool = pool;
            return pool;
        }
    }

    internal static Item ApplyEmporiumStructure(Item item, ItemCatalog catalog, string name, Random? rng = null)
    {
        if (name == Uniques.SeventhSeal)
        {
            item = item with
            {
                Sockets = Enumerable.Repeat(new ItemSocket(SocketColour.White), 6).ToArray(),
                Links = [6],
            };
        }
        else if (name == Uniques.OuroborosCoil)
        {
            item = item with
            {
                Sockets = Enumerable.Repeat(new ItemSocket(SocketColour.Abyss), 4).ToArray(),
                Links = null,
            };
        }
        else if (name == Uniques.MastermindsSkeletonKey)
        {
            item = item with { Corrupted = true };
        }
        else if (name == Uniques.SundererAtlas)
        {
            if (catalog.Mods.ById("WeaponCountsAsAllOneHandedWeapons__1") is { } vMod
                && !item.Mods.Any(m => m.Hash == vMod.Hash))
            {
                var updatedMods = new List<ItemMod>(item.Mods.Count + 1);
                updatedMods.Add(new ItemMod(ModSection.Implicit, vMod.Hash, [.. vMod.MaxValues()]));
                updatedMods.AddRange(item.Mods);
                item = item with { Mods = updatedMods };
            }
        }
        else if (name == Uniques.MegalomaniasMirror && catalog.ByHash(item.TypeHash) is { Cluster: { } largeCluster })
        {
            var body = item.Mods.Where(m => m.Section != ModSection.Enchant
                && catalog.Mods.ByHash(m.Hash)?.Id is not ("JewelExpansionPassiveNodes" or "JewelExpansionJewelNodesLarge1" or "JewelExpansionJewelNodesLarge2___"))
                .ToList();

            var bodyModIds = body.Select(m => catalog.Mods.ByHash(m.Hash)?.Id).Where(id => id is not null).Cast<string>().ToList();
            bool hasHardcodedTrio = bodyModIds.Count == 3 && bodyModIds.All(id => OldHardcodedMegalomaniaModIds.Contains(id));
            bool hasClusterNotable = bodyModIds.Any(id => id.StartsWith("AfflictionNotable", StringComparison.Ordinal));
            bool hasTreeNotable = ItemAnoints.Read(item, catalog.Mods).Count > 0;

            if (hasHardcodedTrio || (!hasClusterNotable && !hasTreeNotable))
            {
                if (hasHardcodedTrio)
                    body.RemoveAll(m => catalog.Mods.ByHash(m.Hash)?.Id is { } id && OldHardcodedMegalomaniaModIds.Contains(id));

                var pool = BuildMegalomaniaNotablePool(catalog);
                if (pool.Count > 0)
                {
                    var picker = rng ?? Random.Shared;
                    var picked = new List<MegalomaniaPoolEntry>(3);
                    var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    int treeSlot = 0;

                    for (int guard = 0; guard < 128 && picked.Count < 3 && picked.Count < pool.Count; guard++)
                    {
                        var candidate = pool[picker.Next(pool.Count)];
                        if (!usedNames.Add(candidate.Name)) continue;

                        if (candidate.IsCluster)
                        {
                            picked.Add(candidate);
                        }
                        else if (treeSlot < ItemAnoints.GrantedPassiveModIds.Length
                            && catalog.Mods.ById(ItemAnoints.GrantedPassiveModIds[treeSlot]) is { } grantedMod)
                        {
                            picked.Add(candidate);
                            body.Add(new ItemMod(ModSection.Explicit, grantedMod.Hash, [candidate.TreeGraphId]));
                            treeSlot++;
                        }
                    }

                    foreach (var p in picked)
                    {
                        if (p.IsCluster && p.ClusterMod is not null)
                            body.Add(new ItemMod(ModSection.Explicit, p.ClusterMod.Hash, [.. p.ClusterMod.MaxValues()]));
                    }
                }
            }

            var existingCustomEnchants = item.Mods.Where(m => m.Section == ModSection.Enchant
                && string.Equals(catalog.Mods.ByHash(m.Hash)?.Id, EmporiumMarkerId, StringComparison.Ordinal));
            item = item with { Mods = [.. largeCluster.Enchants(theme: null, passives: 12, sockets: 2), .. existingCustomEnchants, .. body] };
        }
        else if (name == Uniques.OuroborosWheel && catalog.ByHash(item.TypeHash) is { Cluster: { } medCluster })
        {
            var body = item.Mods.Where(m => m.Section != ModSection.Enchant
                && catalog.Mods.ByHash(m.Hash)?.Id is not ("JewelExpansionPassiveNodes" or "JewelExpansionJewelNodesMedium"));
            var existingCustomEnchants = item.Mods.Where(m => m.Section == ModSection.Enchant
                && string.Equals(catalog.Mods.ByHash(m.Hash)?.Id, EmporiumMarkerId, StringComparison.Ordinal));
            item = item with { Mods = [.. medCluster.Enchants(theme: null, passives: 6, sockets: 1), .. existingCustomEnchants, .. body] };
        }
        return ApplyEmporiumMarker(item, catalog);
    }

    static EmporiumEntry Make(
        string slug,
        string name,
        string baseTypeId,
        string fallbackVisualId,
        string[] mods,
        string flavour,
        string mechanicNote,
        string[]? implicits = null,
        UniqueCatalog.RollRange[]? ranges = null,
        bool corrupted = false,
        int jewelLimit = 0,
        double dropWeight = 0.0014,
        double? ruthlessDropWeight = null)
    {
        string visualId = $"LocalExileEmporium_{slug}";
        var def = new UniqueCatalog.Definition(
            Name: name,
            BaseTypeId: baseTypeId,
            Mods: mods,
            ItemLevel: 86,
            Corrupted: corrupted,
            Implicits: implicits,
            Ranges: ranges,
            JewelLimit: jewelLimit)
        {
            FlavourText = flavour,
            DropWeight = dropWeight,
            RuthlessDropWeight = ruthlessDropWeight ?? (0.050 * (dropWeight / 0.0014)),
            MinDropLevel = 68,
            VisualIdentityId = visualId,
        };
        return new EmporiumEntry(slug, name, baseTypeId, visualId, fallbackVisualId, def, mechanicNote);
    }

    static List<EmporiumEntry> BuildEntries() =>
    [
        Make("OuroborosCoil", Uniques.OuroborosCoil,
            "Metadata/Items/Belts/BeltAbyss", "BeltAbyss",
            ["AbyssJewelSocketUnique__1", "LocalExileEmporium_OuroborosCoil", "IncreasedLife12", "SummonTotemCastSpeedEssence4", "TrapDamageUniqueBelt6"],
            "What gnaws at one link nourishes the entire swarm.",
            "Has 4 Abyssal Sockets. Abyssal Jewels in your equipped items apply 100% of their modifiers to you and your Minions, Totems, Traps, and Mines.",
            implicits: [],
            ranges: [new("AbyssJewelSocketUnique__1", 0, 4, 4)],
            dropWeight: 0.00112),

        Make("CrownUnbornStar", Uniques.CrownUnbornStar,
            "Metadata/Items/Armours/Helmets/HelmetInt11", "HelmetInt11",
            ["LocalExileEmporium_UnbornStarTravel", "LocalExileEmporium_UnbornStarKeystones", "LocalIncreasedEnergyShieldPercent8", "LocalIncreasedEnergyShield11", "AllAttributes9_", "MaximumManaInfluenceMaven"],
            "Even a dead sun bends every constellation in the dark.",
            "Allocated Travel Nodes grant their stats to adjacent Notables and +1% Notable Effect per 2 Travel Nodes. Unallocated Notables directly connected to your tree apply at 35-50% effect.",
            dropWeight: 0.00120),

        Make("AtlasUnbound", Uniques.AtlasUnbound,
            "Metadata/Items/Belts/Belt4", "Belt5",
            ["LocalExileEmporium_AtlasUnboundMods", "LocalExileEmporium_AtlasUnboundMaxRes", "IncreasedLife12", "BeltIncreasedFlaskEffect3", "ChanceToAvoidElementalAilmentsUberMaven"],
            "Tear the border from the parchment and wear the storm.",
            "Modifiers to your current Map also apply to you at 30% value. +1% to all Maximum Elemental Resistances per explicit modifier on your current Map.",
            dropWeight: 0.00112),

        Make("PrismFracturedSelf", Uniques.PrismFracturedSelf,
            "Metadata/Items/Jewels/JewelPrismatic", "UniqueJewelLabyrinth4",
            ["JewelUniqueAllocateDisconnectedPassives", "LocalExileEmporium_PrismKeystones"],
            "Every mirror remembers a different path you never walked.",
            "Very Large Intuitive Leap: Passives in Very Large radius can be allocated disconnected from your tree. Keystones allocated in radius have 100% increased effect.",
            ranges: [new("JewelUniqueAllocateDisconnectedPassives", 1, 2000, 2000)],
            dropWeight: 0.00125),

        Make("HeartConduit", Uniques.HeartConduit,
            "Metadata/Items/Amulets/Amulet7", "Amulet7",
            ["LocalExileEmporium_HeartConduitMax", "LocalExileEmporium_HeartConduitGain", "IncreasedAttackAndCastSpeedUber2", "CriticalStrikeMultiplierIfGainedPowerChargeUnique__1_", "AllAttributes8"],
            "Steel, storm, and fury beat inside a single chamber.",
            "Max Frenzy, Power, and Endurance Charges equal your highest max. Gaining any Charge grants 1 of all three. Lose all Charges if none gained in past 4s.",
            dropWeight: 0.00130),

        Make("SeventhSeal", Uniques.SeventhSeal,
            "Metadata/Items/Armours/BodyArmours/BodyInt1", "BodyInt1A",
            ["LocalExileEmporium_SeventhSealSupport", "LocalExileEmporium_SeventhSealNoActive", "LocalIncreaseSocketedSupportGemLevelUberMaven___", "LocalIncreasedEnergyShieldPercentUniqueBody_1", "ChaosResistUniqueBody_1"],
            "Six bindings hold the vow; the seventh breaks the world.",
            "6 Linked White Sockets. Socketed Support Gems support skills in your Main Hand, Off-Hand, and Helmet at 70% effect. Cannot use Active Skills socketed in this item.",
            dropWeight: 0.00112),

        Make("VesselNameless", Uniques.VesselNameless,
            "Metadata/Items/Flasks/FlaskUtility2", "FlaskUtilityRuby",
            ["LocalExileEmporium_VesselNamelessCapture", "FlaskEffectDurationUnique__1", "FlaskChargesUsed5", "SpellBlockIncreasedDuringFlaskEffectUnique__1_"],
            "Even nameless terrors obey once corked in cold glass.",
            "Using this Flask captures and culls a Rare or Unique monster under 10% Life near your cursor, storing its mods & archetype Signature Ability. Grants them & triggers on attack/cast while active.",
            dropWeight: 0.00160),

        Make("ArchitectsLoupe", Uniques.ArchitectsLoupe,
            "Metadata/Items/Amulets/Amulet6", "Amulet6",
            ["LocalExileEmporium_ArchitectsLoupeEven", "LocalExileEmporium_ArchitectsLoupeOdd", "AllAttributes9_", "ManaRegenerationImplicitAmulet2", "CriticalStrikeMultiplierRingInfluence3_"],
            "Measure twice in symmetry; scorn whatever fails to balance.",
            "Modifiers on your equipped items ending in an even digit have 50% increased effect; modifiers ending in an odd digit have 50% reduced effect.",
            dropWeight: 0.00145),

        Make("RuckusSack", Uniques.RuckusSack,
            "Metadata/Items/Armours/BodyArmours/BodyStr15", "BodyStr1C",
            ["LocalExileEmporium_RuckusSackNoWeapons", "LocalIncreasedPhysicalDamageReductionRatingPercentUniqueBodyStr6", "GlobalIncreaseMinionSpellSkillGemLevelUnique__4", "LifeRecoveryRateBodyInfluenceMaven", "MaximumChaosResistanceHighInfluence3"],
            "Why swing steel with flesh when four ghosts crave the blood?",
            "Weapons are disabled. Animates 4 spectral copies of your weapon (or 2 of each when dual-wielding) unleashing curated strike/projectile skills using local weapon mods.",
            dropWeight: 0.00135),

        Make("PariahsCovenant", Uniques.PariahsCovenant,
            "Metadata/Items/Belts/Belt3", "Belt3",
            ["LocalExileEmporium_PariahDamage", "LocalExileEmporium_PariahSpeedRes", "IncreasedLife12", "LifeRegenerationRate5", "ChaosResistUnique__32"],
            "Those cast out with nothing need answer to no king.",
            "Gain 15% More Damage, 10% Action Speed, and +2% Maximum All Resistances per empty Equipment Slot.",
            dropWeight: 0.00150),

        Make("KaleidoscopeFirstLight", Uniques.KaleidoscopeFirstLight,
            "Metadata/Items/Jewels/JewelPrismatic", "UniqueJewelLabyrinth4",
            ["LocalExileEmporium_KaleidoscopeRotate"],
            "Five facets turn in sequence, each burning brighter than the last.",
            "Damage dealt rotates Physical -> Lightning -> Cold -> Fire -> Chaos each hit, inheriting 40% of the previous hit's damage as extra damage of the next element.",
            dropWeight: 0.00145),

        Make("UndertakersAbacus", Uniques.UndertakersAbacus,
            "Metadata/Items/Armours/Shields/ShieldInt3", "ShieldInt3",
            ["LocalExileEmporium_AbacusLifePool", "LocalIncreasedBlockPercentage7", "SpellBlockPercentage4_", "SpellsDoubleDamageChanceInfluence2", "ManaRegenerationUberMaven"],
            "Every breath has a price, and the ledger never forgives.",
            "Max Life is 1; cannot gain Energy Shield. Account Gold or Inventory Slot (0,0) currency (/emporium abacus gold|slot) acts as your ablative Life Pool with stack mitigation.",
            dropWeight: 0.00150),

        Make("SpindleFate", Uniques.SpindleFate,
            "Metadata/Items/Armours/Boots/BootsInt9", "BootsInt4",
            ["LocalExileEmporium_SpindleFateTrail", "MovementVelocity6", "LocalIncreasedEnergyShieldPercent8", "IncreasedCooldownRecoveryBootsUberMaven_", "ChanceToSuppressSpells5__"],
            "Draw the thread wide enough, and doom cannot step out of its own circle.",
            "Leaves a visible glowing thread behind your path for 6s. Completing a closed loop detonates everything inside based on loop perimeter & area.",
            dropWeight: 0.00155),

        Make("VoidSunder", Uniques.VoidSunder,
            "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword17", "OneHandSword7",
            ["WeaponCountsAsAllOneHandedWeapons__1", "LocalExileEmporium_VoidSunderLock", "LocalIncreasedPhysicalDamagePercent8", "SpellDamageOnWeapon8_", "SpellCriticalStrikeChance6_", "WeaponElementalDamageOnWeapons6"],
            "No blade nor wand nor bow—only the pause between seconds.",
            "Counts as all 1H Melee types natively; use /vs [blade|bow|wand|staff|2hsword|2haxe|2hmace] to shift into any weapon form (Bow, 2H, Staff, Wand, Blade) with native animations. Attack & Cast Speed locked at 1.00; speed mods apply at 150% to Skill Duration, CDR, and Base Crit Multi.",
            dropWeight: 0.00130),

        Make("MirrorUnmade", Uniques.MirrorUnmade,
            "Metadata/Items/Armours/Shields/ShieldStr16", "ShieldStr6",
            ["LocalExileEmporium_MirrorUnmadeReflect", "LocalIncreasedPhysicalDamageReductionRatingPercent8_", "LocalIncreasedBlockPercentage7", "SpellBlockPercentInfluenceMaven", "GainLifeOnBlock6_"],
            "Strike glass that remembers, and your own wrath comes home.",
            "Whenever you Block, reflect the attacker's exact incoming hit back at 4x damage (300% More), 100% hit chance, with copied attacker offensive mods.",
            dropWeight: 0.00130),

        Make("ChronophagesMaw", Uniques.ChronophagesMaw,
            "Metadata/Items/Armours/BodyArmours/BodyInt17", "BodyStrDexInt1C",
            ["LocalExileEmporium_ChronophageMaw", "LocalIncreasedEnergyShieldPercent8", "MaximumManaBodyUberMaven__", "ManaRecoveryRateBodyInfluenceMaven", "CooldownRecoveryInfluenceMaven_"],
            "Feed the sequence from left to right, or starve in silence.",
            "Skill bar slots 1-5 gain 25% More Damage per slot to their left. Casting any skill locks all slots to its right for 3 seconds.",
            dropWeight: 0.00145),

        Make("BellHollow", Uniques.BellHollow,
            "Metadata/Items/Weapons/TwoHandWeapons/TwoHandAxes/TwoHandAxe14", "TwoHandAxe2",
            ["LocalExileEmporium_BellHollowShatter", "LocalIncreasedPhysicalDamagePercentAndAccuracyRating8", "LocalAddedPhysicalDamageTwoHandEssenceNew7__", "LocalIncreasedAttackSpeedTwoHandedDoubleDamageUber2", "LocalIncreaseSocketedSupportGemLevelUniqueTwoHandAxe7"],
            "Count ten strikes inside the bronze, then let the mountain ring.",
            "Hits apply Resonant Frequencies. At 10+ Frequencies, hitting with a Warcry shatters them to deal 100% of total damage dealt over the last 4s again as unmitigable Physical damage.",
            dropWeight: 0.00160),

        Make("TreadsHorizon", Uniques.TreadsHorizon,
            "Metadata/Items/Armours/Boots/BootsDexInt9", "BootsDexInt4",
            ["LocalExileEmporium_TreadsHorizonSpeed", "MovementVelocity6", "LocalIncreasedEvasionRatingPercent8", "ChanceToSuppressSpellsHigh5___", "ChanceToAvoidElementalAilmentsUberMaven"],
            "Outrun time until the screen tears behind your heels.",
            "Movement Speed is uncapped and scales with cursor distance. Above 300% MS creates Spatial Rifts freezing enemies and storing hit damage until you stop moving, then detonates all.",
            dropWeight: 0.00135),

        Make("VesselWoe", Uniques.VesselWoe,
            "Metadata/Items/Belts/BeltAbyss", "BeltAbyss",
            ["LocalExileEmporium_VesselWoeTorment", "ChaosDamageOverTimeMultiplierInfluenceMaven", "PhysicalDamageOverTimeMultiplierInfluenceMaven", "ChaosResistUnique__32"],
            "Nothing dies quietly when agony can overflow into the crowd.",
            "Damage over Time cannot kill enemies directly; it stores as Torment. When Torment exceeds remaining Life, enemies implode, spreading 100% of excess Torment within 4m.",
            dropWeight: 0.00145),

        Make("CrownFirstSovereign", Uniques.CrownFirstSovereign,
            "Metadata/Items/Armours/Helmets/HelmetStr10", "HelmetStr10",
            ["LocalExileEmporium_CrownSovereign", "LocalIncreasedPhysicalDamageReductionRatingPercent8_", "InfluenceElementalSkillGemLevelUnique__1", "AuraEffectInfluence2", "ChaosResistUniqueHelmetInt__1"],
            "Ten crowns melted into one brow.",
            "Gain +1 to Maximum Level of all Gems for each different Influence or special type equipped across your gear (Shaper, Elder, Conquerors, Eldritch, Synthesised, Fractured).",
            dropWeight: 0.00120),

        Make("SundererAtlas", Uniques.SundererAtlas,
            "Metadata/Items/Weapons/OneHandWeapons/OneHandSwords/OneHandSword21", "OneHandSword7",
            ["LocalExileEmporium_SundererAtlas", "LocalIncreasedPhysicalDamagePercent7", "LocalAddedPhysicalDamageEssenceNew7", "LocalIncreasedAttackSpeed8", "LocalAddedColdDamage10__", "WeaponPhysicalAddedAsChaos1h2"],
            "Cut the world cleanly, and both sides of the wound become a doorway.",
            "Counts as all Melee Weapon Types (can be used with a Shield). Non-channelling melee attacks open a Void Rift and teleport you forward (0.3s cooldown), repeating the attack halfway and at the end.",
            implicits: ["WeaponCountsAsAllOneHandedWeapons__1"],
            ranges: [new("WeaponPhysicalAddedAsChaos1h2", 0, 10, 10)],
            dropWeight: 0.00165),

        Make("WeaversLoom", Uniques.WeaversLoom,
            "Metadata/Items/Weapons/TwoHandWeapons/Bows/Bow21", "Bow7",
            ["LocalExileEmporium_WeaversLoom", "LocalIncreasedPhysicalDamagePercent8", "LocalAddedLightningDamage10", "LocalIncreasedAttackSpeedRangedDoubleDamageUber2", "AdditionalArrowsUnique__2"],
            "Every ricochet threads another heart onto the same loom.",
            "Bow attacks launch wall-bouncing Aether Arrows for 4s that tether enemies passed through. Firing a Movement Skill snaps threads, pulling foes together for +80% More Damage per link.",
            dropWeight: 0.00150),

        Make("ShardFracturedMonolith", Uniques.ShardFracturedMonolith,
            "Metadata/Items/Jewels/JewelStr", "JewelStr",
            ["JewelEffectBaseRadiusUnique__1", "LocalExileEmporium_FracturedMonolith"],
            "A splinter of monolith teaches lesser stones how to stand.",
            "Limited to 1. Transforms all allocated Minor Passives in Large Radius into 40% copies of the nearest scalable allocated Notable.",
            jewelLimit: 1,
            dropWeight: 0.00125),

        Make("ShardShatteredMonolith", Uniques.ShardShatteredMonolith,
            "Metadata/Items/Jewels/JewelInt", "JewelInt",
            ["JewelEffectBaseRadiusUnique__1", "LocalExileEmporium_ShatteredMonolith"],
            "One fallen titan shatters; every lesser stone around its crater repeats its final echo.",
            "Limited to 1. Transforms all allocated Minor Passives in Large Radius into 25% copies of the allocated Notable nearest to this Jewel Socket.",
            jewelLimit: 1,
            dropWeight: 0.00135),

        Make("HeartLeviathan", Uniques.HeartLeviathan,
            "Metadata/Items/Amulets/Amulet7", "Amulet7",
            ["LocalExileEmporium_HeartLeviathan", "AllAttributes8", "MovementVelocityAmuletUber2", "LifeRegenerationImplicitAmulet2"],
            "Strength withheld is power coiled beneath the abyss.",
            "Onyx Amulet: +2 All Attributes, +1% Movement Speed, 2% More Damage, and 2% More Maximum Life per unallocated Passive Skill Point, plus +2% Maximum All Resistances.",
            dropWeight: 0.00120),

        Make("CoinFerryman", Uniques.CoinFerryman,
            "Metadata/Items/Trinkets/Trinket1", "Trinket1",
            ["LocalExileEmporium_CoinFerryman", "HeistBlueprintRewardAlwaysTrinket", "SynthesisImplicitTrinketMovementVelocity1"],
            "Tip the boatman lightly, and lead sometimes gleams into gold.",
            "All Currency Drops in Heists and Maps have a 0.2% chance to upgrade 1 tier up the currency hierarchy (Chaos -> Divine -> Mirror Shard -> Mirror).",
            dropWeight: 0.00120),

        Make("MastermindsSkeletonKey", Uniques.MastermindsSkeletonKey,
            "Metadata/Items/Trinkets/Trinket1", "Trinket1",
            ["LocalExileEmporium_SkeletonKey", "HeistBlueprintRewardAlwaysTrinket", "SynthesisImplicitPercentLifeTrinket3"],
            "No vault stays locked when the alarms have forgotten how to strike twelve.",
            "Corrupted Thief's Trinket: Heist Alert Level cannot rise above 99%. Reward Chests opened after Lockdown duplicate a random item & grant +1% Blueprint Curio Display quantity (up to +50%).",
            corrupted: true,
            dropWeight: 0.00135),

        Make("TattooAncestralChief", Uniques.TattooAncestralChief,
            "Metadata/Items/Currency/AncestralTattooNgamahu1", "CurrencyAncestralTattooStrength__",
            ["LocalExileEmporium_AncestralChief"],
            "One chieftain's ink awakens the whole tribe beneath the skin.",
            "Limit 1. Applies to an allocated +30 Attribute Notable (/emporium chief <notable> or Currency use): doubles all other Tattoos (+100% effect) & adjacent Tattoos restore original replaced-node stats.",
            jewelLimit: 1,
            dropWeight: 0.00130),

        Make("MegalomaniasMirror", Uniques.MegalomaniasMirror,
            "Metadata/Items/Jewels/JewelPassiveTreeExpansionLarge", "ClusterJewelLarge",
            ["LocalExileEmporium_MegalomaniaMirror"],
            "Why settle for one obsession when every stepping-stone can echo it?",
            "12-Passive Large Cluster: Rolls 3 random Notables (Megalomaniac pool + any Passive Tree Notable). Small Passives grant nothing and are replaced by 50%-power echoes of the jewel's Notables (up to 6).",
            dropWeight: 0.00120),

        Make("OuroborosWheel", Uniques.OuroborosWheel,
            "Metadata/Items/Jewels/JewelPassiveTreeExpansionMedium", "ClusterJewelMedium",
            ["LocalExileEmporium_OuroborosWheel"],
            "Coiled around its own tail, the wheel opens doors across the firmament.",
            "6-Passive Medium Cluster: Allocating the end Jewel Socket unlocks up to 3 disconnected Small or Notable Passives anywhere on the Passive Tree via the Ouroboros Wheel UI (/emporium wheel or Ctrl+Shift+O).",
            dropWeight: 0.00120),

        Make("CenserApostate", Uniques.CenserApostate,
            "Metadata/Items/Relics/SanctumSpecialRelic1", "SanctumSpecialRelic",
            ["LocalExileEmporium_CenserApostate", "SanctumSpecialMaximumEnduranceCharge", "SanctumSpecialMaximumFrenzyCharge"],
            "Carry the smoke of your last heresy back into the waking world.",
            "Converts Sanctum Resolve into a persistent Divine Ward shield in Maps & Pinnacle Bosses (regenerates 20%/s if not hit for 4s) and applies last Sanctum Boons at 25% effect.",
            dropWeight: 0.00130),

        Make("IdolForgottenPantheon", Uniques.IdolForgottenPantheon,
            "Metadata/Items/Relics/AtlasRelic2x2", "AtlasRelic2x2",
            ["LocalExileEmporium_ForgottenPantheon", "MapRelicIncreasedItemQuantity1", "MapRelicIncreasedPackSize1", "MapRelicScarabIncreasedDrops1"],
            "Old gods quarrel loudest when all their altars burn together.",
            "Limit 1 (Conqueror Idol). Works in Maps & Endless Strand: each distinct League Mechanic present grants +15% multiplicative effect & loot scaling to the area.",
            jewelLimit: 1,
            dropWeight: 0.00125),

        Make("CartographersTotem", Uniques.CartographersTotem,
            "Metadata/Items/Relics/AtlasRelic1x2", "AtlasRelic1x2_",
            ["LocalExileEmporium_CartographerTotemMods", "LocalExileEmporium_CartographerTotemDrops", "MapRelicMapNonUniqueModEffect1", "MapRelicMapModEffectPerMapMod1", "MapRelicIncreasedMapDropsChance1"],
            "Print the map twice, and carve the world deeper.",
            "Limit 1 (Kamasan Idol). Works in Maps & Endless Strand: explicit Map/Strand modifiers apply twice, and Map Bosses / Unique monsters have a 10% chance to duplicate the current Map (or drop a juiced corrupted tier-matched Map in Endless Strand).",
            jewelLimit: 1,
            dropWeight: 0.00112),
    ];
}
