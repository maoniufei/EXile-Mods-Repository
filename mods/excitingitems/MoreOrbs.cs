using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

// The crafting orbs that take two items or reach into the inventory (content/craftorbs.json; settings: craftOrbs).
public sealed partial class ExcitingItemsMod
{
    const string UsurpationId = "Metadata/Items/Currency/LocalExileUsurpationOrb";
    const string MoteId = "Metadata/Items/Currency/LocalExileConvergenceMote";
    const string TinctureId = "Metadata/Items/Currency/LocalExileSeveranceTincture";
    const string TwinSoulId = "Metadata/Items/Currency/LocalExileTwinSoulOrb";
    const string VialId = "Metadata/Items/Currency/LocalExileSymbiosisVial";
    const string VaalResonatorId = "Metadata/Items/Currency/LocalExileVaalResonator";

    /// <summary>The main inventory's place of an item, or null when it is somewhere else.</summary>
    static (byte Row, uint Id)? InMain(Player player, Item item) =>
        Game.ItemsOf(player).Items(PlayerInventories.MainInventory).FirstOrDefault(i => ReferenceEquals(i.Item, item)) is { } found
            ? (PlayerInventories.MainInventory, found.Id) : null;

    /// <summary>Two-item orbs: the first use chooses the item that is given up (null comes back, with the player told);
    /// the second use, on another item, gets that first item back.</summary>
    Chosen? GivenUp(Player player, Item target, string kind, string name, string firstWhat, string thenWhat)
    {
        var inventory = Game.ItemsOf(player);
        if (_chosen.TryGetValue(player, out var first) && first.Kind == kind
            && inventory.Items(first.Row).FirstOrDefault(i => i.Id == first.Id && ReferenceEquals(i.Item, first.Item)) is not null)
        {
            if (!ReferenceEquals(first.Item, target)) return first;
            _chosen.Remove(player);
            Tell(player, $"{name}: choice cleared.");
            return null;
        }
        if (InMain(player, target) is not { } at) { Tell(player, $"{name}: put the item in your inventory first."); return null; }
        _chosen.AddOrUpdate(player, new Chosen { Id = at.Id, Row = at.Row, Item = target, Kind = kind });
        Tell(player, $"{name}: {firstWhat} chosen; it will be destroyed. Now use the orb on {thenWhat} (or on this one again to clear the choice).");
        return null;
    }

