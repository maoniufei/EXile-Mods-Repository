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
                    Tell(online, heresy.Maps > 0 ? $"Compass of Heresy: {keystone} is inverted in this map; {heresy.Maps} map(s) left." : $"Compass of Heresy: {keystone} is inverted in this map. That was the last one.");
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
                    ? $"Compass of Heresy: {active.Keystone} is inverted for {active.Maps} more map(s)." : "Compass of Heresy: nothing is inverted.");
            Tell(player, can.Count > 0 ? $"Your keystones a Compass can invert: {string.Join(", ", can)}. /exciting heresy <name> chooses one."
                : $"None of your allocated keystones can be inverted ({(mine.Count > 0 ? string.Join(", ", mine) : "you have none")}).");
            return;
        }
        var found = can.FirstOrDefault(k => k.Equals(keystone, StringComparison.OrdinalIgnoreCase)) ?? can.FirstOrDefault(k => k.Contains(keystone, StringComparison.OrdinalIgnoreCase));
        if (found is null) { Tell(player, $"Compass of Heresy: \"{keystone}\" is not one of your keystones it can invert ({(can.Count > 0 ? string.Join(", ", can) : "none")})."); return; }
        _heresyChoice.AddOrUpdate(player, new StrongBox<string>(found));
        Tell(player, $"Compass of Heresy: the next Compass inverts {found}.");
    }

    async Task<bool> CompassItemUse(Player player, byte row, InventoryItem used, ItemCatalog.BaseType type)
    {
        if (type.Id != CompassId) return false;
        var c = _choices.CraftOrbs ?? new();
        if (!c.Enabled) { Tell(player, "Cartographer's Compass of Heresy: turned off in Exciting Items' settings."); return true; }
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
        const string name = "Cartographer's Compass of Heresy";
        if (!_atlasHooked) { Tell(player, $"{name}: this server has no Atlas hook yet (update the server, then start again); nothing was spent."); return false; }
        var rules = HeresyRules();
        var can = AllocatedKeystones(player).Select(n => n.Name).Where(rules.ContainsKey).ToList();
        if (can.Count == 0) { Tell(player, $"{name}: none of your allocated Atlas keystones can be inverted."); return false; }
        string keystone;
        if (_heresyChoice.TryGetValue(player, out var chosen) && can.Contains(chosen.Value!, StringComparer.OrdinalIgnoreCase)) keystone = chosen.Value!;
        else if (can.Count == 1) keystone = can[0];
        else
        {
            lock (_heresyLock)
            {
                if (Heresies().TryGetValue(Program.CharacterName(player), out var now) && now.Maps > 0 && can.Contains(now.Keystone, StringComparer.OrdinalIgnoreCase)) keystone = now.Keystone;
                else { Tell(player, $"{name}: choose the keystone first with /exciting heresy <name>: {string.Join(", ", can)}. Nothing was spent."); return false; }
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
                if (had is { Maps: > 0 }) Tell(player, $"{name}: the {had.Maps} map(s) left on {had.Keystone} are lost.");
                all[who] = had = new Heresy { Keystone = keystone, Maps = maps };
            }
            total = had.Maps;
            SaveHeresies();
        }
        Tell(player, $"{name}: {keystone} is inverted for your next {total} Atlas map(s); rare monsters are more often Possessed in them.");
        return true;
    }

    Item PendulumUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Cartographer's Pendulum";
        if (!_atlasHooked) { Tell(player, $"{name}: this server has no Atlas hook yet (update the server, then start again); nothing was spent."); return target; }
        var catalog = Game.ItemsFor(player);
        if (catalog.ByHash(target.TypeHash) is not { } targetType
            || !(targetType.Class is "Map" or "MapKey" || targetType.Components.Contains("Map") || targetType.Components.Contains("MapKey"))
            || target.Rarity is not (ItemRarity.Rare or ItemRarity.Unique))
        { Tell(player, $"{name}: use it on a rare or unique map."); return target; }
        if (catalog.Mods.ById(PendulumMod) is not { } carrier) { Tell(player, $"{name}: its modifier is not in the game data yet (it comes with the next start); nothing was spent."); return target; }
        if (target.Mods.Any(m => m.Hash == carrier.Hash)) { Tell(player, $"{name}: that map has swung already."); return target; }
        int more = random.Next(Math.Min(c.PendulumMin, c.PendulumMax), Math.Max(c.PendulumMin, c.PendulumMax) + 1);
        double harsher = Math.Max(100, c.PendulumModPercent) / 100.0;
        var list = target.Mods.Select(m => m.Section == ModSection.Explicit ? Stronger(catalog.Mods, m, harsher) : m).ToList();
        list.Insert(0, new ItemMod(ModSection.Enchant, carrier.Hash, [more]));
        Tell(player, $"{name}: Atlas Notables have {more}% more effect in this map; its modifiers are {c.PendulumModPercent}% of what they were.");
        return SanitizeItemBounds(catalog, targetType, target with
        {
            Mods = list,
            Note = WithLine(target.Note, $"Pendulum: Atlas Notables have {more}% more effect in this map"),
        }, out _);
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
        if (_choices.Announce) Tell(d.Player, "* A Cartographer's Pendulum dropped.");
    }
}
