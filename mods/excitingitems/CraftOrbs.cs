using GameServer.Core.Protocol.Instance;

public sealed partial class ExcitingItemsMod
{
    const string PrismId = "Metadata/Items/Currency/LocalExileFlawlessPrism";
    const string PrefixTuningId = "Metadata/Items/Currency/LocalExilePrefixTuningOrb";
    const string SuffixTuningId = "Metadata/Items/Currency/LocalExileSuffixTuningOrb";
    const string EntropyId = "Metadata/Items/Currency/LocalExileEntropyShard";
    const string CullingId = "Metadata/Items/Currency/LocalExileCullingOrb";
    const string EnshrinementId = "Metadata/Items/Currency/LocalExileEnshrinementOrb";
    const string TranspositionId = "Metadata/Items/Currency/LocalExileTranspositionOrb";
    const string CrystallizationId = "Metadata/Items/Currency/LocalExileCrystallizationOrb";
    const string SculptorId = "Metadata/Items/Currency/LocalExileSculptorsChisel";
    const string AshId = "Metadata/Items/Currency/LocalExileCruciblesAsh";
    const string OverclockId = "Metadata/Items/Currency/LocalExileEldritchOverclock";

    // The crafting orbs (content/craftorbs.json). Each drop chance is 1 in N normal monsters (magic 3 times as likely,
    // rare 6, unique 10; 0: never). A Divine Orb is about 1 in 148,000 with Loot Rework's defaults.
    //   Flawless Prism: quality of an item or a gem becomes PrismMin..PrismMax.
    //   Prefix / Suffix Tuning Orb: one random prefix (suffix) that comes in tiers gets another tier.
    //   Shard of Entropy: every modifier that comes in tiers gets a random tier, then the item is corrupted.
    //   Orb of Culling: removes the modifier of the lowest tier.
    //   Orb of Enshrinement: one random prefix or suffix becomes an implicit.
    //   Orb of Transposition: one prefix becomes a suffix of its kind and one suffix a prefix of its kind.
    //   Orb of Crystallization: a random modifier leaves a rare for a corrupted jewel that holds only it.
    //   Sculptor's Chisel of Delirium: a rare Cluster Jewel gets another notable and more small passives.
    //   Crucible's Ash: the item's base becomes the next one up in its class.
    //   Eldritch Overclock: Eldritch implicits go up tiers; a curse implicit and one negative modifier are the price.
    sealed record CraftOrbChoices(bool Enabled = true, bool AnyItem = false,
        int PrismDrop = 50000, int PrismMin = 20, int PrismMax = 60, bool PrismNeverLowers = true,
        int PrefixTuningDrop = 600000, int SuffixTuningDrop = 600000, bool TuningItemLevel = true, bool TuningByWeight = false,
        int EntropyDrop = 1500000, bool EntropyCorrupts = true,
        int CullingDrop = 4500000,
        int EnshrinementDrop = 15000000, int EnshrinementMostImplicits = 3,
        int TranspositionDrop = 250000,
        int CrystallizationDrop = 550000, int CrystallizationMinMods = 4, bool CrystallizationDestroys = true,
        int SculptorDrop = 3000000, int SculptorPassives = 3, int SculptorNotablesLarge = 4, int SculptorNotablesMedium = 3, int SculptorNotablesSmall = 2,
        int AshDrop = 7500000, bool AshSpecialItems = false,
        int OverclockDrop = 600000, int OverclockTiers = 2, int OverclockBeyondPercent = 25, int OverclockFlipPercent = 200, bool OverclockCurse = true,
        int OverclockBoss = 300, string[]? EldritchBosses = null, string[]? EndgameBosses = null,
        int UsurpationDrop = 1800000, int UsurpationBoss = 100, int UsurpationElevatedPercent = 20,
        int MoteDrop = 700000, bool MoteAnyModifier = false, string[]? MoteBlocked = null,
        int TinctureDrop = 2250000,
        int TwinSoulDrop = 5000000, int TwinSoulBoss = 800, int TwinSoulPercent = 200,
        int VialDrop = 1500000, int VialPercent = 100,
        int VaalResonatorDrop = 2250000, int VaalResonatorFossils = 2, int VaalResonatorDestroy = 50,
        int ChiselDrop = 400000,
        int CompassDrop = 55000, int HeresyMaps = 10, int HeresyPossessedMore = 85, int HeresyPossessedBase = 85, string[]? Heresies = null,
        int PendulumDrop = 10000, int PendulumLevel = 83, int PendulumBoss = 60, int PendulumSpecialBoss = 25, string[]? PendulumAreas = null,
        int PendulumNightmareBoss = 2, string[]? PendulumNightmareAreas = null,
        int PendulumMin = 75, int PendulumMax = 150, int PendulumModPercent = 200,
        int BlueprintDrop = 1925000, string BlueprintLook = "twisted", string BlueprintChances = "100,30,10,1", int BlueprintWiderPercent = 25,
        int BlueprintBorrowChance = 2, int BlueprintBorrowPool = 8, bool BlueprintUntested = true,
        int BlueprintRareTwistChance = 20, int BlueprintCurioTwistedChance = 25, int BlueprintCurioRareOrbChance = 2,
        int BlueprintNaturalUniqueChance = 200,
        int InkDrop = 500000, string[]? InkBonuses = null,
        int ParableDrop = 3750000, int ParableLevel = 20, int ParableCostPercent = 130, bool ParableKeepsQuality = false, string[]? ParableTags = null,
        int UnwrittenDrop = 18000000, int KalandraTearsDrop = 12000000,
        int ApocryphaScarabDrop = 2500000, int KaleidoscopeScarabDrop = 3000000);

