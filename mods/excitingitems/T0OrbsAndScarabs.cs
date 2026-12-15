using System.Collections.Concurrent;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

// The 2 T0 Currencies (Orb of the Unwritten, Tears of Kalandra) and 2 T0 Horned Scarabs
// (Horned Scarab of the Apocrypha, Horned Scarab of the Kaleidoscope).
public sealed partial class ExcitingItemsMod
{
    const string UnwrittenId = "Metadata/Items/Currency/LocalExileUnwrittenOrb";
    const string KalandraTearsId = "Metadata/Items/Currency/LocalExileKalandraTears";
    const string ApocryphaScarabId = "Metadata/Items/Scarabs/LocalExileScarabApocrypha";
    const string KaleidoscopeScarabId = "Metadata/Items/Scarabs/LocalExileScarabKaleidoscope";

    static readonly string[] UberApocryphaVarieties =
    [
        "Metadata/Monsters/MavenBoss/TheMavenEnraged_",
        "Metadata/Monsters/AtlasExiles/AtlasExile5",
        "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss",
        "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss",
    ];

    static readonly ConcurrentDictionary<string, bool> _apocryphaArmed = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<(ulong Instance, uint ObjectId), bool> _apocryphaBosses = new();
    static readonly ConcurrentDictionary<ulong, bool> _apocryphaPopulated = new();

    void HookT0Scarabs(string id)
    {
        GameEvents.MapDeviceAcceptsItem.Add(id, (_, _, baseId) =>
            baseId is ApocryphaScarabId or KaleidoscopeScarabId);

        GameEvents.MapOpening.Add(id, request =>
        {
            if (request.Opening is not { } opening || request.Campaign) return;

            bool hasApocrypha = false;
            bool hasKaleidoscope = false;
            var otherScarabIndices = new HashSet<int>();
            var otherScarabSlots = new List<MapDevice.Slot>();

            for (int i = 0; i < request.Slots.Count; i++)
            {
                var slot = request.Slots[i];
                string bid = slot.BaseId;
                if (bid == ApocryphaScarabId) hasApocrypha = true;
                else if (bid == KaleidoscopeScarabId) hasKaleidoscope = true;
                else if (MapDevice.IsScarab(slot.TypeHash) || bid.StartsWith("Metadata/Items/Scarabs/", StringComparison.Ordinal))
                {
                    otherScarabIndices.Add(i);
                    otherScarabSlots.Add(slot);
                }
            }

            if (hasApocrypha)
            {
                string charName = Program.CharacterName(request.Player);
                if (!string.IsNullOrEmpty(charName))
                    _apocryphaArmed[charName] = true;
                request.Reason = "";
            }

            if (hasKaleidoscope)
            {
                // Preserve every other Scarab slot from consumption!
                var baseConsume = request.ConsumeSlots?.ToList() ?? Enumerable.Range(0, request.Slots.Count).ToList();
                request.ConsumeSlots = [.. baseConsume.Where(idx => !otherScarabIndices.Contains(idx))];
                request.Reason = "";

                if (otherScarabSlots.Count > 0)
                {
                    int emptySlots = Math.Max(0, 6 - request.Slots.Count);
                    int distinctOther = otherScarabSlots.Select(s => s.TypeHash).Distinct().Count();
                    int mult = Math.Max(1, Math.Max(emptySlots, distinctOther));

                    if (mult > 1)
                    {
                        var boostedFragments = new Dictionary<uint, int>(opening.Mods.Fragments);
                        foreach (var s in otherScarabSlots)
                        {
                            foreach (var (statId, val) in ReadScarabFragmentStats(s.BaseRow))
                                boostedFragments[statId] = boostedFragments.GetValueOrDefault(statId) + val * (mult - 1);
                        }
                        opening = opening with { Mods = opening.Mods.WithFragmentStats(boostedFragments) };
                        request.Opening = opening;
                    }
                    Tell(request.Player, $"Horned Scarab of the Kaleidoscope: preserved {otherScarabSlots.Count} scarab(s) at {mult}x effect.");
                }
            }
        });

        GameEvents.AreaPopulated.Add(id, async pop =>
        {
            var player = pop.Player;
            if (Game.MapRunOf(player) is not { } run) return;
            string charName = Program.CharacterName(player);
            if (!_apocryphaArmed.TryRemove(charName, out bool armed) || !armed) return;
            if (!_apocryphaPopulated.TryAdd(player.InstanceNumber, true)) return;

            await SpawnApocryphaUberBossAsync(player, pop, run.Mods);
        });

        GameEvents.Drops.Add(id, d =>
        {
            if (d.Monster.ObjectId == 0) return;
            if (!_apocryphaBosses.TryRemove((d.Player.InstanceNumber, d.Monster.ObjectId), out _)) return;

            bool spawnGem = Random.Shared.Next(2) == 0;
            if (spawnGem)
            {
                var gemChoice = _choices.AwakenedGems ?? new();
                var catalog = Game.ItemsFor(d.Player);
                var all = catalog.AwakenedShopGems();
                var exceptional = all.Where(g => catalog.Gem(g.Type) is { IsExceptional: true }).ToList();
                var pool = exceptional.Count > 0 ? exceptional : all;
                if (pool.Count > 0)
                {
                    var pick = pool[Random.Shared.Next(pool.Count)];
                    d.Made.Add(ItemCatalog.Create(pick.Type) with { GemVariant = pick.Variant.Index });
                    Tell(d.Player, $"* Apocrypha Uber Boss dropped {pick.Variant.Name}!");
                    return;
                }
            }

            if (MakeFoilT0Unique(d.Player, Random.Shared) is { } foil)
            {
                d.Made.Add(foil.Item);
                Tell(d.Player, $"* Apocrypha Uber Boss dropped Foil T0 Unique: {foil.Name}!");
            }
        });
    }

