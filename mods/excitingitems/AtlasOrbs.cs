using System.Runtime.CompilerServices;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;

// Two Atlas items (content/craftorbs.json; settings: craftOrbs). Both work through LocalHooks.MapAtlas, a hook of the
// local build that hands over an Atlas map's tree stats before the map takes them.
//   Cartographer's Compass of Heresy: turns the downside of one allocated Atlas keystone into an upside for the next
//   maps (10 a compass; compasses on the same keystone add up, one on another keystone starts over).
//   Cartographer's Pendulum: on a rare or unique map; its modifiers grow, and Atlas Notables have more effect in that map.
public sealed partial class ExcitingItemsMod
{
    const string CompassId = "Metadata/Items/Currency/LocalExileHeresyCompass";
    const string PendulumId = "Metadata/Items/Currency/LocalExileCartographersPendulum";
    const string PendulumMod = "LocalExilePendulum";

    // A keystone's inversion, written by hand: its name, then the stats of its node as they are while it is inverted
    // (0 takes the stat away). Keystones not listed cannot be inverted.
    static readonly string[] DefaultHeresies =
    [
        "Lone Adventurer: map_portal_limit=0, map_pack_size_+%=20",
        "Wellspring of Creation: map_monster_life_+%_final_from_vital_atlas=-50",
        "Dance of Destruction: map_monster_damage_+%_final_from_deadly_atlas=-25",
        "Unwavering Vision: map_device_cannot_augment_maps_with_fragments=0, map_disable_scarab_drops=0",
        "Wandering Path: display_notable_atlas_passives_grant_nothing=0",
        "Grand Design: display_small_atlas_passives_grant_nothing=0",
        "Cosmic Wounds: shapers_realm_map_monster_damage_taken_+%_final=70",
        "Throw the Gauntlet: maven_boss_map_monster_damage_taken_+%_final=50",
        "Memento Mori: cortex_map_monster_damage_taken_+%_final=70",
        "The Perfect Storm: sirus_boss_map_monster_damage_taken_+%_final=70",
        "Thirst for Knowledge: searing_exarch_boss_map_monster_damage_taken_+%_final=70",
        "Insatiable Appetite: eater_of_worlds_boss_map_monster_damage_taken_+%_final=70",
        "Eldritch Gaze: map_primordial_altar_extra_downside=0",
        "Wrath of the Cosmos: map_searing_exarch_altar_downside_effect_+%=-100",
        "Gruelling Gauntlet: map_ultimatum_trialmaster_cannot_spawn=0, map_ultimatum_modifiers_are_chosen_for_you=0",
        "Unfettered Concentration: map_extra_content_has_no_base_chance_to_spawn=0, map_extra_content_maximum_is_one=0",
        "Fear of the Light: map_necropolis_allflame_embers_cannot_drop=0, map_necropolis_no_lantern=0",
    ];
    static readonly string[] DefaultPendulumAreas = ["PromenadeUnique", "Tier4_6Unique"];
    // The tier 17 maps.
    static readonly string[] DefaultNightmareAreas = ["MapWorldsFortress", "MapWorldsAbomination", "MapWorldsCitadel", "MapWorldsSanctuary", "MapWorldsZiggurat"];

    sealed class Heresy { public string Keystone { get; set; } = ""; public int Maps { get; set; } }
    Dictionary<string, Heresy>? _heresies;
    readonly object _heresyLock = new();
    static string HeresyFile => Path.GetFullPath(Path.Combine("data", "moddata", "excitingitems", "heresy.json"));
    readonly ConditionalWeakTable<MapMods, StrongBox<string?>> _heresyMaps = new();
    readonly ConditionalWeakTable<Player, StrongBox<string>> _heresyChoice = new();
    bool _atlasHooked;

    Dictionary<string, Heresy> Heresies()
    {
        if (_heresies is not null) return _heresies;
        try { _heresies = File.Exists(HeresyFile) ? JsonSerializer.Deserialize<Dictionary<string, Heresy>>(File.ReadAllText(HeresyFile)) : null; }
        catch (Exception e) when (e is IOException or JsonException) { _log($"heresy.json not read: {e.Message}"); }
        return _heresies ??= new(StringComparer.OrdinalIgnoreCase);
    }