    static readonly (string Id, string Name, string[] Words)[] CraftOrbNames =
    [
        (PrismId, "Flawless Prism", ["prism", "flawless", "quality"]),
        (PrefixTuningId, "Prefix Tuning Orb", ["prefix", "prefixtuning"]),
        (SuffixTuningId, "Suffix Tuning Orb", ["suffix", "suffixtuning"]),
        (EntropyId, "Shard of Entropy", ["entropy", "shard"]),
        (CullingId, "Orb of Culling", ["culling", "cull"]),
        (EnshrinementId, "Orb of Enshrinement", ["enshrine", "enshrinement"]),
        (TranspositionId, "Orb of Transposition", ["transposition", "transpose", "swap"]),
        (CrystallizationId, "Orb of Crystallization", ["crystallization", "crystal", "crystallize"]),
        (SculptorId, "Sculptor's Chisel of Delirium", ["sculptor", "chisel"]),
        (AshId, "Crucible's Ash", ["ash", "crucible"]),
        (OverclockId, "Eldritch Overclock", ["overclock", "eldritch"]),
        (UsurpationId, "Orb of Usurpation", ["usurpation", "usurp", "steal"]),
        (MoteId, "Mote of Convergence", ["mote", "convergence"]),
        (TinctureId, "Tincture of Severance", ["tincture", "severance"]),
        (TwinSoulId, "Orb of the Twin-Soul", ["twin", "twinsoul"]),
        (VialId, "Vial of Symbiosis", ["vial", "symbiosis"]),
        (VaalResonatorId, "Vaal Resonator", ["resonator", "vaalresonator"]),
        (ParableId, "Gemcutter's Parable", ["parable", "gemcutter"]),
        (ChiselId, "Scribe's Chisel", ["scribe", "scribes", "lock"]),
        (CompassId, "Cartographer's Compass of Heresy", ["compass", "heresy"]),
        (PendulumId, "Cartographer's Pendulum", ["pendulum"]),
        (BlueprintId, "Blueprint of the Forged", ["blueprint", "forged", "twisted"]),
        (InkId, "Ink of the Ancestors", ["ink", "ancestors"]),
        (UnwrittenId, "Orb of the Unwritten", ["unwritten"]),
        (KalandraTearsId, "Tears of Kalandra", ["tears", "kalandra"]),
        (ApocryphaScarabId, "Horned Scarab of the Apocrypha", ["apocrypha"]),
        (KaleidoscopeScarabId, "Horned Scarab of the Kaleidoscope", ["kaleidoscope"]),
    ];

    /// <summary>The orb id for a command word ("/exciting orb prism"), or null.</summary>
    static string? CraftOrbByWord(string word) => CraftOrbNames.FirstOrDefault(o => o.Words.Contains(word)).Id;

    void CraftOrbDrops(DropRoll d, double weight)
    {
        var c = _choices.CraftOrbs ?? new();
        if (!c.Enabled) return;
        void Roll(string id, int chance, string name)
        {
            if (chance <= 0 || Random.Shared.NextDouble() * chance >= weight) return;
            if (Game.ItemsFor(d.Player).Find(id) is not { Supported: true } type) return;
            if (id == ChiselId) d.Made.Add(MakeOrbItem(type, 1));
            else d.Stacks.Add((id, 1));
            if (_choices.Announce) Tell(d.Player, $"* A {name} dropped.");
        }
        Roll(PrismId, c.PrismDrop, "Flawless Prism");
        Roll(PrefixTuningId, c.PrefixTuningDrop, "Prefix Tuning Orb");
        Roll(SuffixTuningId, c.SuffixTuningDrop, "Suffix Tuning Orb");
        Roll(EntropyId, c.EntropyDrop, "Shard of Entropy");
        Roll(CullingId, c.CullingDrop, "Orb of Culling");
        Roll(EnshrinementId, c.EnshrinementDrop, "Orb of Enshrinement");
        Roll(TranspositionId, c.TranspositionDrop, "Orb of Transposition");
        Roll(CrystallizationId, c.CrystallizationDrop, "Orb of Crystallization");
        Roll(SculptorId, c.SculptorDrop, "Sculptor's Chisel of Delirium");
        Roll(AshId, c.AshDrop, "Crucible's Ash");
        Roll(OverclockId, c.OverclockDrop, "Eldritch Overclock");
        Roll(UsurpationId, c.UsurpationDrop, "Orb of Usurpation");
        Roll(MoteId, c.MoteDrop, "Mote of Convergence");
        Roll(TinctureId, c.TinctureDrop, "Tincture of Severance");
        Roll(TwinSoulId, c.TwinSoulDrop, "Orb of the Twin-Soul");
        Roll(VialId, c.VialDrop, "Vial of Symbiosis");
        Roll(VaalResonatorId, c.VaalResonatorDrop, "Vaal Resonator");
        Roll(ParableId, c.ParableDrop, "Gemcutter's Parable");
        Roll(ChiselId, c.ChiselDrop, "Scribe's Chisel");
        Roll(CompassId, c.CompassDrop, "Cartographer's Compass of Heresy");
        PendulumDrops(d, c, weight);
        BlueprintDrops(d, c, weight);
        Roll(InkId, c.InkDrop, "Ink of the Ancestors");
        Roll(UnwrittenId, c.UnwrittenDrop, "Orb of the Unwritten");
        Roll(KalandraTearsId, c.KalandraTearsDrop, "Tears of Kalandra");
        Roll(ApocryphaScarabId, c.ApocryphaScarabDrop, "Horned Scarab of the Apocrypha");
        Roll(KaleidoscopeScarabId, c.KaleidoscopeScarabDrop, "Horned Scarab of the Kaleidoscope");
        BossOrbDrops(d, c);
    }