    static IEnumerable<(uint StatId, int Value)> ReadScarabFragmentStats(int baseRow)
    {
        if (baseRow < 0) yield break;
        if (ClientTables.TableOrNull("MapFragmentMods") is not { } table) yield break;
        var mods = Program.Items?.Mods;
        if (mods is null) yield break;

        foreach (var row in table)
        {
            if (row.IntOrNull("BaseItemTypesKey") != baseRow) continue;
            foreach (int modRow in row.Ints("ModsKeys"))
            {
                if (mods.All.FirstOrDefault(m => m.Row == modRow) is not { } mod) continue;
                foreach (var st in mod.Stats)
                {
                    int v = st.Max != 0 ? st.Max : st.Min;
                    if (v != 0) yield return (st.Id, v);
                }
            }
        }
    }

    async Task SpawnApocryphaUberBossAsync(Player player, AreaPopulated pop, MapMods mapMods)
    {
        if (Game.Monsters is null) return;
        string pickedId = UberApocryphaVarieties[Random.Shared.Next(UberApocryphaVarieties.Length)];
        if (Game.Monsters.Find(pickedId) is not { Supported: true } variety)
        {
            pickedId = "Metadata/Monsters/MavenBoss/TheMavenEnraged_";
            variety = Game.Monsters.Find(pickedId);
            if (variety is not { Supported: true }) return;
        }

        double now = Game.AreaTime(player);
        var origin = player.Walk.Position(now);
        var mapBoss = player.Area.Monsters.Values.FirstOrDefault(m => m.Hostile && !m.Dead && m.Rarity == MonsterRarity.Unique);
        var (x, y) = mapBoss is not null
            ? mapBoss.Walk.Position(now)
            : pop.Taken.Count > 0
                ? pop.Taken.OrderByDescending(pt => (pt.X - origin.X) * (pt.X - origin.X) + (pt.Y - origin.Y) * (pt.Y - origin.Y)).First()
                : origin;

        // Infuse with Essence & Tormented Spirit monster mods + explicit map mod stats
        var affixes = new List<ItemMod>();
        var statMap = new Dictionary<uint, int>();
        foreach (var kv in mapMods.Stats)
        {
            if (kv.Value != 0) statMap[kv.Key] = kv.Value;
        }
        var allMods = Game.ItemsFor(player).Mods.All;
        var essencePool = allMods.Where(m => m.Id.StartsWith("MonsterModEssence", StringComparison.Ordinal)).ToList();
        var spiritPool = allMods.Where(m => m.Id.Contains("Torment", StringComparison.OrdinalIgnoreCase) && m.Domain == 3).ToList();
        void AddMods(IEnumerable<ModCatalog.Mod> chosen)
        {
            foreach (var m in chosen)
            {
                var rolled = m.Roll(ModSection.Explicit, Random.Shared);
                affixes.Add(rolled);
                for (int i = 0; i < m.Stats.Count && i < rolled.Values.Count; i++)
                    statMap[m.Stats[i].Id] = statMap.GetValueOrDefault(m.Stats[i].Id) + rolled.Values[i];
            }
        }
        AddMods(essencePool.OrderBy(_ => Random.Shared.Next()).Take(2));
        AddMods(spiritPool.OrderBy(_ => Random.Shared.Next()).Take(2));

        var modSet = affixes.Count > 0 || statMap.Count > 0
            ? new MonsterModSet(affixes, [], new MonsterModEffects(statMap))
            : null;
        var extraStats = statMap.Select(kv => (kv.Key, kv.Value)).ToList();

        byte spawnLevel = (byte)Math.Clamp(Math.Max((int)pop.Level + 2, 85), 1, 100);
        uint id = await Game.SpawnMonster(
            player,
            variety,
            spawnLevel,
            MonsterRarity.Unique,
            x,
            y,
            name: $"Apocryphal {variety.Name}",
            friendly: false,
            log: true,
            damagedLife: null,
            mods: modSet,
            alone: true,
            extraStats: extraStats.Count > 0 ? extraStats : null);

        if (id != 0)
        {
            _apocryphaBosses[(player.InstanceNumber, id)] = true;
            Tell(player, $"Horned Scarab of the Apocrypha: Apocryphal {variety.Name} awaits in this map!");
        }
    }