    void SaveHeresies()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(HeresyFile)!);
            File.WriteAllText(HeresyFile, JsonSerializer.Serialize(_heresies, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log($"heresy.json not written: {e.Message}"); }
    }

    /// <summary>The inversions by keystone name: the node's stats while inverted.</summary>
    Dictionary<string, List<(uint Stat, int Value)>> HeresyRules()
    {
        _statIds ??= GameServer.Core.ClientTables.TableOrNull("Stats") is { } table
            ? table.Select((r, i) => (Id: r.Text("Id") ?? "", i)).Where(p => p.Id.Length > 0).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => (uint)(g.First().i + 1)) : [];
        var result = new Dictionary<string, List<(uint, int)>>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in (_choices.CraftOrbs ?? new()).Heresies is { Length: > 0 } own ? own : DefaultHeresies)
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var rules = new List<(uint, int)>();
            foreach (string part in line[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int eq = part.LastIndexOf('=');
                if (eq > 0 && int.TryParse(part[(eq + 1)..].Trim(), out int value) && _statIds.TryGetValue(part[..eq].Trim(), out uint stat)) rules.Add((stat, value));
            }
            if (rules.Count > 0) result[line[..colon].Trim()] = rules;
        }
        return result;
    }

    bool HookAtlas(string id)
    {
        var hooks = typeof(Game).Assembly.GetType("GameHooks") ?? typeof(Game).Assembly.GetType("LocalHooks");
        if (hooks?.GetField("MapAtlas")?.GetValue(null) is not GameEvent<Action<string?, MapDevice.Run, IReadOnlyList<AtlasPassives.Node>, Dictionary<uint, int>>> atlas) return _atlasHooked = false;
        atlas.Add(id, MapAtlas);
        return _atlasHooked = true;
    }

    /// <summary>LocalHooks.MapAtlas: the Compass's inversion for the map's owner, then the Pendulum's larger Notables.</summary>
    void MapAtlas(string? league, MapDevice.Run map, IReadOnlyList<AtlasPassives.Node> nodes, Dictionary<uint, int> atlas)
    {
        var c = _choices.CraftOrbs ?? new();
        if (_statIds is null) HeresyRules();
        // The Compass. A map counts once, however often its stats are asked for (the same MapMods each time).
        string? inverted;
        lock (_heresyLock)
        {
            var box = _heresyMaps.GetValue(map.Mods, _ =>
            {
                var all = Heresies();
                if (!all.TryGetValue(map.Owner, out var heresy) || heresy.Maps <= 0 || !nodes.Any(n => n.IsKeystone && n.Name.Equals(heresy.Keystone, StringComparison.OrdinalIgnoreCase)))
                    return new StrongBox<string?>(null);
                heresy.Maps--;
                string keystone = heresy.Keystone;
                if (heresy.Maps <= 0) all.Remove(map.Owner);
                SaveHeresies();
                if (Program.InGame.Keys.FirstOrDefault(p => !p.Closed && Program.CharacterName(p).Equals(map.Owner, StringComparison.OrdinalIgnoreCase)) is { } online)
                    Tell(online, heresy.Maps > 0 ? $"异端罗盘：{keystone}在此地图中被颠倒；还剩{heresy.Maps}张地图。" : $"异端罗盘：{keystone}在这张地图中是颠倒的。那是最后一个。");
                return new StrongBox<string?>(keystone);
            });
            inverted = box.Value;
        }
        if (inverted is not null && HeresyRules().TryGetValue(inverted, out var rules))
        {
            var changed = nodes.Select(n =>
            {
                if (!n.IsKeystone || !n.Name.Equals(inverted, StringComparison.OrdinalIgnoreCase)) return n;
                var stats = n.Stats.Where(s => !rules.Any(r => r.Stat == s.Key)).ToList();
                stats.AddRange(rules.Where(r => r.Value != 0).Select(r => (r.Stat, r.Value)));
                return n with { Stats = stats };
            }).ToList();
            var composed = AtlasStats.Compose(changed);
            atlas.Clear();
            foreach (var (key, value) in composed) atlas[key] = value;
            // "Monsters are 100% more likely to be Possessed".
            int possessed = atlas.GetValueOrDefault(Stat.MapRareMonstersPossessedChancePct);
            atlas[Stat.MapRareMonstersPossessedChancePct] = Math.Min(100, possessed > 0 ? possessed * (100 + c.HeresyPossessedMore) / 100 : c.HeresyPossessedBase);
            nodes = changed;
        }
        // The Pendulum: the map carries its percent on a modifier with a stat that shows nothing.
        if (_statIds is not null && _statIds.TryGetValue("dummy_stat_display_nothing", out uint carrier) && map.Mods.Stats.GetValueOrDefault(carrier) is int more and > 0
            && !nodes.Any(n => n.Stats.Any(s => s.Key == Stat.DisplayNotableAtlasPassivesGrantNothing && s.Value > 0)))
            foreach (var node in nodes.Where(n => n.IsNotable))
                foreach (var (key, value) in node.Stats)
                    atlas[key] = atlas.GetValueOrDefault(key) + (int)Math.Clamp((long)value * more / 100, int.MinValue, int.MaxValue);
    }

    IEnumerable<AtlasPassives.Node> AllocatedKeystones(Player player)
    {
        int preset = Game.AtlasActivePreset(player);
        var presets = player.Character.AtlasPassives;
        if (preset < 0 || preset >= presets.Length) return [];
        return presets[preset].Distinct().Select(id => Game.AtlasPassiveNodes.Find(id)).OfType<AtlasPassives.Node>().Where(n => n.IsKeystone);
    }

    /// <summary>"/exciting heresy [keystone]": the keystone the next Compass inverts; without one, what is active.</summary>
    void HeresyCommand(Player player, string keystone)
    {
        var rules = HeresyRules();
        var mine = AllocatedKeystones(player).Select(n => n.Name).ToList();
        var can = mine.Where(rules.ContainsKey).ToList();
        if (keystone.Length == 0)
        {
            lock (_heresyLock)
                Tell(player, Heresies().TryGetValue(Program.CharacterName(player), out var active) && active.Maps > 0
                    ? $"异端罗盘：{active.Keystone}在另外{active.Maps}张地图上被颠倒。" : "异端罗盘：没有任何东西被颠倒。");
            Tell(player, can.Count > 0 ? $"罗盘可反转的基石天赋：{string.Join(", ", can)}。输入 /exciting heresy <名称> 选择一个。"
                : $"你分配的基石天赋中没有可被反转的天赋（{(mine.Count > 0 ? string.Join(", ", mine) : "你尚未分配任何基石天赋")}）。");
            return;
        }
        var found = can.FirstOrDefault(k => k.Equals(keystone, StringComparison.OrdinalIgnoreCase)) ?? can.FirstOrDefault(k => k.Contains(keystone, StringComparison.OrdinalIgnoreCase));
        if (found is null) { Tell(player, $"异端罗盘：“{keystone}”不是它可以颠倒的基石之一（{(can.Count > 0 ? string.Join(", ", can) : "无")}）。"); return; }
        _heresyChoice.AddOrUpdate(player, new StrongBox<string>(found));
        Tell(player, $"异端罗盘：下一个罗盘将反转{found}。");
    }

    async Task<bool> CompassItemUse(Player player, byte row, InventoryItem used, ItemCatalog.BaseType type)
    {
        if (type.Id != CompassId) return false;
        var c = _choices.CraftOrbs ?? new();
        if (!c.Enabled) { Tell(player, "异端制图师指南针：在“令人兴奋的物品”设置中已关闭。"); return true; }
        if (!TryApplyCompass(player, c)) return true;
        var inventory = Game.ItemsOf(player);
        if (inventory.ConsumeOne(row, used.Id) is { } taken)
            await Program.Send(player, InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inventory.NextRevision(row),
                [used.Id], taken.Left is { } left ? [left] : []), "excitingitems: compass of heresy used");
        return true;
    }

    Item CompassUse(Player player, Item target, CraftOrbChoices c) =>
        TryApplyCompass(player, c) ? target with { Quality = target.Quality } : target;

    bool TryApplyCompass(Player player, CraftOrbChoices c)
    {
        const string name = "制图师的异端罗盘";
        if (!_atlasHooked) { Tell(player, $"{name}：此服务器尚无异界天赋树接口（请更新服务器并重新启动）；没有消耗物品。"); return false; }
        var rules = HeresyRules();
        var can = AllocatedKeystones(player).Select(n => n.Name).Where(rules.ContainsKey).ToList();
        if (can.Count == 0) { Tell(player, $"{name}：你分配的异界天赋树核心天赋中没有可被反转的天赋。"); return false; }
        string keystone;
        if (_heresyChoice.TryGetValue(player, out var chosen) && can.Contains(chosen.Value!, StringComparer.OrdinalIgnoreCase)) keystone = chosen.Value!;
        else if (can.Count == 1) keystone = can[0];
        else
        {
            lock (_heresyLock)
            {
                if (Heresies().TryGetValue(Program.CharacterName(player), out var now) && now.Maps > 0 && can.Contains(now.Keystone, StringComparer.OrdinalIgnoreCase)) keystone = now.Keystone;
                else { Tell(player, $"{name}：请先使用 /exciting heresy <名称> 选择基石天赋：{string.Join(", ", can)}。没有消耗物品。"); return false; }
            }
        }
        int maps = Math.Max(1, c.HeresyMaps), total;
        lock (_heresyLock)
        {
            var all = Heresies();
            string who = Program.CharacterName(player);
            // The same keystone: the maps add up. Another one: what was left of the old one is lost.
            if (all.TryGetValue(who, out var had) && had.Maps > 0 && had.Keystone.Equals(keystone, StringComparison.OrdinalIgnoreCase)) had.Maps += maps;
            else
            {
                if (had is { Maps: > 0 }) Tell(player, $"{name}：剩余的 {had.Maps} 张地图（{had.Keystone}）将被移除。");
                all[who] = had = new Heresy { Keystone = keystone, Maps = maps };
            }
            total = had.Maps;
            SaveHeresies();
        }
        Tell(player, $"{name}：{keystone} 将在接下来的 {total} 张地图中被反转；其中稀有怪物更常被附身。");
        return true;
    }

    Item PendulumUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "制图师的钟摆";
        if (!_atlasHooked) { Tell(player, $"{name}：此服务器尚无异界天赋树接口（请更新服务器并重新启动）；没有消耗物品。"); return target; }
        var catalog = Game.ItemsFor(player);
        if (catalog.ByHash(target.TypeHash) is not { } targetType
            || !(targetType.Class is "Map" or "MapKey" || targetType.Components.Contains("Map") || targetType.Components.Contains("MapKey"))
            || target.Rarity is not (ItemRarity.Rare or ItemRarity.Unique))
        { Tell(player, $"{name}：请对稀有或传奇地图使用。"); return target; }
        if (catalog.Mods.ById(PendulumMod) is not { } carrier) { Tell(player, $"{name}：该词缀尚未加入游戏数据（将在下次启动时加载）；没有消耗物品。"); return target; }
        if (target.Mods.Any(m => m.Hash == carrier.Hash)) { Tell(player, $"{name}：该地图已经被摆动过。"); return target; }
        int more = random.Next(Math.Min(c.PendulumMin, c.PendulumMax), Math.Max(c.PendulumMin, c.PendulumMax) + 1);
        double harsher = Math.Max(100, c.PendulumModPercent) / 100.0;
        var list = target.Mods.Select(m => m.Section == ModSection.Explicit ? Stronger(catalog.Mods, m, harsher) : m).ToList();
        list.Insert(0, new ItemMod(ModSection.Enchant, carrier.Hash, [more]));
        Tell(player, $"{name}：此地图中的异界天赋树核心天赋效果提高 {more}%；其词缀效果变为原来的 {c.PendulumModPercent}%。");
        var changed = ItemNotes.Append(target with { Mods = list },
            $"Pendulum: Atlas Notables have {more}% more effect in this map",
            $"钟摆：该地图中异界天赋大点的效果提高 {more}%");
        return SanitizeItemBounds(catalog, targetType, changed, out _);
    }

    /// <summary>The Pendulum only drops in the highest maps: from monsters of the level, more often from their unique
    /// monsters, far more often from those of the Hall of Grandmasters, and nearly always from a tier 17 map's.</summary>
    void PendulumDrops(DropRoll d, CraftOrbChoices c, double weight)
    {
        if (Game.ItemsFor(d.Player).Find(PendulumId) is not { Supported: true }) return;
        string area = Program.PlayerOf(d.Player).AreaId ?? "";
        bool special = (c.PendulumAreas is { Length: > 0 } own ? own : DefaultPendulumAreas).Any(a => area.Contains(a, StringComparison.OrdinalIgnoreCase));
        bool nightmare = (c.PendulumNightmareAreas is { Length: > 0 } t17 ? t17 : DefaultNightmareAreas).Any(a => area.Equals(a, StringComparison.OrdinalIgnoreCase));
        bool high = d.Monster.Level >= c.PendulumLevel;
        if (!special && !nightmare && !high) return;
        bool unique = EffectiveRarity(d.Player, d.Monster) == MonsterRarity.Unique;
        int boss = nightmare ? c.PendulumNightmareBoss : special ? c.PendulumSpecialBoss : c.PendulumBoss;
        bool drop = unique && boss > 0 ? Random.Shared.Next(boss) == 0 : c.PendulumDrop > 0 && Random.Shared.NextDouble() * c.PendulumDrop < weight;
        if (!drop) return;
        d.Stacks.Add((PendulumId, 1));
        if (_choices.Announce) Tell(d.Player, "* 掉落了制图师的钟摆。");
    }
}
