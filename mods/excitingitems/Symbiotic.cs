using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

// Symbiotic pairs: a boss or a strongbox sometimes drops two linked rares (four of each one's modifiers fractured).
// Each one's note names the pair and its Resonance, a set effect of a strong unique's worth that is only there while
// both are worn: the server then carries the effect's modifiers on the first of the two (as enchantments), and takes
// them off again when either comes off.
public sealed partial class ExcitingItemsMod
{
    sealed record SymbioticChoices(bool Enabled = true, int BossChance = 150, int StrongboxChance = 150, int Fractured = 3,
        int Modifiers = 6, string[]? Classes = null, string[]? Resonances = null, bool Announce = true);

    // A Resonance: its name, then the stats (Stats.dat Ids) and values it gives.
    static readonly string[] DefaultResonances =
    [
        "Vitality: base_maximum_life 300",
        "Aegis: base_maximum_energy_shield 200",
        "Tailwind: should_have_tailwind_from_stat 1",
        "Strider: base_movement_velocity_+% 30",
        "Unbroken: base_cannot_be_frozen 1, base_cannot_be_stunned 1, cannot_be_inflicted_by_corrupted_blood 1",
        "Tide: num_magic_utility_flasks_always_apply_rightmost 1, magic_utility_flask_effect_+% 40",
        "Ascendance: all_skill_gem_level_+ 2",
        "Bulwark: additional_maximum_all_resistances_% 4, base_resist_all_elements_% 30",
        "Tempo: attack_and_cast_speed_+% 25",
        "Precision: base_critical_strike_multiplier_+ 60",
        "Conflux: max_frenzy_charges 1, max_power_charges 1, max_endurance_charges 1",
        "Ruin: damage_+% 60",
        "Stonehide: base_additional_physical_damage_reduction_% 12",
    ];
    static readonly string[] DefaultSymbioticClasses = ["Ring", "Amulet", "Belt", "Helmet", "Gloves", "Boots", "Body Armour"];

    static readonly System.Text.RegularExpressions.Regex PairNote = new(@"Symbiotic pair #([0-9A-F]{6})-([AB])[^\n]*\nResonance \(([^)]+)\)[^\n]*");

    static (string Pair, char Half, string Resonance)? PairOf(Item item) =>
        ItemNotes.State(item) is { Length: > 0 } n && PairNote.Match(n) is { Success: true } m ? (m.Groups[1].Value, m.Groups[2].Value[0], m.Groups[3].Value) : null;

    Dictionary<string, uint>? _statIds;
    readonly ConditionalWeakTable<ModCatalog, Dictionary<string, (List<(ModCatalog.Mod Mod, int Value)> Mods, List<(uint Stat, int Value)> Stats, string Text)>> _resonanceCache = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<string>> _knownDirectResonances = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The Resonances by name: the modifiers that carry each (one single-stat Mods.dat row per stat, with the
    /// Resonance's own value), any direct stats that have no single-stat Mods.dat row (such as Tailwind), and its text for the note.</summary>
    Dictionary<string, (List<(ModCatalog.Mod Mod, int Value)> Mods, List<(uint Stat, int Value)> Stats, string Text)> Resonances(ModCatalog mods) =>
        _resonanceCache.GetValue(mods, catalog =>
        {
            _statIds ??= GameServer.Core.ClientTables.TableOrNull("Stats") is { } table
                ? table.Select((r, i) => (Id: r.Text("Id") ?? "", i)).Where(p => p.Id.Length > 0).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => (uint)(g.First().i + 1)) : [];
            var result = new Dictionary<string, (List<(ModCatalog.Mod, int)>, List<(uint, int)>, string)>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in (_choices.Symbiotic ?? new()).Resonances is { Length: > 0 } own ? own : DefaultResonances)
            {
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var carried = new List<(ModCatalog.Mod, int)>();
                var direct = new List<(uint, int)>();
                foreach (string part in line[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    string[] bits = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (bits.Length != 2 || !int.TryParse(bits[1], out int value) || !_statIds.TryGetValue(bits[0], out uint stat)) continue;
                    if (catalog.All.Where(m => m.Stats.Count == 1 && m.Stats[0].Id == stat).OrderBy(m => m.Domain == 1 ? 0 : 1).ThenBy(m => m.Row).FirstOrDefault() is { } def)
                        carried.Add((def, value));
                    else
                        direct.Add((stat, value));
                }
                if (carried.Count > 0 || direct.Count > 0) result[line[..colon].Trim()] = (carried, direct, line[(colon + 1)..].Trim());
            }
            return result;
        });