    Item? CraftOrbUse(Player player, Item target, string id, Random random)
    {
        var c = _choices.CraftOrbs ?? new();
        string name = CraftOrbNames.First(o => o.Id == id).Name;
        if (!c.Enabled) { Tell(player, $"{name}: turned off in Exciting Items' settings."); return target; }
        if (target.Foreseeing) return target;
        if (id == VaalResonatorId) return VaalResonatorUse(player, target, random, c);
        if (id == ParableId) return ParableUse(player, target, random, c);
        if (id == CompassId) return CompassUse(player, target, c);
        if (id == BlueprintId) return BlueprintUse(player, target, random, c);
        if (id == PendulumId) return PendulumUse(player, target, random, c);
        if (id == UnwrittenId) return UnwrittenUse(player, target, random);
        if (id == KalandraTearsId) return KalandraTearsUse(player, target, random);
        if (!c.AnyItem && (target.Corrupted || target.Mirrored)) { Tell(player, $"{name}: not on a corrupted or mirrored item."); return target; }
        return id switch
        {
            PrismId => PrismUse(player, target, random, c),
            PrefixTuningId => TuningUse(player, target, random, c, ItemRolls.Prefix, name),
            SuffixTuningId => TuningUse(player, target, random, c, ItemRolls.Suffix, name),
            EntropyId => EntropyUse(player, target, random, c),
            CullingId => CullingUse(player, target, random),
            ChiselId => ChiselUse(player, target, random),
            TranspositionId => TranspositionUse(player, target, random),
            CrystallizationId => CrystallizationUse(player, target, random, c),
            SculptorId => SculptorUse(player, target, random, c),
            AshId => AshUse(player, target, random, c),
            OverclockId => OverclockUse(player, target, random, c),
            UsurpationId => UsurpationUse(player, target, random, c),
            MoteId => MoteUse(player, target, random, c),
            TinctureId => TinctureUse(player, target, random),
            TwinSoulId => TwinSoulUse(player, target, random, c),
            VialId => VialUse(player, target, random, c),
            _ => EnshrinementUse(player, target, random, c),
        };
    }

