using System.Collections.Concurrent;
using System.Reflection;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public sealed partial class UniqueEmporiumMod
{
    static readonly (string FromId, string ToId, string Label)[] FerrymanHierarchy =
    [
        ("Metadata/Items/Currency/CurrencyRerollMagic", "Metadata/Items/Currency/CurrencyRerollRare", "Chaos Orb"),
        ("Metadata/Items/Currency/CurrencyAddModToMagic", "Metadata/Items/Currency/CurrencyRerollRare", "Chaos Orb"),
        ("Metadata/Items/Currency/CurrencyRerollRare", "Metadata/Items/Currency/CurrencyAddModToRare", "Exalted Orb"),
        ("Metadata/Items/Currency/CurrencyAddModToRare", "Metadata/Items/Currency/CurrencyModValues", "Divine Orb"),
        ("Metadata/Items/Currency/CurrencyModValues", "Metadata/Items/Currency/CurrencyDuplicateShard", "Mirror Shard"),
        ("Metadata/Items/Currency/CurrencyDuplicateShard", "Metadata/Items/Currency/CurrencyDuplicate", "Mirror of Kalandra"),
    ];

    static readonly string[] PantheonExplicitModIds =
    [
        "LocalExileEmporium_ForgottenPantheon",
        "MapRelicIncreasedItemQuantity1",
        "MapRelicIncreasedPackSize1",
        "MapRelicScarabIncreasedDrops1",
    ];

    static readonly string[] CartographerExplicitModIds =
    [
        "LocalExileEmporium_CartographerTotemMods",
        "LocalExileEmporium_CartographerTotemDrops",
        "MapRelicMapNonUniqueModEffect1",
        "MapRelicMapModEffectPerMapMod1",
        "MapRelicIncreasedMapDropsChance1",
    ];

    static readonly string[] LegacyIdolGearModIds =
    [
        "AllAttributes7",
        "AllResistances5",
        "IncreasedLife9",
    ];

    static readonly string[] PantheonSynergyRewards =
    [
        "Metadata/Items/Scarabs/ScarabBreachNew1",
        "Metadata/Items/Scarabs/ScarabMapsNew1",
        "Metadata/Items/Scarabs/ScarabUniquesNew1",
        "Metadata/Items/Currency/CurrencyRerollRare",
        "Metadata/Items/Currency/CurrencyModValues",
    ];

    static readonly (string Token, string Label)[] LeagueMechanicTokens =
    [
        ("Breach", "Breach"),
        ("Legion", "Legion"),
        ("Delirium", "Delirium"),
        ("Affliction", "Delirium"),
        ("Harbinger", "Harbinger"),
        ("Expedition", "Expedition"),
        ("Ritual", "Ritual"),
        ("Beyond", "Beyond"),
        ("Essence", "Essence"),
        ("Abyss", "Abyss"),
        ("Blight", "Blight"),
        ("Harvest", "Harvest"),
        ("Betrayal", "Betrayal"),
        ("Syndicate", "Betrayal"),
        ("Incursion", "Incursion"),
        ("Torment", "Torment"),
        ("Strongbox", "Strongboxes"),
        ("Shrine", "Shrines"),
        ("Exile", "Rogue Exiles"),
        ("Anarchy", "Rogue Exiles"),
        ("Ultimatum", "Ultimatum"),
        ("Necropolis", "Necropolis"),
        ("Settlers", "Settlers"),
        ("Heist", "Heist"),
        ("Smuggler", "Heist"),
        ("Bestiary", "Bestiary"),
        ("Beast", "Bestiary"),
    ];

    static readonly ConcurrentDictionary<ulong, int> SkeletonKeyLockdownChests = new();
    static readonly ConcurrentDictionary<ulong, bool> HeistLockdownReached = new();
    static readonly ConcurrentDictionary<string, Item> LastOpenedMapSnapshot = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<ulong, byte> AnnouncedIdolInstances = new();
    static readonly ConcurrentDictionary<ulong, (double At, List<string> Mechanics)> CachedAreaMechanics = new();
    static List<(string BaseId, int Tier)>? _mapBasesByTier;

    static void RegisterLeagueContentHooks(string owner)
    {
        // Auto-repair any legacy Idols saved with gear stats (AllAttributes7 / AllResistances5 / IncreasedLife9)
        GameEvents.PlayerEntered.Add(owner, async player =>
        {
            await MigrateLegacyIdolsAsync(player);
        });

        // Snapshot the map item put into the Map Device + double explicit map modifiers for Cartographer's Totem!
        GameEvents.MapOpening.Add(owner, request =>
        {
            var player = request.Player;
            var mapSlot = request.Slots.FirstOrDefault(s => Game.ItemsFor(player).ByHash(s.TypeHash)?.Class == "Map");
            if (mapSlot.TypeHash != 0)
            {
                var found = Game.ItemsOf(player).Items(PlayerInventories.MapDevice).FirstOrDefault(i => i.Item.TypeHash == mapSlot.TypeHash)?.Item;
                if (found is not null)
                    LastOpenedMapSnapshot[Program.CharacterName(player)] = found;
            }

            if (HasPlacedIdol(player, Uniques.CartographersTotem) && request.Opening is { } opening && !request.Campaign)
            {
                var doubled = new Dictionary<uint, int>(opening.Mods.Stats);
                foreach (var kv in opening.Mods.Stats)
                    doubled[kv.Key] = kv.Value * 2;
                var doubledExplicit = opening.Mods.ExplicitMods
                    .Select(d => (IReadOnlyDictionary<uint, int>)d.ToDictionary(kv => kv.Key, kv => kv.Value * 2))
                    .ToList();
                var nextMods = new MapMods(doubled, opening.Mods.Quality)
                {
                    ExplicitMods = doubledExplicit,
                    ExplicitModKinds = opening.Mods.ExplicitModKinds,
                    Implicit = opening.Mods.Implicit,
                    Fragments = opening.Mods.Fragments,
                    ContentFlags = opening.Mods.ContentFlags,
                };
                request.Opening = opening with { Mods = nextMods };
                Tell(player, "The Cartographer's Totem: Explicit Map Modifiers applied twice!");
            }
        });

        // Coin of the Ferryman (0.2% promotion on currency drops in Heists & Maps)
        // + Structural setup for naturally dropped Emporium uniques (cluster enchants, sockets, corruption)
        GameEvents.GroundItemPreparing.Add(owner, (player, item) =>
        {
            if (EmporiumNameOf(item) is { } empName)
                item = ApplyEmporiumStructure(item, Game.ItemsFor(player), empName);

            if (Game.InTown(player)) return item;
            if (!IsHeistOrMapArea(player)) return item;
            if (!HasTrinketEquipped(player, Uniques.CoinFerryman)) return item;

            var catalog = Game.ItemsFor(player);
            if (catalog.ByHash(item.TypeHash) is not { Class: "StackableCurrency" } bt) return item;

            for (int i = 0; i < FerrymanHierarchy.Length; i++)
            {
                if (bt.Id == FerrymanHierarchy[i].FromId && Random.Shared.NextDouble() < 0.002)
                {
                    if (catalog.Find(FerrymanHierarchy[i].ToId) is { Supported: true } nextBt)
                    {
                        Tell(player, $"Coin of the Ferryman upgraded {bt.Name} -> {FerrymanHierarchy[i].Label}!");
                        return ItemCatalog.Create(nextBt) with { StackSize = Math.Max((ushort)1, item.StackSize) };
                    }
                    break;
                }
            }
            return item;
        });

        // Idol of the Forgotten Pantheon (+rolled % multiplicative effect & loot scaling per distinct league mechanic in Map / Endless Strand)
        // + Cartographer's Totem (doubled Endless Strand mod scaling + rolled % Map drop/duplication on Bosses/Uniques)
        // + Natural T1-T0 Direct Emporium Chase Drop Roll
        GameEvents.Drops.Add(owner, d =>
        {
            var player = d.Player;
            if (!Game.InTown(player))
                TryRollDirectEmporiumDrop(d);

            if (!IsMapOrStrandArea(player)) return;

            if (HasPlacedIdol(player, Uniques.IdolForgottenPantheon))
            {
                int pantheonPct = Math.Max(1, GetPlacedEmporiumModValue(player, Uniques.IdolForgottenPantheon, "LocalExileEmporium_ForgottenPantheon", 15));
                var mechanics = GetCachedAreaMechanics(player);
                int count = Math.Max(1, mechanics.Count);
                double mult = Math.Pow(1.0 + pantheonPct / 100.0, count);
                d.Quantity *= mult;
                d.Rarity *= 1.0 + (mult - 1.0) * 0.75;
                d.MapRelated *= mult;

                if (count >= 2 && d.Monster.Rarity is MonsterRarity.Rare or MonsterRarity.Unique)
                {
                    double bonusChance = Math.Min(0.35, (count - 1) * 0.06);
                    if (Random.Shared.NextDouble() < bonusChance)
                        d.Items.Add(PantheonSynergyRewards[Random.Shared.Next(PantheonSynergyRewards.Length)]);
                }
            }

            if (HasPlacedIdol(player, Uniques.CartographersTotem))
            {
                if (IsEndlessStrandArea(player))
                {
                    d.Quantity *= 1.50;
                    d.Rarity *= 1.50;
                    d.MapRelated *= 1.50;
                }

                double mapChance = Math.Clamp(GetPlacedEmporiumModValue(player, Uniques.CartographersTotem, "LocalExileEmporium_CartographerTotemDrops", 10) / 100.0, 0.01, 1.0);
                if (d.Monster.Rarity == MonsterRarity.Unique && Random.Shared.NextDouble() < mapChance)
                {
                    string charName = Program.CharacterName(player);
                    if (!IsEndlessStrandArea(player) && LastOpenedMapSnapshot.TryGetValue(charName, out var mapCopy))
                    {
                        d.Made.Add(mapCopy);
                        Tell(player, "The Cartographer's Totem duplicated the current Map!");
                    }
                    else if (CreateTierMatchedCorruptedMap(player, d.Monster.Level) is { } createdMap)
                    {
                        d.Made.Add(createdMap);
                        Tell(player, IsEndlessStrandArea(player)
                            ? "The Cartographer's Totem dropped a juiced corrupted Map from Endless Strand!"
                            : "The Cartographer's Totem dropped a juiced corrupted Map!");
                    }
                }
            }
        });

        // The Mastermind's Skeleton Key: clamp Heist Alert <= 99% via AreaTick
        // + Per-instance Idol activation feedback in Maps & Endless Strand
        GameEvents.AreaTick.Add(owner, GameEvents.Always(async (player, _) =>
        {
            if (HasTrinketEquipped(player, Uniques.MastermindsSkeletonKey))
                ClampHeistAlertIfPresent(player);

            if (!Game.InTown(player) && IsMapOrStrandArea(player) && Game.AreaTime(player) >= 1.2)
            {
                ulong inst = player.InstanceNumber;
                if (inst != 0 && AnnouncedIdolInstances.TryAdd(inst, 1))
                {
                    if (AnnouncedIdolInstances.Count > 512)
                    {
                        AnnouncedIdolInstances.Clear();
                        AnnouncedIdolInstances[inst] = 1;
                    }

                    if (HasPlacedIdol(player, Uniques.IdolForgottenPantheon))
                    {
                        int pantheonPct = Math.Max(1, GetPlacedEmporiumModValue(player, Uniques.IdolForgottenPantheon, "LocalExileEmporium_ForgottenPantheon", 15));
                        var mechanics = GetCachedAreaMechanics(player);
                        double mult = Math.Pow(1.0 + pantheonPct / 100.0, Math.Max(1, mechanics.Count));
                        Tell(player, $"Idol of the Forgotten Pantheon active: {mechanics.Count} mechanic(s) ({string.Join(", ", mechanics)}) -> x{mult:0.00} (+{(int)Math.Round((mult - 1.0) * 100)}%) area rewards & scaling!");
                    }

                    if (HasPlacedIdol(player, Uniques.CartographersTotem) && IsEndlessStrandArea(player))
                    {
                        int mapPct = Math.Clamp(GetPlacedEmporiumModValue(player, Uniques.CartographersTotem, "LocalExileEmporium_CartographerTotemDrops", 10), 1, 100);
                        Tell(player, $"The Cartographer's Totem active in Endless Strand: doubled area modifier loot scaling (+50% Quant/Rarity/Map drops) & {mapPct}% Unique/Boss corrupted Map drop!");
                    }
                }
            }

            await Task.CompletedTask;
        }));

        GameEvents.PlayerLeaving.Add(owner, (player, ev) =>
        {
            if (player.InstanceNumber != 0)
                CachedAreaMechanics.TryRemove(player.InstanceNumber, out var _);
            return Task.CompletedTask;
        });

        GameEvents.ChestDrops.Add(owner, (player, kind, chestId, drops) =>
        {
            if (!HasTrinketEquipped(player, Uniques.MastermindsSkeletonKey)) return;
            if (!HeistLockdownReached.ContainsKey(player.InstanceNumber)) return;
            if (!kind.Contains("Heist", StringComparison.OrdinalIgnoreCase) && !chestId.Contains("Heist", StringComparison.OrdinalIgnoreCase))
                return;

            if (drops.Count > 0)
            {
                int cap = Math.Clamp(GetEquippedEmporiumModValue(player, Uniques.MastermindsSkeletonKey, "LocalExileEmporium_SkeletonKey", 50), 10, 200);
                var dup = drops[Random.Shared.Next(drops.Count)];
                drops.Add(dup);
                int cur = SkeletonKeyLockdownChests.AddOrUpdate(player.InstanceNumber, 1, (_, prev) => Math.Min(cap, prev + 1));
                Tell(player, $"Mastermind's Skeleton Key duplicated a chest drop (+{cur}% Curio bonus)!");
            }
        });

        GameEvents.HeistCurioRoll.Add(owner, ctx =>
        {
            if (!HasTrinketEquipped(ctx.Player, Uniques.MastermindsSkeletonKey)) return;
            int bonus = SkeletonKeyLockdownChests.GetValueOrDefault(ctx.Player.InstanceNumber, 0);
            if (bonus <= 0 || ctx.Offers.Count == 0) return;

            int extraRoll = Math.Min(5, bonus / 10);
            if (extraRoll > 0 && ctx.Random.Next(100) < bonus * 2)
            {
                var extra = ctx.Offers[ctx.Random.Next(ctx.Offers.Count)];
                ctx.Offers.Add(extra);
            }
        });
    }

    static async Task MigrateLegacyIdolsAsync(Player player)
    {
        var inv = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        int repaired = 0;

        foreach (byte row in new byte[] { PlayerInventories.MainInventory, 62, 89 })
        {
            foreach (var entry in inv.Items(row).ToArray())
            {
                string? name = EmporiumNameOf(entry.Item);
                string[]? targetModIds = name == Uniques.IdolForgottenPantheon
                    ? PantheonExplicitModIds
                    : name == Uniques.CartographersTotem
                        ? CartographerExplicitModIds
                        : null;
                if (targetModIds is null) continue;

                bool hasLegacy = entry.Item.Mods.Any(im =>
                    catalog.Mods.ByHash(im.Hash) is { } m && LegacyIdolGearModIds.Contains(m.Id, StringComparer.Ordinal));
                if (!hasLegacy) continue;

                var keptMods = entry.Item.Mods
                    .Where(im => im.Section != ModSection.Explicit)
                    .ToList();
                foreach (string mid in targetModIds)
                {
                    if (catalog.Mods.ById(mid) is { } mDef)
                        keptMods.Add(mDef.Roll(ModSection.Explicit, Random.Shared));
                }

                var updated = entry.Item with
                {
                    Mods = keptMods,
                    Note = null,
                };

                inv.Remove(row, entry.Id);
                var placed = inv.Add(row, entry.X, entry.Y, updated);
                if (player.Connection.PlayerSent && !player.Closed && !player.LeavingArea)
                {
                    await Program.Send(
                        player,
                        InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), [entry.Id], [placed]),
                        $"uniqueemporium: migrate {name} to Atlas Idol mods");
                }
                repaired++;
            }
        }

        if (repaired > 0)
            Tell(player, $"Unique Emporium: migrated {repaired} legacy Idol(s) to authentic Atlas Idol mods.");
    }

    internal static bool IsEndlessStrandArea(Player player) =>
        !Game.InTown(player)
        && player.Layout is not null
        && Game.MapRunOf(player) is null
        && player.Layout.Id.Contains("Strand", StringComparison.OrdinalIgnoreCase);

    static bool HasTrinketEquipped(Player player, string name)
    {
        foreach (var entry in Game.ItemsOf(player).Items(54)) // HeistTables.TrinketRow = 54
        {
            if (string.Equals(EmporiumNameOf(entry.Item), name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static bool HasPlacedIdol(Player player, string name)
    {
        var inv = Game.ItemsOf(player);
        foreach (byte row in new byte[] { 62, 89 })
        {
            foreach (var entry in inv.Items(row))
            {
                if (entry.Item.Identified && string.Equals(EmporiumNameOf(entry.Item), name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    static int GetPlacedEmporiumModValue(Player player, string name, string modId, int fallback)
    {
        var inv = Game.ItemsOf(player);
        var catalog = Game.ItemsFor(player);
        foreach (byte row in new byte[] { 62, 89 })
        {
            foreach (var entry in inv.Items(row))
            {
                if (entry.Item.Identified && string.Equals(EmporiumNameOf(entry.Item), name, StringComparison.OrdinalIgnoreCase))
                    return GetEmporiumModValue(entry.Item, catalog, modId, fallback);
            }
        }
        return fallback;
    }

    static bool IsHeistOrMapArea(Player player) =>
        IsMapOrStrandArea(player) || player.Layout.Id.Contains("Heist", StringComparison.OrdinalIgnoreCase);

    static List<string> GetCachedAreaMechanics(Player player)
    {
        ulong inst = player.InstanceNumber;
        double now = Game.AreaTime(player);
        if (inst != 0 && CachedAreaMechanics.TryGetValue(inst, out var cached) && now - cached.At < 3.0)
            return cached.Mechanics;

        var computed = DetectDistinctAreaLeagueMechanics(player, ActiveMapModsOf(player));
        if (inst != 0)
        {
            if (CachedAreaMechanics.Count > 256) CachedAreaMechanics.Clear();
            CachedAreaMechanics[inst] = (now, computed);
        }
        return computed;
    }

    static List<string> DetectDistinctAreaLeagueMechanics(Player player, MapMods? mapMods)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ScanText(string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (var (token, label) in LeagueMechanicTokens)
            {
                if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
                    found.Add(label);
            }
        }

        if (IsEndlessStrandArea(player))
            found.Add("Endless Strand");

        if (mapMods is not null && mapMods.Stats.Any(kv => kv.Value != 0 && !NonExplicitMapMetadataStats.Contains(kv.Key)))
            found.Add("Map Mods");

        if (mapMods is not null)
        {
            foreach (var (statId, val) in mapMods.Stats)
            {
                if (val != 0)
                    ScanText(Program.Stats.Name(statId));
            }
        }

        if (player.Instance?.KeptAreaStats is { } kept)
        {
            foreach (var (statId, val) in kept)
            {
                if (val != 0)
                    ScanText(Program.Stats.Name(statId));
            }
        }

        var area = player.Area;
        foreach (var m in area.Monsters.Values)
            ScanText(m.Variety?.Id);
        foreach (var m in area.DormantMonsters.Values)
            ScanText(m.Variety?.Id);

        if (found.Count == 0)
            found.Add("Area");

        return [.. found];
    }

    static Item? CreateTierMatchedCorruptedMap(Player player, int areaLevel)
    {
        var catalog = Game.ItemsFor(player);
        _mapBasesByTier ??= BuildMapBasesByTier();

        int desiredTier = Math.Clamp(areaLevel - 67, 1, 17);
        var exact = _mapBasesByTier.Where(x => x.Tier == desiredTier)
            .Select(x => catalog.Find(x.BaseId))
            .Where(bt => bt is { Supported: true })
            .ToList();
        if (exact.Count == 0)
        {
            exact = _mapBasesByTier.Where(x => x.Tier <= desiredTier)
                .OrderByDescending(x => x.Tier)
                .Select(x => catalog.Find(x.BaseId))
                .Where(bt => bt is { Supported: true })
                .Take(12)
                .ToList();
        }
        var chosen = exact.Count > 0
            ? exact[Random.Shared.Next(exact.Count)]
            : catalog.Find("Metadata/Items/Maps/MapWorldsStrand");
        if (chosen is not { Supported: true }) return null;

        var rng = Random.Shared;
        byte itemLevel = (byte)Math.Clamp(Math.Max(areaLevel, chosen.DropLevel), 68, 86);
        var baseMap = ItemCatalog.Create(chosen, random: rng) with
        {
            ItemLevel = itemLevel,
            Quality = 20,
        };
        var rolled = Game.RollsFor(player).Roll(baseMap, ItemRarity.Rare, rng);
        return rolled with { Corrupted = true, Identified = true };
    }

    static List<(string BaseId, int Tier)> BuildMapBasesByTier()
    {
        var list = new List<(string BaseId, int Tier)>();
        var baseIdsByRow = new Dictionary<int, string>();
        foreach (var r in ClientTables.TableOrEmpty("BaseItemTypes"))
        {
            if (r.TextOrNull("Id") is { Length: > 0 } id && id.StartsWith("Metadata/Items/Maps/MapWorlds", StringComparison.Ordinal))
                baseIdsByRow[r.Index] = id;
        }
        foreach (var r in ClientTables.TableOrEmpty("Maps"))
        {
            if (r.IntOrNull("BaseItemTypesKey") is int bKey
                && baseIdsByRow.TryGetValue(bKey, out string? baseId)
                && r.IntOrNull("Tier") is int tier and >= 1 and <= 17)
            {
                list.Add((baseId, tier));
            }
        }
        return list;
    }

    static void ClampHeistAlertIfPresent(Player player)
    {
        // Safely reflect into Heist module controller if loaded so uniqueemporium has zero hard assembly dependency on Heist.dll
        try
        {
            var heistAsm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Heist");
            if (heistAsm is null) return;
            var modType = heistAsm.GetType("GameServer.Modules.Heist.HeistModule");
            var ctrlProp = modType?.GetProperty("Controller", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (ctrlProp?.GetValue(null) is not { } ctrl) return;
            var forMethod = ctrl.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "For" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(InstanceState));
            if (forMethod is null) return;
            var state = forMethod.Invoke(ctrl, [player.Instance]);
            if (state is null) return;
            var alertProp = state.GetType().GetProperty("AlertLevel");
            var lockProp = state.GetType().GetProperty("LockdownActive");
            if (lockProp?.GetValue(state) is true)
                HeistLockdownReached[player.InstanceNumber] = true;
            if (alertProp?.GetValue(state) is float alert && alert > 0.99f)
            {
                alertProp.SetValue(state, 0.99f);
                lockProp?.SetValue(state, false);
            }
        }
        catch { }
    }

    static void TryRollDirectEmporiumDrop(DropRoll d)
    {
        var ds = Settings.Drops;
        if (!ds.Enabled || ds.DropRateMultiplier <= 0 || ds.DirectChaseChance <= 0) return;
        if (d.Monster.Level < ds.MinAreaLevel || AllEntries.Count == 0) return;

        double rarityMult = d.Monster.Rarity switch
        {
            MonsterRarity.Unique => 1.0,
            MonsterRarity.Rare => 0.15,
            MonsterRarity.Magic => 0.03,
            _ => 0.005,
        };
        double qtyFactor = Math.Clamp(d.Quantity * Math.Sqrt(Math.Max(1.0, d.Rarity)), 0.1, 8.0);
        double chance = ds.DirectChaseChance * ds.DropRateMultiplier * rarityMult * qtyFactor;
        if (chance <= 0 || Random.Shared.NextDouble() >= chance) return;

        double totalWeight = 0;
        foreach (var e in AllEntries)
            totalWeight += Math.Max(0.0001, e.Definition.DropWeight ?? 0.0014);

        double roll = Random.Shared.NextDouble() * totalWeight;
        EmporiumEntry picked = AllEntries[0];
        foreach (var e in AllEntries)
        {
            roll -= Math.Max(0.0001, e.Definition.DropWeight ?? 0.0014);
            if (roll <= 0) { picked = e; break; }
        }

        if (CreateEmporiumItem(d.Player, picked, Random.Shared, identified: !ds.UnidentifiedOnDrop) is { } dropItem)
        {
            d.Made.Add(dropItem);
        }
    }
}