    static readonly Dictionary<string, string> ResonanceWords = new()
    {
        ["base_maximum_life"] = "+{0} to maximum Life", ["base_maximum_energy_shield"] = "+{0} to maximum Energy Shield",
        ["should_have_tailwind_from_stat"] = "You have Tailwind (8% increased Action Speed)",
        ["base_movement_velocity_+%"] = "{0}% increased Movement Speed", ["base_cannot_be_frozen"] = "Cannot be Frozen",
        ["base_cannot_be_stunned"] = "Cannot be Stunned", ["cannot_be_inflicted_by_corrupted_blood"] = "Corrupted Blood cannot be inflicted on you",
        ["num_magic_utility_flasks_always_apply_rightmost"] = "Your {0} rightmost Magic Utility Flask(s) always apply",
        ["magic_utility_flask_effect_+%"] = "Magic Utility Flasks have {0}% increased effect", ["all_skill_gem_level_+"] = "+{0} to Level of all Skill Gems",
        ["additional_maximum_all_resistances_%"] = "+{0}% to all maximum Resistances", ["base_resist_all_elements_%"] = "+{0}% to all Elemental Resistances",
        ["attack_and_cast_speed_+%"] = "{0}% increased Attack and Cast Speed", ["base_critical_strike_multiplier_+"] = "+{0}% to Critical Strike Multiplier",
        ["max_frenzy_charges"] = "+{0} to Maximum Frenzy Charges", ["max_power_charges"] = "+{0} to Maximum Power Charges",
        ["max_endurance_charges"] = "+{0} to Maximum Endurance Charges", ["damage_+%"] = "{0}% increased Damage",
        ["base_additional_physical_damage_reduction_%"] = "{0}% additional Physical Damage Reduction",
    };

    static string ResonanceText(string stats) => string.Join("; ", stats.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(b => b.Length == 2)
        .Select(b => ResonanceWords.TryGetValue(b[0], out string? words) ? string.Format(words, b[1]) : $"{b[0]} {b[1]}"));

    static readonly Dictionary<string, string> ResonanceNamesZh = new()
    {
        ["Vitality"] = "活力", ["Aegis"] = "神盾", ["Tailwind"] = "尾流", ["Strider"] = "疾行者",
        ["Unbroken"] = "不破", ["Tide"] = "潮汐", ["Ascendance"] = "登神", ["Bulwark"] = "壁垒",
        ["Tempo"] = "节奏", ["Precision"] = "精准", ["Conflux"] = "汇流", ["Ruin"] = "毁灭", ["Stonehide"] = "石皮",
    };
    static readonly Dictionary<string, string> ResonanceWordsZh = new()
    {
        ["base_maximum_life"] = "最大生命 +{0}", ["base_maximum_energy_shield"] = "最大能量护盾 +{0}",
        ["should_have_tailwind_from_stat"] = "你拥有尾流（行动速度提高 8%）",
        ["base_movement_velocity_+%"] = "移动速度提高 {0}%", ["base_cannot_be_frozen"] = "免疫冰冻",
        ["base_cannot_be_stunned"] = "免疫晕眩", ["cannot_be_inflicted_by_corrupted_blood"] = "不会受到腐化之血影响",
        ["num_magic_utility_flasks_always_apply_rightmost"] = "你的 {0} 个最右侧魔法功能药剂总是生效",
        ["magic_utility_flask_effect_+%"] = "魔法功能药剂的效果提高 {0}%", ["all_skill_gem_level_+"] = "所有技能石等级 +{0}",
        ["additional_maximum_all_resistances_%"] = "所有最大抗性 +{0}%", ["base_resist_all_elements_%"] = "所有元素抗性 +{0}%",
        ["attack_and_cast_speed_+%"] = "攻击与施法速度提高 {0}%", ["base_critical_strike_multiplier_+"] = "暴击伤害加成 +{0}%",
        ["max_frenzy_charges"] = "最大狂怒球 +{0}", ["max_power_charges"] = "最大暴击球 +{0}", ["max_endurance_charges"] = "最大耐力球 +{0}",
        ["damage_+%"] = "伤害提高 {0}%", ["base_additional_physical_damage_reduction_%"] = "额外物理伤害减免 {0}%",
    };
    static string ResonanceNameZh(string name) => ResonanceNamesZh.GetValueOrDefault(name, name);
    static string ResonanceTextZh(string stats) => string.Join("；", stats.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(b => b.Length == 2)
        .Select(b => ResonanceWordsZh.TryGetValue(b[0], out string? words) ? string.Format(words, b[1]) : "特殊属性加成"));