    static (Item Item, string Name)? MakeFoilT0Unique(Player player, Random rng)
    {
        var uniques = Game.UniquesFor(player);
        var drops = Game.DropsFor(player);
        var catalog = Game.ItemsFor(player);
        var candidates = uniques.All
            .Select(u => (Def: u, Weight: drops.UniqueWeight(u.Name)))
            .Where(x => x.Weight > 0 && x.Weight <= 0.015 && !x.Def.Name.StartsWith("Replica ", StringComparison.Ordinal))
            .OrderBy(x => x.Weight)
            .Take(80)
            .ToList();
        if (candidates.Count == 0)
            candidates = uniques.All.Select(u => (Def: u, Weight: drops.UniqueWeight(u.Name))).Where(x => x.Weight > 0).Take(80).ToList();
        if (candidates.Count == 0) return null;

        var pick = candidates[rng.Next(candidates.Count)].Def;
        if (uniques.Create(pick, rng) is not { } created) return null;
        return (created with { RelicStyle = FoilStyle("amethyst") ?? 1, Identified = true }, pick.Name);
    }

    // ---- Orb of the Unwritten (8-mod Rare merge: up to 4 Prefixes + 4 Suffixes + both implicit sets) ----

    Item UnwrittenUse(Player player, Item target, Random random)
    {
        const string name = "Orb of the Unwritten";
        if (target.Rarity != ItemRarity.Rare)
        { Tell(player, $"{name}: use it on a Rare item."); return target; }
        var catalog = Game.ItemsFor(player);
        if (catalog.ByHash(target.TypeHash) is not { } targetType
            || targetType.Class is "Jewel" or "AbyssJewel" or "Map" or "MapKey" or "AtlasRelic" or "Trinket"
            || target.Components.Contains("Flask"))
        { Tell(player, $"{name}: use it on a Rare piece of equipment."); return target; }

        if (GivenUp(player, target, UnwrittenId, name, "the first Rare item (to absorb)", "the second Rare item of the same class") is not { } donor)
            return target;

        if (catalog.ByHash(donor.Item.TypeHash) is not { } donorType || donorType.Class != targetType.Class)
        { Tell(player, $"{name}: both items must be of the same class ({targetType.Class})."); return target; }

        if (!Destroy(player, donor.Row, donor.Id, "orb of the unwritten"))
        { Tell(player, $"{name}: the first item moved; choose again."); _chosen.Remove(player); return target; }
        _chosen.Remove(player);

        var mods = catalog.Mods;

        // Combine both Implicit sets (deduplicating identical hashes)
        var implicits = new List<ItemMod>();
        var impHashes = new HashSet<ushort>();
        foreach (var im in target.Mods.Concat(donor.Item.Mods).Where(m => m.Section == ModSection.Implicit))
        {
            if (impHashes.Add(im.Hash)) implicits.Add(im);
        }

        // Collect all explicit mods from both items; keep fractured first, deduplicate families & hashes, highest tier first
        var targetFrac = target.FracturedIndexes();
        var donorFrac = donor.Item.FracturedIndexes();

        var prefixes = new List<(ItemMod Mod, bool Fractured, int Level, HashSet<int> Families)>();
        var suffixes = new List<(ItemMod Mod, bool Fractured, int Level, HashSet<int> Families)>();

        void Collect(Item src, IReadOnlySet<int> fracSet)
        {
            for (int i = 0; i < src.Mods.Count; i++)
            {
                var m = src.Mods[i];
                if (m.Section != ModSection.Explicit) continue;
                var def = mods.ByHash(m.Hash);
                if (def is null) continue;
                var entry = (m, fracSet.Contains(i), def.Level, def.Families.ToHashSet());
                if (def.GenerationType == ItemRolls.Prefix) prefixes.Add(entry);
                else if (def.GenerationType == ItemRolls.Suffix) suffixes.Add(entry);
            }
        }
        Collect(target, targetFrac);
        Collect(donor.Item, donorFrac);

        static List<ItemMod> PickSide(List<(ItemMod Mod, bool Fractured, int Level, HashSet<int> Families)> pool, Random rng)
        {
            var chosen = new List<(ItemMod Mod, bool Fractured)>();
            var usedFamilies = new HashSet<int>();
            var usedHashes = new HashSet<ushort>();
            foreach (var entry in pool.OrderByDescending(e => e.Fractured).ThenByDescending(e => e.Level).ThenBy(_ => rng.Next()))
            {
                if (chosen.Count >= 4) break;
                if (!usedHashes.Add(entry.Mod.Hash)) continue;
                if (entry.Families.Any(usedFamilies.Contains)) continue;
                foreach (int f in entry.Families) usedFamilies.Add(f);
                chosen.Add((entry.Mod, entry.Fractured));
            }
            return [.. chosen.OrderByDescending(c => c.Fractured).Select(c => c.Mod)];
        }

        var pickedPrefixes = PickSide(prefixes, random);
        var pickedSuffixes = PickSide(suffixes, random);

        // Fractured explicit mods must sit at the front of the explicit section
        var tFracMods = target.Mods.Where((m, i) => m.Section == ModSection.Explicit && targetFrac.Contains(i)).ToHashSet();
        var dFracMods = donor.Item.Mods.Where((m, i) => m.Section == ModSection.Explicit && donorFrac.Contains(i)).ToHashSet();
        bool IsFrac(ItemMod m) => tFracMods.Contains(m) || dFracMods.Contains(m);

        var allExplicits = pickedPrefixes.Concat(pickedSuffixes).ToList();
        var fracturedExp = allExplicits.Where(IsFrac).ToList();
        var normalExp = allExplicits.Where(m => !IsFrac(m)).ToList();

        var finalMods = new List<ItemMod>(implicits.Count + allExplicits.Count);
        finalMods.AddRange(implicits);
        finalMods.AddRange(fracturedExp);
        finalMods.AddRange(normalExp);
        finalMods.AddRange(target.Mods.Where(m => m.Section is not (ModSection.Implicit or ModSection.Explicit)));

        Tell(player, $"{name}: forged an {allExplicits.Count}-mod item ({pickedPrefixes.Count}P/{pickedSuffixes.Count}S) with {implicits.Count} implicit(s).");
        return target with
        {
            Mods = finalMods,
            FracturedCount = (byte)fracturedExp.Count,
            Influences = target.Influences | donor.Item.Influences,
            ItemLevel = Math.Max(target.ItemLevel, donor.Item.ItemLevel),
            RequiredLevel = null,
            Note = WithLine(target.Note, $"Orb of the Unwritten: {pickedPrefixes.Count}P/{pickedSuffixes.Count}S"),
        };
    }