    /// <summary>Takes an item out of the inventory now and tells the client a moment later (after the orb's own answer).</summary>
    bool Destroy(Player player, byte row, uint id, string why)
    {
        var inventory = Game.ItemsOf(player);
        if (inventory.Remove(row, id) is null) return false;
        _ = Task.Run(async () =>
        {
            await Task.Delay(250);
            try { await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inventory.NextRevision(row), [id], []), $"excitingitems: {why} took item {id}"); }
            catch (Exception e) { _log($"{why}: the removal was not sent: {e.Message}"); }
        });
        return true;
    }

    /// <summary>Puts another item where one lies in the inventory.</summary>
    void Swap(Player player, byte row, InventoryItem old, Item now, string why)
    {
        var inventory = Game.ItemsOf(player);
        if (inventory.Remove(row, old.Id) is null) return;
        var placed = inventory.Add(row, old.X, old.Y, now);
        _ = Task.Run(async () =>
        {
            await Task.Delay(250);
            try { await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inventory.NextRevision(row), [old.Id], [placed]), $"excitingitems: {why}"); }
            catch (Exception e) { _log($"{why}: the change was not sent: {e.Message}"); }
        });
    }

    static ItemMod Stronger(ModCatalog mods, ItemMod mod, double factor)
    {
        var def = mods.ByHash(mod.Hash);
        bool indexed = def is not null && IsIndexedMod(def);
        return mod with
        {
            Values = [.. mod.Values.Select((v, s) =>
                IsProtectedStat(indexed ? def : null, s, def is not null && s < def.Stats.Count ? StatName(def.Stats[s].Id) : null)
                    ? v
                    : SafeScale(v, factor))],
        };
    }

    Item UsurpationUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Orb of Usurpation";
        if (target.Rarity != ItemRarity.Rare) { Tell(player, $"{name}: use it on a rare item."); return target; }
        if (GivenUp(player, target, UsurpationId, name, "the rare to steal from", "the rare that receives its modifier") is not { } donor) return target;
        var catalog = Game.ItemsFor(player);
        var mods = catalog.Mods;
        if (catalog.ByHash(target.TypeHash)?.Class is not { } cls || catalog.ByHash(donor.Item.TypeHash)?.Class != cls)
        { Tell(player, $"{name}: both items must be of the same class."); return target; }
        var givenFractured = donor.Item.FracturedIndexes();
        var stealable = donor.Item.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit && !givenFractured.Contains(p.i))
            .Select(p => (p.m, Def: mods.ByHash(p.m.Hash))).Where(p => p.Def is { GenerationType: ItemRolls.Prefix or ItemRolls.Suffix }).ToList();
        if (stealable.Count == 0) { Tell(player, $"{name}: the first item has no modifier to steal."); return target; }
        var (stolen, def) = stealable[random.Next(stealable.Count)];
        var fractured = target.FracturedIndexes();
        var own = target.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit)
            .Select(p => (p.i, Def: mods.ByHash(p.m.Hash))).Where(p => p.Def is not null).Select(p => (At: p.i, Def: p.Def!)).ToList();
        var (mostPrefixes, mostSuffixes) = Game.RollsFor(player).RareMaxAffixes(target);
        int side = def!.GenerationType, most = side == ItemRolls.Prefix ? mostPrefixes : mostSuffixes;
        var sameSide = own.Where(p => p.Def.GenerationType == side).ToList();
        // A modifier of the same family gives way first; else a free place; else a random one of that side is replaced.
        var clash = own.Where(p => p.Def.Families.Any(def.Families.Contains) && !fractured.Contains(p.At)).ToList();
        if (own.Any(p => p.Def.Families.Any(def.Families.Contains) && fractured.Contains(p.At)))
        { Tell(player, $"{name}: the stolen modifier ({def.Name}) clashes with a fractured one; nothing happened."); return target; }
        var list = target.Mods.ToList();
        int? replaced = clash.Count > 0 ? clash[0].At : sameSide.Count < most ? null
            : sameSide.Where(p => !fractured.Contains(p.At)).Select(p => (int?)p.At).OrderBy(_ => random.Next()).FirstOrDefault();
        if (replaced is null && sameSide.Count >= most) { Tell(player, $"{name}: no place for {def.Name} on that item."); return target; }
        if (!Destroy(player, donor.Row, donor.Id, "usurpation")) { Tell(player, $"{name}: the first item moved; choose again."); _chosen.Remove(player); return target; }
        _chosen.Remove(player);
        if (replaced is null)
        {
            list.Add(stolen);
            Tell(player, $"{name}: {def.Name} was stolen.");
            return target with { Mods = list, RequiredLevel = null };
        }
        // Replacing: the stolen modifier arrives a tier higher; one at its best tier arrives Elevated instead.
        string was = mods.ByHash(list[replaced.Value].Hash)?.Name ?? "a modifier";
        if (TierNeighbour(mods, def, 1) is { } higher)
        {
            list[replaced.Value] = higher.Roll(ModSection.Explicit, random);
            Tell(player, $"{name}: {def.Name} was stolen, replaced {was} and rose to {higher.Name}.");
        }
        else
        {
            list[replaced.Value] = Stronger(mods, new ItemMod(ModSection.Explicit, def.Hash, [.. def.MaxValues()]), 1 + Math.Max(0, c.UsurpationElevatedPercent) / 100.0);
            Tell(player, $"{name}: {def.Name} was stolen, replaced {was} and became Elevated ({c.UsurpationElevatedPercent}% past its best).");
        }
        return SanitizeItemBounds(catalog, catalog.ByHash(target.TypeHash), target with { Mods = list, RequiredLevel = null }, out _);
    }

    HashSet<uint>? _ordinaryStats;

    Item MoteUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Mote of Convergence";
        var catalog = Game.ItemsFor(player);
        var mods = catalog.Mods;
        bool chosen = _chosen.TryGetValue(player, out var had) && had.Kind == MoteId;
        if (!chosen && target.Rarity != ItemRarity.Unique) { Tell(player, $"{name}: use it on a unique first (it is destroyed), then on a rare of the same class."); return target; }
        if (chosen && target.Rarity != ItemRarity.Rare && !ReferenceEquals(had!.Item, target)) { Tell(player, $"{name}: the second item must be a rare."); return target; }
        if (GivenUp(player, target, MoteId, name, "the unique to absorb", "a rare of the same class") is not { } donor) return target;
        if (catalog.ByHash(target.TypeHash)?.Class is not { } cls || catalog.ByHash(donor.Item.TypeHash)?.Class != cls)
        { Tell(player, $"{name}: both items must be of the same class."); return target; }
        var (mostPrefixes, mostSuffixes) = Game.RollsFor(player).RareMaxAffixes(target);
        int explicits = target.Mods.Count(m => m.Section == ModSection.Explicit);
        if (explicits >= mostPrefixes + mostSuffixes) { Tell(player, $"{name}: the rare needs an open prefix or suffix."); return target; }
        // "Not build-defining": a modifier whose first stat ordinary prefixes and suffixes roll too (life, resistances,
        // damage, speed and the like); unique-only stats stay with the unique. Settings can open it to every modifier.
        _ordinaryStats ??= [.. mods.All.Where(m => m.GenerationType is ItemRolls.Prefix or ItemRolls.Suffix && m.Domain == 1 && m.Stats.Count > 0 && MostWeight(m) > 0)
            .Select(m => m.Stats[0].Id)];
        var block = (c.MoteBlocked ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var families = target.Mods.Select(m => mods.ByHash(m.Hash)).Where(m => m is not null).SelectMany(m => m!.Families).ToHashSet();
        var open = donor.Item.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => (m, Def: mods.ByHash(m.Hash)))
            .Where(p => p.Def is { Stats.Count: > 0 } d && !block.Contains(d.Id) && !d.Families.Any(families.Contains)
                && (c.MoteAnyModifier || d.Stats.All(s => _ordinaryStats.Contains(s.Id)))).ToList();
        if (open.Count == 0) { Tell(player, $"{name}: that unique has no modifier the Mote can carry over; nothing was destroyed."); _chosen.Remove(player); return target; }
        if (!Destroy(player, donor.Row, donor.Id, "convergence")) { Tell(player, $"{name}: the unique moved; choose again."); _chosen.Remove(player); return target; }
        _chosen.Remove(player);
        var (mod, def) = open[random.Next(open.Count)];
        var list = target.Mods.ToList();
        // Fractured modifiers are the first of the explicit ones.
        int firstExplicit = list.FindIndex(m => m.Section == ModSection.Explicit);
        list.Insert(firstExplicit < 0 ? list.Count : firstExplicit + target.FracturedCount, mod with { Section = ModSection.Explicit });
        Tell(player, $"{name}: the unique's modifier ({def!.Id}) is now fractured onto the rare.");
        return target with { Mods = list, FracturedCount = (byte)(target.FracturedCount + 1), RequiredLevel = null };
    }

    Item TinctureUse(Player player, Item target, Random random)
    {
        const string name = "Tincture of Severance";
        var catalog = Game.ItemsFor(player);
        var rolls = Game.RollsFor(player);
        var mods = catalog.Mods;
        var influences = Enum.GetValues<ItemInfluence>().Where(i => i != ItemInfluence.None && target.Influences.HasFlag(i)).ToList();
        if (target.Rarity != ItemRarity.Rare || influences.Count < 2 || catalog.ByHash(target.TypeHash) is not { } type)
        { Tell(player, $"{name}: use it on a rare item with two influences."); return target; }
        var inventory = Game.ItemsOf(player);
        byte row = PlayerInventories.MainInventory;
        var blank = inventory.Items(row).FirstOrDefault(i => !ReferenceEquals(i.Item, target) && i.Item.Rarity == ItemRarity.Normal
            && i.Item.Influences == ItemInfluence.None && !i.Item.Corrupted && !i.Item.Mirrored && i.Item.FracturedCount == 0 && !i.Item.Synthesised
            && catalog.ByHash(i.Item.TypeHash) is { } t && t.Class == type.Class && t.Supported);
        if (blank is null) { Tell(player, $"{name}: have a normal, uninfluenced {type.Class} in your inventory to receive one influence."); return target; }
        var fractured = target.FracturedIndexes();
        // An influence's modifiers: those the base cannot roll by itself but can with that influence.
        List<int> Of(ItemInfluence influence)
        {
            var tags = rolls.TagsWith(type, influence);
            return [.. target.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit && !fractured.Contains(p.i)
                && mods.ByHash(p.m.Hash) is { } d && d.WeightFor(type.Tags) <= 0 && d.WeightFor(tags) > 0).Select(p => p.i)];
        }
        var withMods = influences.Where(i => Of(i).Count > 0).ToList();
        var leaving = (withMods.Count > 0 ? withMods : influences)[random.Next((withMods.Count > 0 ? withMods : influences).Count)];
        var moving = Of(leaving);
        var moved = moving.Select(i => target.Mods[i]).ToList();
        // The blank becomes a rare (for its name), holding only the severed modifiers.
        var made = rolls.Roll(blank.Item, ItemRarity.Rare, random);
        made = made with { Influences = leaving, Identified = true, RequiredLevel = null, Mods = [.. made.Mods.Where(m => m.Section != ModSection.Explicit), .. moved] };
        Swap(player, row, blank, made, $"severance: {leaving} to item {blank.Id}");
        Tell(player, $"{name}: the {leaving} influence and {moved.Count} modifier(s) moved to the blank {catalog.ByHash(blank.Item.TypeHash)?.Name}.");
        return target with { Influences = target.Influences & ~leaving, Mods = [.. target.Mods.Where((_, i) => !moving.Contains(i))], RequiredLevel = null };
    }

    Item TwinSoulUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Orb of the Twin-Soul";
        if (target.Rarity != ItemRarity.Rare || target.Corrupted || target.Mirrored) { Tell(player, $"{name}: use it on a rare item that is not corrupted or mirrored."); return target; }
        var fractured = target.FracturedIndexes();
        var split = target.Mods.Select((m, i) => (m, i)).Where(p => p.m.Section == ModSection.Explicit && !fractured.Contains(p.i)).Select(p => p.i)
            .OrderBy(_ => random.Next()).ToList();
        if (split.Count < 2) { Tell(player, $"{name}: the item needs at least two modifiers to split."); return target; }
        var mine = split.Take((split.Count + 1) / 2).ToHashSet();
        var theirs = split.Skip((split.Count + 1) / 2).ToHashSet();
        var catalog = Game.ItemsFor(player);
        var type = catalog.ByHash(target.TypeHash);
        double factor = Math.Max(0, c.TwinSoulPercent) / 100.0;
        List<ItemMod> Half(HashSet<int> keep, HashSet<int> drop) =>
            [.. target.Mods.Select((m, i) => (m, i)).Where(p => !drop.Contains(p.i)).Select(p => keep.Contains(p.i) ? Stronger(catalog.Mods, p.m, factor) : p.m)];
        var twin = SanitizeItemBounds(catalog, type, target with { Mods = Half(theirs, mine), Corrupted = true, Mirrored = true, RequiredLevel = null }, out _);
        _ = Task.Run(async () => { await Task.Delay(300); await GiveItem(player, twin, "the twin"); });
        Tell(player, $"{name}: the item split in two; each half holds {mine.Count} and {theirs.Count} modifiers at {c.TwinSoulPercent}%, and both are corrupted.");
        return SanitizeItemBounds(catalog, type, target with { Mods = Half(mine, theirs), Corrupted = true, RequiredLevel = null }, out _);
    }

    readonly ConditionalWeakTable<Player, StrongBox<int>> _vialSocket = new();

    /// <summary>"/exciting vial n": the socket (1 to 6) the next Vial of Symbiosis seals; 0 clears it.</summary>
    void VialSocket(Player player, int socket)
    {
        _vialSocket.AddOrUpdate(player, new StrongBox<int>(socket));
        Tell(player, socket > 0 ? $"Vial of Symbiosis: the next one seals socket {socket}." : "Vial of Symbiosis: the next one seals the last empty socket.");
    }

    Item VialUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Vial of Symbiosis";
        var catalog = Game.ItemsFor(player);
        var mods = catalog.Mods;
        if (target.Sockets.Count == 0) { Tell(player, $"{name}: use it on an item with sockets."); return target; }
        int wanted = _vialSocket.TryGetValue(player, out var box) ? box.Value : 0;
        int at = wanted > 0 ? wanted - 1 : Enumerable.Range(0, target.Sockets.Count).LastOrDefault(i => target.Sockets[i].Gem is null && target.Sockets[i].Colour <= SocketColour.White, -1);
        if (at < 0 || at >= target.Sockets.Count) { Tell(player, $"{name}: no such socket, or no empty one."); return target; }
        var socket = target.Sockets[at];
        if (socket.Gem is not null) { Tell(player, $"{name}: take the gem out of socket {at + 1} first."); return target; }
        (uint Stat, int Value, string Text)[] choices = socket.Colour switch
        {
            SocketColour.Red => [(Stat.MaximumLifePlusPct, 4, "4% increased maximum Life"), (Stat.PhysicalDamageReductionRatingPlusPct, 15, "15% increased Armour")],
            SocketColour.Green => [(Stat.BaseSpellSuppressionChancePct, 4, "+4% chance to Suppress Spell Damage"), (Stat.BaseMovementVelocityPlusPct, 3, "3% increased Movement Speed")],
            SocketColour.Blue => [(Stat.MaximumEnergyShieldPlusPct, 4, "4% increased maximum Energy Shield"), (Stat.ManaRegenerationRatePlusPct, 10, "10% increased Mana Regeneration Rate")],
            SocketColour.White => [(Stat.BaseResistAllElementsPct, 5, "+5% to all Elemental Resistances")],
            _ => [],
        };
        if (choices.Length == 0) { Tell(player, $"{name}: that kind of socket cannot be sealed."); return target; }
        var (stat, value, text) = choices[random.Next(choices.Length)];
        value = SafeScale(value, Math.Max(0, c.VialPercent) / 100.0);
        var def = mods.All.Where(m => m.Stats.Count == 1 && m.Stats[0].Id == stat).OrderBy(m => m.Domain == 1 ? 0 : 1).ThenBy(m => m.Row).FirstOrDefault();
        if (def is null) { Tell(player, $"{name}: the game data has no modifier for that bonus."); return target; }
        var list = target.Mods.ToList();
        int had = list.FindIndex(m => m.Section == ModSection.Implicit && m.Hash == def.Hash);
        if (had >= 0) list[had] = list[had] with { Values = [(int)Math.Clamp((long)list[had].Values[0] + value, -MaxStatMagnitude, MaxStatMagnitude)] };
        else list.Insert(list.FindLastIndex(m => m.Section == ModSection.Implicit) + 1, new ItemMod(ModSection.Implicit, def.Hash, [value]));
        // Sealed: the socket is gone for good; its link group shrinks by one.
        var sockets = target.Sockets.ToList();
        sockets.RemoveAt(at);
        var links = (target.Links ?? Enumerable.Repeat((byte)1, target.Sockets.Count).ToList()).ToList();
        for (int g = 0, seen = 0; g < links.Count; seen += links[g], g++)
            if (at < seen + links[g]) { if (--links[g] == 0) links.RemoveAt(g); break; }
        _vialSocket.Remove(player);
        // The seal is kept on the item (its note): no more sockets than it has now, whatever is used on it later.
        int sealedBefore = SealedOf(target)?.Sealed ?? 0;
        string seal = $"Sealed sockets: {sealedBefore + 1} (at most {sockets.Count} sockets)";
        string note = SealNote.IsMatch(target.Note ?? "") ? SealNote.Replace(target.Note!, seal) : string.IsNullOrEmpty(target.Note) ? seal : target.Note + "\n" + seal;
        target = target with { Note = note };
        Tell(player, $"{name}: sealed the {socket.Colour.ToString().ToLowerInvariant()} socket {at + 1}; the item gained {(c.VialPercent == 100 ? text : $"{value} of: {text}")}.");
        return SanitizeItemBounds(catalog, catalog.ByHash(target.TypeHash), target with { Mods = list, Sockets = sockets, Links = links }, out _);
    }

    static readonly System.Text.RegularExpressions.Regex SealNote = new(@"Sealed sockets: (\d+) \(at most (\d+) sockets\)");

    /// <summary>A Vial of Symbiosis's seal on an item: how many sockets it closed and the most the item may have.</summary>
    static (int Sealed, int Most)? SealedOf(Item item) =>
        item.Note is { Length: > 0 } note && SealNote.Match(note) is { Success: true } m ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;

    /// <summary>Socket currencies are refused on a sealed item (GameEvents.CurrencyRefusal).</summary>
    string? SealRefusal(Player player, Item target, uint currency)
    {
        if (SealedOf(target) is null || Game.ItemsFor(player).ByHash(currency) is not { } type) return null;
        if (type.Id != "Metadata/Items/Currency/CurrencyRerollSocketNumbers" && !type.Name.Contains("Jeweller", StringComparison.Ordinal)) return null;
        Tell(player, $"{type.Name}: that item has a sealed socket; its socket count cannot change.");
        return "a Vial of Symbiosis sealed a socket";
    }

    /// <summary>Whatever else gave a sealed item more sockets (the crafting bench, beasts, Harvest): the extra ones,
    /// empty ones from the end, close again when the item next moves (GameEvents.InventoryChanged).</summary>
    Task SealKeep(Player player, byte row)
    {
        FoilKeep(player, [row]);
        try
        {
            var inventory = Game.ItemsOf(player);
            foreach (var held in inventory.Items(row).ToList())
            {
                if (SealedOf(held.Item) is not { } seal || held.Item.Sockets.Count <= seal.Most) continue;
                var sockets = held.Item.Sockets.ToList();
                var links = (held.Item.Links ?? Enumerable.Repeat((byte)1, sockets.Count).ToList()).ToList();
                for (int i = sockets.Count - 1; i >= 0 && sockets.Count > seal.Most; i--)
                {
                    if (sockets[i].Gem is not null) continue;
                    sockets.RemoveAt(i);
                    for (int g = 0, seen = 0; g < links.Count; seen += links[g], g++)
                        if (i < seen + links[g]) { if (--links[g] == 0) links.RemoveAt(g); break; }
                }
                if (sockets.Count == held.Item.Sockets.Count) continue;
                Swap(player, row, held, held.Item with { Sockets = sockets, Links = links }, "sealed sockets closed again");
                Tell(player, "Vial of Symbiosis: the sealed socket closed again.");
            }
        }
        catch (Exception e) { _log($"sealed sockets not checked: {e.Message}"); }
        return Task.CompletedTask;
    }

    /// <summary>What a fossil does to the weight of modifiers by tag (DelveCraftingModifiers): tag -> percent (0 blocks).</summary>
    static Dictionary<string, int> FossilWeights(ItemCatalog.BaseType fossil)
    {
        var result = new Dictionary<string, int>();
        if (GameServer.Core.ClientTables.TableOrNull("DelveCraftingModifiers") is not { } table || GameServer.Core.ClientTables.TableOrNull("Tags") is not { } tags) return result;
        foreach (var row in table)
        {
            if (row.LongOrNull("BaseItemTypesKey") != fossil.Row) continue;
            void Read(string keys, string values)
            {
                int[] k = row.Ints(keys), v = row.Ints(values);
                for (int i = 0; i < k.Length && i < v.Length; i++)
                    if (k[i] >= 0 && k[i] < tags.Count && tags[k[i]].Text("Id") is { } tag) result[tag] = v[i];
            }
            Read("Weight_TagsKeys", "Weight_Values");
            Read("NegativeWeight_TagsKeys", "NegativeWeight_Values");
        }
        return result;
    }

    Item VaalResonatorUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Vaal Resonator";
        var catalog = Game.ItemsFor(player);
        var rolls = Game.RollsFor(player);
        if (target.Rarity != ItemRarity.Rare || !target.Corrupted || target.Mirrored || catalog.ByHash(target.TypeHash) is not { } type)
        { Tell(player, $"{name}: use it on a corrupted rare item."); return target; }
        if (InMain(player, target) is not { } where) { Tell(player, $"{name}: the item may be destroyed; put it in your inventory first."); return target; }
        var inventory = Game.ItemsOf(player);
        byte row = PlayerInventories.MainInventory;
        // Its two fossils: one each of the first two kinds of Fossil in the inventory.
        var fossils = inventory.Items(row).Select(i => (Item: i, Type: catalog.ByHash(i.Item.TypeHash)))
            .Where(p => p.Type is { } t && t.Id.StartsWith("Metadata/Items/Currency/CurrencyDelveCrafting", StringComparison.Ordinal) && t.Name.EndsWith("Fossil", StringComparison.Ordinal))
            .DistinctBy(p => p.Type!.Hash).Take(2).ToList();
        if (fossils.Count < Math.Clamp(c.VaalResonatorFossils, 0, 2))
        { Tell(player, $"{name}: it takes {c.VaalResonatorFossils} different Fossil(s) from your inventory; you have {fossils.Count}."); return target; }
        fossils = [.. fossils.Take(Math.Clamp(c.VaalResonatorFossils, 0, 2))];
        var weights = new Dictionary<string, int>();
        foreach (var (item, fossilType) in fossils)
        {
            foreach (var (tag, percent) in FossilWeights(fossilType!))
                weights[tag] = weights.TryGetValue(tag, out int old) ? (int)((long)old * percent / 100) : percent;
            if (item.Item.StackSize > 1) Swap(player, row, item, item.Item with { StackSize = (ushort)(item.Item.StackSize - 1) }, "vaal resonator: a fossil spent");
            else Destroy(player, row, item.Id, "vaal resonator fossil");
        }
        string used = fossils.Count == 0 ? "no fossils" : string.Join(" and ", fossils.Select(f => f.Type!.Name));
        if (random.Next(100) < Math.Clamp(c.VaalResonatorDestroy, 0, 100))
        {
            Destroy(player, where.Row, where.Id, "vaal resonator");
            Tell(player, $"{name} ({used}): the item was destroyed.");
            return target with { Quality = target.Quality };
        }
        // The fossils' reroll: 4 to 6 new modifiers, the pool's weights changed by the fossils' tags; fractured ones stay.
        var mods = catalog.Mods;
        var fractured = target.FracturedIndexes();
        var kept = target.Mods.Where((m, i) => m.Section != ModSection.Explicit || fractured.Contains(i)).ToList();
        var keptDefs = kept.Where(m => m.Section == ModSection.Explicit).Select(m => mods.ByHash(m.Hash)).Where(m => m is not null).Select(m => m!).ToList();
        var (mostPrefixes, mostSuffixes) = rolls.RareMaxAffixes(target);
        int prefixes = keptDefs.Count(m => m.GenerationType == ItemRolls.Prefix), suffixes = keptDefs.Count(m => m.GenerationType == ItemRolls.Suffix);
        var families = keptDefs.SelectMany(m => m.Families).ToHashSet();
        long Weighted(ModCatalog.Mod m, int weight)
        {
            long w = weight;
            foreach (var (tag, percent) in weights) if (m.Tags.Contains(tag)) w = w * percent / 100;
            return w;
        }
        var pool = rolls.Pool(type, target).Select(p => (p.Mod, Weight: Weighted(p.Mod, p.Weight))).Where(p => p.Weight > 0).ToList();
        int want = 4 + random.Next(3), added = 0;
        var fresh = new List<ItemMod>();
        while (added < want)
        {
            var open = pool.Where(p => !p.Mod.Families.Any(families.Contains)
                && (p.Mod.GenerationType == ItemRolls.Prefix ? prefixes < mostPrefixes : p.Mod.GenerationType == ItemRolls.Suffix && suffixes < mostSuffixes)).ToList();
            if (open.Count == 0) break;
            long at = random.NextInt64(open.Sum(p => p.Weight));
            var picked = open[^1].Mod;
            foreach (var p in open) { at -= p.Weight; if (at < 0) { picked = p.Mod; break; } }
            fresh.Add(picked.Roll(ModSection.Explicit, random));
            foreach (int f in picked.Families) families.Add(f);
            if (picked.GenerationType == ItemRolls.Prefix) prefixes++; else suffixes++;
            added++;
        }
        // A new Vaal implicit in place of the ones it had.
        var list = kept.Where(m => !(m.Section == ModSection.Implicit && mods.ByHash(m.Hash) is { GenerationType: ItemRolls.CorruptedImplicit })).ToList();
        var vaal = mods.All.Where(m => m.GenerationType == ItemRolls.CorruptedImplicit && m.Domain == type.ModDomain && m.Level <= target.ItemLevel)
            .Select(m => (m, Weight: m.WeightFor(type.Tags))).Where(p => p.Weight > 0).ToList();
        string gained = "no Vaal implicit fits this base";
        if (vaal.Count > 0)
        {
            long at = random.NextInt64(vaal.Sum(p => (long)p.Weight));
            var picked = vaal[^1].m;
            foreach (var p in vaal) { at -= p.Weight; if (at < 0) { picked = p.m; break; } }
            list.Insert(list.FindLastIndex(m => m.Section == ModSection.Implicit) + 1, picked.Roll(ModSection.Implicit, random));
            gained = "a new Vaal implicit";
        }
        list.AddRange(fresh);
        Tell(player, $"{name} ({used}): {added} new modifiers and {gained}.");
        return target with { Mods = list, RequiredLevel = null };
    }

    /// <summary>The orbs some bosses drop outright (settings: the lists of boss names and 1 in N of them).</summary>
    void BossOrbDrops(DropRoll d, CraftOrbChoices c)
    {
        if (d.Monster.Rarity != MonsterRarity.Unique) return;
        bool Named(string[]? names, string[] usual) => (names is { Length: > 0 } ? names : usual).Any(n => d.Monster.Name.Contains(n, StringComparison.OrdinalIgnoreCase));
        void Roll(string id, int chance, string name)
        {
            if (chance <= 0 || Random.Shared.Next(chance) != 0 || Game.ItemsFor(d.Player).Find(id) is not { Supported: true }) return;
            d.Stacks.Add((id, 1));
            if (_choices.Announce) Tell(d.Player, $"* {d.Monster.Name} dropped a {name}.");
        }
        if (Named(c.EndgameBosses, DefaultEndgameBosses))
        {
            Roll(UsurpationId, c.UsurpationBoss, "Orb of Usurpation");
            Roll(TwinSoulId, c.TwinSoulBoss, "Orb of the Twin-Soul");
        }
        if (Named(c.EldritchBosses, DefaultEldritchBosses)) Roll(OverclockId, c.OverclockBoss, "Eldritch Overclock");
    }

    static readonly string[] DefaultEndgameBosses = ["The Shaper", "The Elder", "Sirus", "The Maven", "The Searing Exarch", "The Eater of Worlds",
        "The Black Star", "The Infinite Hunger", "Atziri, Queen of the Vaal", "Venarius", "Catarina"];
    static readonly string[] DefaultEldritchBosses = ["The Searing Exarch", "The Eater of Worlds", "The Black Star", "The Infinite Hunger"];
}