    /// <summary>Two linked rares for this level, or none when the data has no bases or no Resonance.</summary>
    List<ItemDrops.Drop> MakePair(Player player, int level, Random random)
    {
        var c = _choices.Symbiotic ?? new();
        var catalog = Game.ItemsFor(player);
        var rolls = Game.RollsFor(player);
        var resonances = Resonances(catalog.Mods);
        if (resonances.Count == 0) return [];
        var classes = (c.Classes is { Length: > 0 } own ? own : DefaultSymbioticClasses).OrderBy(_ => random.Next()).ToList();
        var made = new List<(Item Item, ItemCatalog.BaseType Type)>();
        foreach (string cls in classes)
        {
            if (made.Count == 2) break;
            var bases = catalog.All.Where(t => t.Class == cls && t.Supported && t.DropLevel > 0 && t.DropLevel <= Math.Max(1, level) && !t.Id.Contains("Royale")
                && !t.Name.Contains("Playtest") && !System.Text.RegularExpressions.Regex.IsMatch(t.Id, @"E\d+$") && !t.Tags.Contains("not_for_sale"))
                .OrderByDescending(t => t.DropLevel).Take(8).ToList();
            if (bases.Count == 0) continue;
            var type = bases[random.Next(bases.Count)];
            var (sockets, links) = catalog.DropSockets(type, level, random);
            var item = ItemCatalog.Create(type, sockets, links, random: random) with { ItemLevel = (byte)Math.Clamp(level, 1, 100) };
            item = rolls.Roll(item, ItemRarity.Rare, random, (Math.Clamp(c.Modifiers, 1, 6), 3)) with { Identified = true };
            int explicits = item.Mods.Count(m => m.Section == ModSection.Explicit);
            made.Add((item with { FracturedCount = (byte)Math.Min(explicits, Math.Max(0, c.Fractured)) }, type));
        }
        if (made.Count < 2) return [];
        string pair = random.Next(0x1000000).ToString("X6");
        var (name, (_, _, stats)) = resonances.ElementAt(random.Next(resonances.Count));
        string Note(char half, string partner) =>
            $"Symbiotic pair #{pair}-{half}: linked to the {partner} of the same pair\nResonance ({name}) while both are worn: {ResonanceText(stats)}";
        string ZhNote(char half, string partner) =>
            $"共生装备对 #{pair}-{half}：与同一对的 {partner} 相连\n同时装备时获得共鸣（{ResonanceNameZh(name)}）：{ResonanceTextZh(stats)}";
        return
        [
            new(Marked(catalog, ItemNotes.With(made[0].Item, Note('A', made[1].Type.Name), ZhNote('A', made[1].Type.Name))), made[0].Type),
            new(Marked(catalog, ItemNotes.With(made[1].Item, Note('B', made[0].Type.Name), ZhNote('B', made[0].Type.Name))), made[1].Type),
        ];
    }

    int _nextPair;

    void SymbioticDrops(DropRoll d)
    {
        var c = _choices.Symbiotic ?? new();
        bool forced = Volatile.Read(ref _nextPair) == 1;
        if (!c.Enabled && !forced) return;
        if (!forced && (EffectiveRarity(d.Player, d.Monster) != MonsterRarity.Unique || c.BossChance <= 0 || Random.Shared.Next(c.BossChance) != 0)) return;
        var pair = MakePair(d.Player, d.Monster.Level, Random.Shared);
        if (pair.Count != 2) return;
        Interlocked.Exchange(ref _nextPair, 0);
        d.AddTransform(drops => drops.AddRange(pair));
        if (c.Announce) Tell(d.Player, $"* 掉落了一对共生装备：{pair[0].Type.Name}和{pair[1].Type.Name}，已关联。同时佩戴以获得共鸣效果。");
    }

    void SymbioticChests(Player player, string kind, string id, List<ItemDrops.Drop> drops)
    {
        var c = _choices.Symbiotic ?? new();
        if (!c.Enabled || c.StrongboxChance <= 0 || !kind.EndsWith("strongbox", StringComparison.Ordinal) || Random.Shared.Next(c.StrongboxChance) != 0) return;
        int level = drops.Count > 0 ? drops.Max(x => (int)x.Item.ItemLevel) : player.Pools.Level;
        var pair = MakePair(player, level, Random.Shared);
        if (pair.Count != 2) return;
        drops.AddRange(pair);
        if (c.Announce) Tell(player, $"* 保险箱中有一对共生体：{pair[0].Type.Name}和{pair[1].Type.Name}，它们相互关联。");
    }