    // ---- Tears of Kalandra (Corrupted/Mirrored Unique -> Uncorrupted Rare keeping 1 signature mod as permanent Implicit) ----

    Item KalandraTearsUse(Player player, Item target, Random random)
    {
        const string name = "Tears of Kalandra";
        if (target.Rarity != ItemRarity.Unique || (!target.Corrupted && !target.Mirrored))
        { Tell(player, $"{name}: use it on a Corrupted or Mirrored Unique item."); return target; }

        var catalog = Game.ItemsFor(player);
        if (catalog.ByHash(target.TypeHash) is not { } type
            || target.Components.Contains("Flask")
            || type.Class is "Map" or "MapKey" or "AtlasRelic" or "Trinket")
        { Tell(player, $"{name}: use it on Corrupted or Mirrored Unique equipment or a jewel."); return target; }

        var mods = catalog.Mods;
        _ordinaryStats ??= [.. mods.All.Where(m => m.GenerationType is ItemRolls.Prefix or ItemRolls.Suffix && m.Domain == 1 && m.Stats.Count > 0 && MostWeight(m) > 0)
            .Select(m => m.Stats[0].Id)];

        var explicits = target.Mods.Where(m => m.Section == ModSection.Explicit)
            .Select(m => (Mod: m, Def: mods.ByHash(m.Hash)))
            .Where(p => p.Def is { Stats.Count: > 0 })
            .ToList();

        if (explicits.Count == 0)
        { Tell(player, $"{name}: that unique has no signature modifier to preserve."); return target; }

        // Prefer signature unique-only mods over ordinary rollable life/res stats
        var signaturePool = explicits.Where(p => p.Def!.Stats.Any(s => !_ordinaryStats.Contains(s.Id))).ToList();
        var picked = (signaturePool.Count > 0 ? signaturePool : explicits)[random.Next((signaturePool.Count > 0 ? signaturePool : explicits).Count)];

        var preserved = picked.Mod with { Section = ModSection.Implicit };
        var implicits = (type.Implicits ?? []).Select(m => m.Roll(ModSection.Implicit, random)).ToList();
        implicits.Add(preserved);

        // Roll a fresh 4-6 mod Rare of the same base type around the preserved unique implicit
        var blankRare = ItemCatalog.Create(type) with
        {
            ItemLevel = Math.Max((byte)68, target.ItemLevel),
            Rarity = ItemRarity.Rare,
            Identified = true,
            Corrupted = false,
            Mirrored = false,
            Sockets = target.Sockets,
            Links = target.Links,
            Quality = target.Quality,
            Influences = target.Influences,
        };
        var rolled = Game.RollsFor(player).Roll(blankRare, ItemRarity.Rare, random);
        var freshExplicits = rolled.Mods.Where(m => m.Section == ModSection.Explicit).ToList();
        var finalMods = implicits.Concat(freshExplicits).ToList();

        string sigText = mods.Describe(picked.Mod);
        Tell(player, $"{name}: preserved [{sigText}] as a permanent implicit on an uncorrupted Rare {type.Name}!");
        return rolled with
        {
            Mods = finalMods,
            Corrupted = false,
            Mirrored = false,
            FracturedCount = 0,
            Identified = true,
            RequiredLevel = null,
            Note = WithLine(target.Note, $"Tears of Kalandra: preserved {sigText}"),
        };
    }

    async Task GiveT0TestItems(Player player)
    {
        var catalog = Game.ItemsFor(player);
        string[] ids = [UnwrittenId, KalandraTearsId, ApocryphaScarabId, KaleidoscopeScarabId];
        int given = 0;
        foreach (string oid in ids)
        {
            if (catalog.Find(oid) is not { Supported: true } type) continue;
            await GiveItem(player, MakeOrbItem(type, (ushort)Math.Min(5, Math.Max(1, (int)type.MaxStack))), type.Name);
            given++;
        }
        Tell(player, given > 0
            ? $"Exciting Items: granted 5 each of {given} T0 currencies & scarabs (Orb of the Unwritten, Tears of Kalandra, Apocrypha & Kaleidoscope Scarabs)."
            : "Exciting Items: T0 currency/scarab items are not registered yet.");
    }
}