    Item PrismUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        if (!target.Components.Contains("Quality") || target.AlternateQualityType is not null)
        { Tell(player, "Flawless Prism: use it on an item or a gem that has ordinary quality."); return target; }
        int low = Math.Clamp(Math.Min(c.PrismMin, c.PrismMax), 0, 255), high = Math.Clamp(Math.Max(c.PrismMin, c.PrismMax), 0, 255);
        int rolled = random.Next(low, high + 1);
        if (c.PrismNeverLowers && target.Quality >= high) { Tell(player, $"Flawless Prism: that already has {target.Quality}% quality."); return target; }
        if (c.PrismNeverLowers && rolled <= target.Quality) rolled = random.Next(target.Quality + 1, high + 1);
        Tell(player, $"Flawless Prism: quality is now {rolled}%.");
        var changed = target with { Quality = (byte)rolled };
        return _legacy is not null ? _legacy.RefreshAltGemNote(Game.ItemsFor(player), changed) : changed;
    }

    /// <summary>Every tier of a modifier, itself included, the best first; empty for one that has no tiers (essence,
    /// crafted and other special modifiers).</summary>
    static List<ModCatalog.Mod> TiersOf(ModCatalog mods, ModCatalog.Mod def)
    {
        if (def.Stats.Count == 0 || MostWeight(def) == 0 || def.EssenceOnly) return [];
        uint stat = def.Stats[0].Id;
        var all = mods.All.Where(m => m.ModType == def.ModType && m.GenerationType == def.GenerationType && m.Domain == def.Domain
            && m.Stats.Count > 0 && m.Stats[0].Id == stat && m.Families.SequenceEqual(def.Families) && MostWeight(m) > 0 && !m.EssenceOnly)
            .OrderByDescending(m => m.Level).ToList();
        return all.Count > 1 ? all : [];
    }

    /// <summary>The explicit modifiers of an item that come in tiers and are not fractured: its place, definition and tiers.</summary>
    static List<(int At, ModCatalog.Mod Def, List<ModCatalog.Mod> Tiers)> Tiered(ModCatalog mods, Item item)
    {
        var fractured = item.FracturedIndexes();
        var found = new List<(int, ModCatalog.Mod, List<ModCatalog.Mod>)>();
        for (int i = 0; i < item.Mods.Count; i++)
        {
            if (item.Mods[i].Section != ModSection.Explicit || fractured.Contains(i) || mods.ByHash(item.Mods[i].Hash) is not { } def) continue;
            if (TiersOf(mods, def) is { Count: > 1 } tiers) found.Add((i, def, tiers));
        }
        return found;
    }

    static ModCatalog.Mod PickTier(List<ModCatalog.Mod> from, Random random, bool byWeight)
    {
        if (!byWeight) return from[random.Next(from.Count)];
        long total = from.Sum(m => (long)MostWeight(m)), at = random.NextInt64(Math.Max(1, total));
        foreach (var m in from) { at -= MostWeight(m); if (at < 0) return m; }
        return from[^1];
    }

    Item TuningUse(Player player, Item target, Random random, CraftOrbChoices c, int side, string name)
    {
        string what = side == ItemRolls.Prefix ? "prefix" : "suffix";
        if (target.Rarity is not (ItemRarity.Magic or ItemRarity.Rare)) { Tell(player, $"{name}: use it on a magic or rare item."); return target; }
        var mods = Game.ItemsFor(player).Mods;
        var open = Tiered(mods, target).Where(t => t.Def.GenerationType == side)
            .Select(t => (t.At, t.Def, Others: t.Tiers.Where(m => m.Hash != t.Def.Hash && (!c.TuningItemLevel || m.Level <= target.ItemLevel)).ToList()))
            .Where(t => t.Others.Count > 0).ToList();
        if (open.Count == 0) { Tell(player, $"{name}: the item has no {what} with another tier it could have."); return target; }
        var (at, def, others) = open[random.Next(open.Count)];
        var picked = PickTier(others, random, c.TuningByWeight);
        var list = target.Mods.ToList();
        list[at] = picked.Roll(ModSection.Explicit, random);
        Tell(player, $"{name}: {def.Name} went {(picked.Level > def.Level ? "up" : "down")} to {picked.Name}.");
        return target with { Mods = list, RequiredLevel = null };
    }

    Item EntropyUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        if (target.Rarity is not (ItemRarity.Magic or ItemRarity.Rare)) { Tell(player, "Shard of Entropy: use it on a magic or rare item."); return target; }
        var mods = Game.ItemsFor(player).Mods;
        var tiered = Tiered(mods, target);
        if (tiered.Count == 0) { Tell(player, "Shard of Entropy: the item has no modifier that comes in tiers."); return target; }
        var list = target.Mods.ToList();
        int up = 0, down = 0;
        foreach (var (at, def, tiers) in tiered)
        {
            var allowed = tiers.Where(m => m.Level <= target.ItemLevel || m.Hash == def.Hash).ToList();
            var picked = allowed[random.Next(allowed.Count)];
            if (picked.Level > def.Level) up++; else if (picked.Level < def.Level) down++;
            list[at] = picked.Roll(ModSection.Explicit, random);
        }
        Tell(player, $"Shard of Entropy: {up} modifier(s) went up, {down} went down{(c.EntropyCorrupts ? "; the item is corrupted" : "")}.");
        return target with { Mods = list, RequiredLevel = null, Corrupted = target.Corrupted || c.EntropyCorrupts };
    }

    Item CullingUse(Player player, Item target, Random random)
    {
        if (target.Rarity is not (ItemRarity.Magic or ItemRarity.Rare)) { Tell(player, "Orb of Culling: use it on a magic or rare item."); return target; }
        var mods = Game.ItemsFor(player).Mods;
        var fractured = target.FracturedIndexes();
        // How far below its best tier each modifier is; one without tiers counts as its best.
        var ranked = target.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit && !fractured.Contains(p.i))
            .Select(p => (p.i, Def: mods.ByHash(p.m.Hash)))
            .Where(p => p.Def is { GenerationType: ItemRolls.Prefix or ItemRolls.Suffix })
            .Select(p => (p.i, Def: p.Def!, Below: TiersOf(mods, p.Def!).Count(t => t.Level > p.Def!.Level))).ToList();
        if (ranked.Count == 0) { Tell(player, "Orb of Culling: the item has no modifier to remove."); return target; }
        int worst = ranked.Max(r => r.Below);
        var lowest = ranked.Where(r => r.Below == worst).ToList();
        var (at, def, _) = lowest[random.Next(lowest.Count)];
        var list = target.Mods.ToList();
        list.RemoveAt(at);
        Tell(player, $"Orb of Culling: removed {def.Name} ({(worst == 0 ? "every modifier was at its best tier" : $"{worst} tier(s) below its best")}).");
        return target with { Mods = list, RequiredLevel = null };
    }

    Item EnshrinementUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        if (target.Rarity != ItemRarity.Rare) { Tell(player, "Orb of Enshrinement: use it on a rare item."); return target; }
        var mods = Game.ItemsFor(player).Mods;
        int implicits = target.Mods.Count(m => m.Section == ModSection.Implicit);
        if (implicits >= Math.Max(1, c.EnshrinementMostImplicits))
        { Tell(player, $"Orb of Enshrinement: the item already has {implicits} implicit modifiers."); return target; }
        var fractured = target.FracturedIndexes();
        var open = target.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit && !fractured.Contains(p.i)
            && mods.ByHash(p.m.Hash) is { GenerationType: ItemRolls.Prefix or ItemRolls.Suffix }).ToList();
        if (open.Count == 0) { Tell(player, "Orb of Enshrinement: the item has no prefix or suffix to enshrine."); return target; }
        var (mod, at) = open[random.Next(open.Count)];
        var list = target.Mods.ToList();
        list.RemoveAt(at);
        // After the implicits the item has, before everything else.
        int place = list.FindLastIndex(m => m.Section == ModSection.Implicit) + 1;
        list.Insert(place, mod with { Section = ModSection.Implicit });
        Tell(player, $"Orb of Enshrinement: {mods.ByHash(mod.Hash)!.Name} is now an implicit; its prefix or suffix place is free.");
        return target with { Mods = list };
    }

    /// <summary>Every orb this mod made itself, for "/exciting orbs".</summary>
    static IEnumerable<string> OwnOrbIds() => new[] { OrbId, LimitBreakId, KrangleId, DefiledId, MistId, ArmourRecombinator, WeaponRecombinator, JewelleryRecombinator, UnwrittenId, KalandraTearsId }
        .Concat(CraftOrbNames.Select(o => o.Id));

    /// <summary>"/exciting orbs [n] [legacy]": n (100) of every orb of this mod into the inventory, in full stacks; with
    /// "legacy" the old currencies it drops too. What does not fit lies at the player's feet.</summary>
    async Task GiveAllOrbs(Player player, int each, bool legacy)
    {
        var catalog = Game.ItemsFor(player);
        var types = OwnOrbIds().Select(id => catalog.Find(id)).ToList();
        if (legacy) types.AddRange(LegacyCurrencies.DefaultMonsters.Keys.Select(name => catalog.All.FirstOrDefault(t => t.Supported && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))));
        int kinds = 0, missing = 0;
        foreach (var type in types)
        {
            if (type is not { Supported: true }) { missing++; continue; }
            kinds++;
            // At most ten stacks of a kind: one that does not stack (the Reflecting Mist) comes as ten, not as a hundred.
            int stacks = 0;
            for (int left = each; left > 0 && stacks < 10; left -= Math.Max(1, (int)type.MaxStack), stacks++)
                await GiveItem(player, MakeOrbItem(type, (ushort)Math.Min(left, Math.Max(1, (int)type.MaxStack))), type.Name);
        }
        Tell(player, $"Exciting Items: {each} each of {kinds} orbs{(missing > 0 ? $"; {missing} are not in the game data yet (they come with the next start)" : "")}.");
    }

    Item TranspositionUse(Player player, Item target, Random random)
    {
        const string name = "Orb of Transposition";
        if (target.Rarity != ItemRarity.Rare) { Tell(player, $"{name}: use it on a rare item."); return target; }
        var catalog = Game.ItemsFor(player);
        if (catalog.ByHash(target.TypeHash) is not { } type) return target;
        var mods = catalog.Mods;
        var fractured = target.FracturedIndexes();
        var own = target.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit)
            .Select(p => (p.i, Def: mods.ByHash(p.m.Hash))).Where(p => p.Def is not null).Select(p => (At: p.i, Def: p.Def!)).ToList();
        var prefixes = own.Where(p => p.Def.GenerationType == ItemRolls.Prefix && !fractured.Contains(p.At)).ToList();
        var suffixes = own.Where(p => p.Def.GenerationType == ItemRolls.Suffix && !fractured.Contains(p.At)).ToList();
        if (prefixes.Count == 0 || suffixes.Count == 0) { Tell(player, $"{name}: the item needs a prefix and a suffix that are not fractured."); return target; }
        var prefix = prefixes[random.Next(prefixes.Count)];
        var suffix = suffixes[random.Next(suffixes.Count)];
        var pool = Game.RollsFor(player).Pool(type, target).Where(p => p.Weight > 0).Select(p => p.Mod).ToList();
        // The families that stay on the item: a new modifier may not share one.
        var kept = own.Where(p => p.At != prefix.At && p.At != suffix.At).SelectMany(p => p.Def.Families).ToHashSet();
        ModCatalog.Mod? Across(ModCatalog.Mod from, int side, HashSet<int> taken)
        {
            // How far below its best tier the old one is: the new one sits as far below its own best.
            int below = TiersOf(mods, from).Count(t => t.Level > from.Level);
            var groups = pool.Where(m => m.GenerationType == side && !m.Families.Any(taken.Contains))
                .GroupBy(m => string.Join(",", m.Families) + "/" + (m.Stats.Count > 0 ? m.Stats[0].Id : 0)).Select(g => g.OrderByDescending(m => m.Level).ToList()).ToList();
            if (groups.Count == 0) return null;
            var alike = groups.Where(g => g[0].Tags.Overlaps(from.Tags)).ToList();
            var group = (alike.Count > 0 ? alike : groups)[random.Next((alike.Count > 0 ? alike : groups).Count)];
            return group[Math.Min(below, group.Count - 1)];
        }
        if (Across(prefix.Def, ItemRolls.Suffix, kept) is not { } newSuffix) { Tell(player, $"{name}: no suffix this item could take in the prefix's place."); return target; }
        var taken = kept.Concat(newSuffix.Families).ToHashSet();
        if (Across(suffix.Def, ItemRolls.Prefix, taken) is not { } newPrefix) { Tell(player, $"{name}: no prefix this item could take in the suffix's place."); return target; }
        var list = target.Mods.ToList();
        list[prefix.At] = newPrefix.Roll(ModSection.Explicit, random);
        list[suffix.At] = newSuffix.Roll(ModSection.Explicit, random);
        Tell(player, $"{name}: {prefix.Def.Name} crossed over to {newSuffix.Name}, and {suffix.Def.Name} to {newPrefix.Name}.");
        return target with { Mods = list, RequiredLevel = null };
    }

    static readonly string[] CrystalJewels = ["Metadata/Items/Jewels/JewelStr", "Metadata/Items/Jewels/JewelDex", "Metadata/Items/Jewels/JewelInt"];

    Item CrystallizationUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Orb of Crystallization";
        if (target.Rarity != ItemRarity.Rare) { Tell(player, $"{name}: use it on a rare item."); return target; }
        var catalog = Game.ItemsFor(player);
        var mods = catalog.Mods;
        int least = Math.Max(1, c.CrystallizationMinMods);
        var explicits = target.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit).ToList();
        if (explicits.Count < least) { Tell(player, $"{name}: the item needs at least {least} modifiers."); return target; }
        var fractured = target.FracturedIndexes();
        var open = explicits.Where(p => !fractured.Contains(p.i) && mods.ByHash(p.m.Hash) is { GenerationType: ItemRolls.Prefix or ItemRolls.Suffix }).ToList();
        if (open.Count == 0) { Tell(player, $"{name}: the item has no modifier it could take."); return target; }
        var jewels = CrystalJewels.Select(id => catalog.Find(id)).Where(t => t is { Supported: true }).ToList();
        if (jewels.Count == 0) { Tell(player, $"{name}: no jewel to make."); return target; }
        bool destroyed = c.CrystallizationDestroys && explicits.Count - 1 < least;
        var inventory = Game.ItemsOf(player);
        byte row = PlayerInventories.MainInventory;
        uint? id = inventory.Items(row).FirstOrDefault(i => ReferenceEquals(i.Item, target))?.Id;
        if (destroyed && id is null) { Tell(player, $"{name}: the item would be destroyed; put it in your inventory first."); return target; }
        var (mod, at) = open[random.Next(open.Count)];
        var jewel = ItemCatalog.Create(jewels[random.Next(jewels.Count)]!) with
        {
            ItemLevel = target.ItemLevel, Rarity = ItemRarity.Magic, Identified = true, Corrupted = true,
            Mods = [mod with { Section = ModSection.Explicit }],
        };
        var list = target.Mods.ToList();
        list.RemoveAt(at);
        string taken = mods.ByHash(mod.Hash)!.Name;
        _ = Task.Run(async () =>
        {
            await Task.Delay(300);
            try
            {
                if (destroyed && inventory.Remove(row, id!.Value) is not null)
                    await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inventory.NextRevision(row), [id.Value], []),
                        $"excitingitems: crystallization destroyed item {id.Value}");
            }
            catch (Exception e) { _log($"crystallization: the item was not removed: {e.Message}"); }
            await GiveItem(player, jewel, "the crystallized jewel");
        });
        Tell(player, $"{name}: {taken} crystallized into a jewel{(destroyed ? $"; fewer than {least} modifiers remained and the item shattered" : "")}.");
        return target with { Mods = list, RequiredLevel = null };
    }

    Item SculptorUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Sculptor's Chisel of Delirium";
        var catalog = Game.ItemsFor(player);
        if (catalog.ByHash(target.TypeHash) is not { Cluster: { } cluster } type || target.Rarity != ItemRarity.Rare)
        { Tell(player, $"{name}: use it on a rare Cluster Jewel."); return target; }
        var mods = catalog.Mods;
        var list = target.Mods.ToList();
        // The small passives: the count in the jewel's enchantment, up to the base's most plus what this orb adds.
        int enchant = list.FindIndex(m => m.Hash == cluster.Passives.Hash);
        int countAt = Enumerable.Range(0, cluster.Passives.Stats.Count).FirstOrDefault(i => cluster.Passives.Stats[i].Id == ClusterJewels.CountStat, -1);
        int added = 0;
        if (enchant >= 0 && countAt >= 0 && countAt < list[enchant].Values.Count)
        {
            int now = list[enchant].Values[countAt], most = cluster.MaxNodes + Math.Max(0, c.SculptorPassives);
            int next = Math.Min(most, now + Math.Max(0, c.SculptorPassives));
            if (next > now)
            {
                var values = list[enchant].Values.ToList();
                values[countAt] = next; added = next - now;
                list[enchant] = list[enchant] with { Values = values };
            }
        }
        bool Notable(ModCatalog.Mod m) => m.Id.StartsWith("AfflictionNotable", StringComparison.Ordinal);
        var has = list.Where(m => m.Section == ModSection.Explicit).Select(m => mods.ByHash(m.Hash)).Where(m => m is not null).Select(m => m!).ToList();
        int notables = has.Count(Notable);
        int cap = cluster.Size switch { 2 => c.SculptorNotablesLarge, 1 => c.SculptorNotablesMedium, _ => c.SculptorNotablesSmall };
        string? gained = null;
        if (notables < cap)
        {
            var families = has.SelectMany(m => m.Families).ToHashSet();
            var pool = Game.RollsFor(player).Pool(type, target).Where(p => p.Weight > 0 && Notable(p.Mod) && !p.Mod.Families.Any(families.Contains)).ToList();
            if (pool.Count > 0)
            {
                long at = random.NextInt64(pool.Sum(p => (long)p.Weight));
                var picked = pool[^1].Mod;
                foreach (var p in pool) { at -= p.Weight; if (at < 0) { picked = p.Mod; break; } }
                list.Add(picked.Roll(ModSection.Explicit, random));
                gained = picked.Name;
            }
        }
        if (gained is null && added == 0) { Tell(player, $"{name}: that jewel has all the notables and passives this orb gives."); return target; }
        Tell(player, $"{name}: {(gained is null ? "no notable added" : $"added the notable of {gained}")}{(added > 0 ? $", {added} more small passives" : "")}.");
        return target with { Mods = list, RequiredLevel = null };
    }

    static readonly string[] ArmourKinds = ["str_armour", "dex_armour", "int_armour", "str_dex_armour", "str_int_armour", "dex_int_armour", "str_dex_int_armour"];

    Item AshUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Crucible's Ash";
        if (target.Rarity is not (ItemRarity.Normal or ItemRarity.Magic or ItemRarity.Rare)) { Tell(player, $"{name}: use it on a normal, magic or rare item."); return target; }
        if (!c.AshSpecialItems && (target.Influences != ItemInfluence.None || target.Synthesised || target.FracturedCount > 0))
        { Tell(player, $"{name}: not on an influenced, synthesised or fractured item."); return target; }
        var catalog = Game.ItemsFor(player);
        if (catalog.ByHash(target.TypeHash) is not { } type) return target;
        string? kind = ArmourKinds.FirstOrDefault(type.Tags.Contains);
        bool weapon = type.Components.Contains("Weapon");
        if (kind is null && !weapon) { Tell(player, $"{name}: use it on a weapon or a piece of armour."); return target; }
        bool Ordinary(ItemCatalog.BaseType t) => t.Supported && t.DropLevel > 0 && !t.Id.Contains("Royale") && !t.Name.Contains("Playtest")
            && !System.Text.RegularExpressions.Regex.IsMatch(t.Id, @"E\d+$") && !t.Tags.Contains("atlas_base_type") && !t.Tags.Contains("experimental_base")
            && !t.Tags.Contains("not_for_sale");
        var next = catalog.All.Where(t => t.Class == type.Class && t.Hash != type.Hash && t.Width == type.Width && t.Height == type.Height
                && t.DropLevel > type.DropLevel && Ordinary(t) && (kind is null || t.Tags.Contains(kind)) && t.Components.SequenceEqual(type.Components))
            .OrderBy(t => t.DropLevel).ThenBy(t => t.Name).FirstOrDefault();
        if (next is null) { Tell(player, $"{name}: {type.Name} is already the best base of its kind."); return target; }
        // The old base's implicits go, the new base's come; anything else among the implicits (corruptions and the like) stays.
        var old = (type.Implicits ?? []).Select(m => m.Hash).ToHashSet();
        var list = target.Mods.Where(m => !(m.Section == ModSection.Implicit && old.Contains(m.Hash))).ToList();
        list.InsertRange(0, (next.Implicits ?? []).Select(m => m.Roll(ModSection.Implicit, random)));
        Tell(player, $"{name}: {type.Name} became {next.Name}.");
        return target with { TypeHash = next.Hash, VisualIdentity = next.VisualIdentity, Components = next.Components, Mods = list, RequiredLevel = null };
    }

    Item OverclockUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Eldritch Overclock";
        const string Curse = "HellscapeDownsideCursedWith";
        var catalog = Game.ItemsFor(player);
        var type = catalog.ByHash(target.TypeHash);
        var mods = catalog.Mods;
        var list = target.Mods.ToList();
        if (list.Any(m => m.Section == ModSection.Implicit && mods.ByHash(m.Hash) is { } d && d.Id.StartsWith(Curse, StringComparison.Ordinal)))
        { Tell(player, $"{name}: that item is overclocked already."); return target; }
        var eldritch = list.Select((m, i) => (m, i, Def: mods.ByHash(m.Hash)))
            .Where(p => p.m.Section == ModSection.Implicit && p.Def is { GenerationType: ItemRolls.ExarchImplicit or ItemRolls.EaterImplicit }).ToList();
        if (eldritch.Count == 0) { Tell(player, $"{name}: use it on an item with a Searing Exarch or Eater of Worlds implicit."); return target; }
        var fractured = target.FracturedIndexes();
        var explicits = list.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit
            && !fractured.Contains(p.i)
            && p.m.Values.Any(v => v != 0)
            && (mods.ByHash(p.m.Hash) is not { } d || (!IsIndexedMod(d) && d.Stats.Any(s => StatName(s.Id) is not { } sn || !PicksSomething(sn))))).ToList();
        if (c.OverclockFlipPercent > 0 && explicits.Count == 0) { Tell(player, $"{name}: the item needs a modifier to pay with."); return target; }
        var notes = new List<string>();
        foreach (var (mod, at, def) in eldritch)
        {
            // "...EldritchImplicit4" / "...UniquePresence4": the digit is the tier, 6 the game's highest.
            string id = def!.Id.TrimEnd('_');
            if (id.Length < 2 || !char.IsDigit(id[^1])) continue;
            int tier = id[^1] - '0', wanted = tier + Math.Max(0, c.OverclockTiers);
            ModCatalog.Mod best = def;
            int reached = tier;
            for (int t = tier + 1; t <= wanted; t++)
            {
                string want = id[..^1] + t;
                if (mods.All.FirstOrDefault(m => m.GenerationType == def.GenerationType && m.Id.TrimEnd('_') == want) is not { } up) break;
                best = up; reached = t;
            }
            var rolled = reached == tier ? mod : best.Roll(ModSection.Implicit, random);
            int beyond = wanted - reached;
            if (beyond > 0 && c.OverclockBeyondPercent > 0)
            {
                double beyondFactor = 1 + beyond * c.OverclockBeyondPercent / 100.0;
                bool indexed = IsIndexedMod(best);
                rolled = rolled with
                {
                    Values = [.. rolled.Values.Select((v, s) =>
                        IsProtectedStat(indexed ? best : null, s, s < best.Stats.Count ? StatName(best.Stats[s].Id) : null)
                            ? v
                            : SafeScale(v, beyondFactor))],
                };
            }
            list[at] = rolled;
            notes.Add(beyond > 0 ? $"an implicit went to tier {reached} and {beyond * c.OverclockBeyondPercent}% past it" : $"an implicit went to tier {reached}");
        }
        if (c.OverclockFlipPercent > 0)
        {
            var (mod, at) = explicits[random.Next(explicits.Count)];
            var def = mods.ByHash(mod.Hash);
            bool indexed = def is not null && IsIndexedMod(def);
            double flipFactor = -c.OverclockFlipPercent / 100.0;
            list[at] = mod with
            {
                Values = [.. mod.Values.Select((v, s) =>
                    IsProtectedStat(indexed ? def : null, s, def is not null && s < def.Stats.Count ? StatName(def.Stats[s].Id) : null)
                        ? v
                        : SafeScale(v, flipFactor))],
            };
            notes.Add($"{def?.Name ?? "a modifier"} turned against you");
        }
        if (c.OverclockCurse)
        {
            var curses = mods.All.Where(m => m.Id.StartsWith(Curse, StringComparison.Ordinal) && m.Stats.Count > 0).ToList();
            if (curses.Count > 0)
            {
                int place = list.FindLastIndex(m => m.Section == ModSection.Implicit) + 1;
                list.Insert(place, curses[random.Next(curses.Count)].Roll(ModSection.Implicit, random));
                notes.Add("the item is cursed");
            }
        }
        Tell(player, $"{name}: {string.Join("; ", notes)}.");
        return SanitizeItemBounds(catalog, type, target with { Mods = list, RequiredLevel = null }, out _);
    }

    /// <summary>This mod's orbs stack to 20, or to what the QoL mod sets every stack to when it is installed (its
    /// content/stacks.json holds the size). Written into this mod's own packs, so the content patcher applies it on the
    /// next start; only when a size differs, since writing here reloads the mod.</summary>
    void SyncStacks(string folder)
    {
        int size = 20;
        string qol = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? folder, "qol", "content", "stacks.json");
        if (File.Exists(qol) && System.Text.RegularExpressions.Regex.Match(File.ReadAllText(qol), "\"StackSize\":\\s*(\\d+)") is { Success: true } found)
            size = Math.Clamp(int.Parse(found.Groups[1].Value), 1, 65535);
        int changed = 0;
        string content = Path.Combine(folder, "content");
        if (!Directory.Exists(content)) return;
        foreach (string file in Directory.GetFiles(content, "*.json"))
        {
            string text = File.ReadAllText(file);
            string now = System.Text.RegularExpressions.Regex.Replace(text, "(\"StackSize\":\\s*)\\d+", "${1}" + size);
            now = System.Text.RegularExpressions.Regex.Replace(now, "(\"CurrencyTab_StackSize\":\\s*)\\d+", "${1}" + Math.Max(5000, size));
            if (now == text) continue;
            File.WriteAllText(file, now);
            changed++;
        }
        if (changed > 0) _log($"orb stacks: {size} ({(size == 20 ? "the usual" : "the QoL mod's size")}) written to {changed} content pack(s); applied on the next start");
    }
}