    sealed class SymbioticCheck { public long Next; public int Dirty = 1; }
    readonly ConditionalWeakTable<Player, SymbioticCheck> _pairCheck = new();
    readonly ConditionalWeakTable<Player, Dictionary<string, (string Resonance, List<(uint Stat, int Value)> Stats, string Text)>> _activeSymbioticStats = new();

    void MarkSymbioticDirty(Player player)
    {
        Volatile.Write(ref _pairCheck.GetValue(player, _ => new SymbioticCheck()).Dirty, 1);
    }

    /// <summary>GameEvents.PlayerStatSources: applies active direct-stat Resonances (such as Tailwind) while both halves of a pair are worn.</summary>
    Dictionary<uint, int> SymbioticStatSources(Player player, Dictionary<uint, int> sources)
    {
        if (!_activeSymbioticStats.TryGetValue(player, out var active) || active.Count == 0) return sources;
        var merged = new Dictionary<uint, int>(sources);
        lock (active)
        {
            foreach (var (_, (_, stats, _)) in active)
                foreach (var (stat, value) in stats)
                    merged[stat] = ActorScale.Saturate((long)merged.GetValueOrDefault(stat) + value);
        }
        return merged;
    }

    /// <summary>On inventory/equipment change (and once on entry): the Resonance's modifiers are on half A of a pair
    /// (and any direct-stat Resonances active on the player) exactly while both halves are worn.</summary>
    async Task SymbioticTick(Player player)
    {
        if (!player.Connection.PlayerSent || player.Closed || player.LeavingArea) return;
        var check = _pairCheck.GetValue(player, _ => new SymbioticCheck());
        if (Volatile.Read(ref check.Dirty) == 0) return;
        long now = Environment.TickCount64;
        if (now < check.Next) return;
        check.Next = now + 250;
        Interlocked.Exchange(ref check.Dirty, 0);
        var inventory = Game.ItemsOf(player);
        var worn = inventory.EquipmentSnapshot();
        var carried = inventory.Items(PlayerInventories.MainInventory).Select(i => (Row: PlayerInventories.MainInventory, Item: i)).ToList();
        bool hasAnyPair = worn.Concat(carried).Any(e => PairOf(e.Item.Item) is not null);
        bool hadDirectStats = _activeSymbioticStats.TryGetValue(player, out var existingDirect) && existingDirect.Count > 0;
        if (!hasAnyPair && !hadDirectStats) return;
        var mods = Game.ItemsFor(player).Mods;
        var resonances = Resonances(mods);
        var wornPairs = worn.Select(e => PairOf(e.Item.Item)).Where(p => p is not null).Select(p => (p!.Value.Pair, p.Value.Half)).ToHashSet();
        var nextDirect = new Dictionary<string, (string Resonance, List<(uint Stat, int Value)> Stats, string Text)>(StringComparer.OrdinalIgnoreCase);
        bool changedWorn = false;
        foreach (var (row, held, isWorn) in worn.Select(e => (e.Row, e.Item, true)).Concat(carried.Select(e => (e.Row, e.Item, false))))
        {
            if (PairOf(held.Item) is not { } pair || !resonances.TryGetValue(pair.Resonance, out var resonance)) continue;
            bool should = isWorn && pair.Half == 'A' && wornPairs.Contains((pair.Pair, 'B'));
            var hashes = resonance.Mods.Select(m => m.Mod.Hash).ToHashSet();
            // Migrate legacy Tailwind pairs that carried a 30% Movement Speed enchantment before Tailwind became the real buff.
            bool legacyTailwindEnchant = pair.Resonance.Equals("Tailwind", StringComparison.OrdinalIgnoreCase)
                && resonance.Mods.Count == 0
                && held.Item.Mods.Any(m => m.Section == ModSection.Enchant && mods.ByHash(m.Hash) is { Stats: [{ Id: Stat.BaseMovementVelocityPlusPct }] });
            bool legacyTailwindNote = pair.Resonance.Equals("Tailwind", StringComparison.OrdinalIgnoreCase)
                && ItemNotes.State(held.Item) is { Length: > 0 } note
                && note.Contains("Resonance (Tailwind) while both are worn: 30% increased Movement Speed", StringComparison.Ordinal);
            bool has = resonance.Mods.Count > 0 && held.Item.Mods.Any(m => m.Section == ModSection.Enchant && hashes.Contains(m.Hash));
            bool modChanged = resonance.Mods.Count > 0 && has != should;
            if (modChanged || legacyTailwindEnchant || legacyTailwindNote)
            {
                var list = held.Item.Mods.Where(m =>
                    !(m.Section == ModSection.Enchant && hashes.Contains(m.Hash))
                    && !(legacyTailwindEnchant && m.Section == ModSection.Enchant && mods.ByHash(m.Hash) is { Stats: [{ Id: Stat.BaseMovementVelocityPlusPct }] })).ToList();
                if (should && resonance.Mods.Count > 0) list.InsertRange(0, resonance.Mods.Select(m => new ItemMod(ModSection.Enchant, m.Mod.Hash, [m.Value])));
                string? updatedNote = legacyTailwindNote
                    ? ItemNotes.State(held.Item)!.Replace("Resonance (Tailwind) while both are worn: 30% increased Movement Speed",
                        $"Resonance (Tailwind) while both are worn: {ResonanceText(resonance.Text)}", StringComparison.Ordinal)
                    : ItemNotes.State(held.Item);
                string? updatedDisplay = legacyTailwindNote
                    ? held.Item.Note!.Replace("Resonance (Tailwind) while both are worn: 30% increased Movement Speed",
                        $"共鸣（尾流）：{ResonanceTextZh(resonance.Text)}", StringComparison.Ordinal)
                    : held.Item.Note;
                Swap(player, row, held, ItemNotes.With(held.Item with { Mods = list }, updatedNote, updatedDisplay), should ? "共鸣开启" : "共鸣关闭");
                changedWorn |= isWorn || should;
                if (modChanged)
                    Tell(player, should ? $"共鸣（{ResonanceNameZh(pair.Resonance)}）：{ResonanceTextZh(resonance.Text)}。" : $"共鸣（{ResonanceNameZh(pair.Resonance)}）已消退：对应的另一件物品已不再同时穿戴。");
            }
            if (should && resonance.Stats.Count > 0)
                nextDirect[pair.Pair] = (pair.Resonance, resonance.Stats, resonance.Text);
        }
        var currentDirect = _activeSymbioticStats.GetValue(player, _ => new Dictionary<string, (string, List<(uint, int)>, string)>(StringComparer.OrdinalIgnoreCase));
        // Track announced direct-stat Resonances per character across area transitions so zoning with an already-worn
        // Symbiotic pair silently re-applies its stats without spamming chat on every new area.
        string charKey = $"{player.Character.Account ?? ""}|{player.Character.Name ?? ""}";
        bool hadKnown = _knownDirectResonances.TryGetValue(charKey, out var knownPairs);
        List<string>? directMessages = null;
        bool directChanged = false;
        lock (currentDirect)
        {
            foreach (var (pairId, info) in nextDirect)
                if (!currentDirect.ContainsKey(pairId))
                {
                    directChanged = true;
                    if (hadKnown && !knownPairs!.Contains(pairId))
                        (directMessages ??= []).Add($"共鸣（{ResonanceNameZh(info.Resonance)}）：{ResonanceTextZh(info.Text)}。");
                }
            foreach (var (pairId, info) in currentDirect)
                if (!nextDirect.ContainsKey(pairId))
                {
                    directChanged = true;
                    if (hadKnown && knownPairs!.Contains(pairId))
                        (directMessages ??= []).Add($"共鸣（{ResonanceNameZh(info.Resonance)}）已消退：对应的另一件物品已不再同时穿戴。");
                }
            if (directChanged)
            {
                currentDirect.Clear();
                foreach (var kv in nextDirect) currentDirect[kv.Key] = kv.Value;
            }
        }
        _knownDirectResonances[charKey] = new HashSet<string>(nextDirect.Keys, StringComparer.OrdinalIgnoreCase);
        if (directMessages is not null)
            foreach (string msg in directMessages) Tell(player, msg);
        if (changedWorn || directChanged)
        {
            if (changedWorn) await Task.Delay(300);
            try { await Game.SendCharacterStats(player, PlayerStatChange.Build); }
            catch (Exception e) { _log($"resonance: stats not refreshed: {e.Message}"); }
        }
    }
}
