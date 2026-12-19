using System.Globalization;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

/// <summary>Ascendant jewels: a dropped jewel can come with implicits that allocate ascendancy passives (the game's own
/// "Allocates {0}" modifiers GrantedPassive to GrantedPassive5, whose value is the node). The server's jewel-allocates
/// part gives the node while the jewel sits in an allocated tree socket: its stats, buffs, auras and granted skill,
/// on any class. Groups: the normal ascendancies, the Phrecia ones (their own nodes, whatever the league), Reliquarian
/// and Luminary, and nodes the game no longer uses. A node that asks you to pick (a multiple-choice node) is never
/// rolled itself: one of its options is, and the jewel names that option.</summary>
/// <summary>One source's own drop: a new jewel with one, two or three nodes, each "1 in N" (0: never), from map tier
/// MinTier up (0: anywhere; above 0 only in maps).</summary>
sealed record AscendantSource(int One = 0, int Two = 0, int Three = 0, int MinTier = 0);

/// <summary>Where ascendant jewels drop of their own, each source with its chances for one, two and three nodes.</summary>
sealed record AscendantSources(AscendantSource? NormalMonsters = null, AscendantSource? MagicMonsters = null,
    AscendantSource? RareMonsters = null, AscendantSource? MapBosses = null, AscendantSource? PinnacleBosses = null,
    AscendantSource? UberBosses = null, AscendantSource? RogueExiles = null, AscendantSource? Izaro = null,
    AscendantSource? LabChests = null, AscendantSource? Strongboxes = null, AscendantSource? CampaignBosses = null,
    bool Quantity = true, bool LabChestsAtIzaro = true, int LabChestCount = 2, string[]? Bases = null);

sealed record AscendantJewelChoices(bool Enabled = true, double JewelChance = 0.002, double AbyssChance = 0.001,
    double ClusterChance = 0, double SecondChance = 0.15, double ThirdChance = 0.001, bool Normal = true, bool Phrecia = true,
    bool Special = true, bool Unused = true, bool NotablesOnly = true, bool Uniques = true, bool MapsOnly = false,
    bool Chests = true, bool Announce = true, string[]? Blacklist = null, Dictionary<string, double>? Weights = null,
    double NormalWeight = 1, double PhreciaWeight = 1, double SpecialWeight = 1, double UnusedWeight = 0.5,
    AscendantSources? Sources = null, bool Mark = true, string Influence = "all", bool DescribeInNote = true);

public sealed partial class ExcitingItemsMod
{
    sealed record AscendantNode(ushort Graph, string Name, string Ascendancy, string Group, bool Notable, string? ChoiceOf);

    static readonly string[] GrantedPassiveMods = ["GrantedPassive", "GrantedPassive2", "GrantedPassive3", "GrantedPassive4", "GrantedPassive5"];
    static readonly uint[] PassiveHashStats =
    [
        Stat.ModGrantedPassiveHash, Stat.ModGrantedPassiveHash2, Stat.ModGrantedPassiveHash3,
        Stat.ModGrantedPassiveHash4, Stat.ModGrantedPassiveHash5,
        Stat.UniqueJewelGrantsNotableHashPart1, Stat.UniqueJewelGrantsNotableHashPart2,
    ];
    List<AscendantNode> _ascendantNodes = [];
    Dictionary<ushort, string> _passiveNotes = [];

    /// <summary>Every ascendancy node a jewel can allocate, from the client's PassiveSkills and Ascendancy tables.</summary>
    void LoadAscendantNodes(Action<string> log)
    {
        var nodes = new List<AscendantNode>();
        try
        {
            if (!ClientTables.Has("PassiveSkills") || !ClientTables.Has("Ascendancy")) return;
            var ascendancies = ClientTables.Table("Ascendancy").ToList();
            var rows = ClientTables.Table("PassiveSkills").ToList();
            // A multiple-choice node's options are linked to it in the tree: each option names its parent.
            var parents = rows.Where(r => !r.IsNull("AscendancyKey") && r.BoolOrNull("IsMultipleChoice") == true)
                .ToDictionary(r => (ushort)r.Int("PassiveSkillGraphId"), r => r.Text("Name") ?? "");
            var parentOf = new Dictionary<ushort, string>();
            if (PassiveGraphs.Available)
                foreach (string graphName in new[] { "normal", "phrecia" })
                    if (PassiveGraphs.Graph(graphName) is not null)
                        foreach (var (node, links) in PassiveGraphs.Links(graphName))
                            if (parents.TryGetValue(node, out string? parentName))
                                foreach (ushort linked in links) parentOf.TryAdd(linked, parentName);
            foreach (var r in rows)
            {
                if (r.IsNull("AscendancyKey")) continue;
                int graph = r.Int("PassiveSkillGraphId");
                string id = r.Text("Id") ?? "", name = r.Text("Name") ?? "";
                if (r.BoolOrNull("IsMultipleChoice") == true) continue;
                bool option = r.BoolOrNull("IsMultipleChoiceOption") == true;
                string? parent = option && graph is > 0 and <= ushort.MaxValue ? parentOf.GetValueOrDefault((ushort)graph) : null;
                if (graph is <= 0 or > ushort.MaxValue || r.BoolOrNull("IsAscendancyStartingNode") == true || r.BoolOrNull("IsJewelSocket") == true) continue;
                if (name.Length == 0 || name.StartsWith("<<", StringComparison.Ordinal)) continue;
                // Nodes that only give passive points, or nothing at all, allocate nothing a jewel could use.
                bool skill = r.IntOrNull("GrantedEffectsPerLevel") is int;
                bool anyStat = r.Ints("Stats").Length > 0;
                if (!anyStat && !skill) continue;
                if (name.Contains("Passive Point", StringComparison.OrdinalIgnoreCase)) continue;
                int key = r.Int("AscendancyKey");
                var asc = key >= 0 && key < ascendancies.Count ? ascendancies[key] : default;
                string ascName = key >= 0 && key < ascendancies.Count ? asc.Text("Name") ?? "" : "";
                bool custom = id.StartsWith("AscendancyCustom", StringComparison.Ordinal);
                if (custom && key >= 0 && key < ascendancies.Count && asc.Text("LeagueName") is { Length: > 0 } league) ascName = league;
                // The Phrecia Harbinger's companions are summoned by the Phrecia module alone (in its league).
                if (custom && skill && ascName == "Harbinger") continue;
                string group = name.Contains("[UNUSED]", StringComparison.OrdinalIgnoreCase) || name.Contains("[DNT]", StringComparison.OrdinalIgnoreCase) ? "unused"
                    : custom ? "phrecia" : ascName is "Reliquarian" or "Luminary" ? "special" : "normal";
                nodes.Add(new((ushort)graph, name, ascName, group, r.BoolOrNull("IsNotable") == true || r.BoolOrNull("IsKeystone") == true || option,
                    option ? parent : null));
            }
            _passiveNotes = BuildPassiveNotes(rows, ascendancies, parentOf, log);
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or InvalidDataException or FormatException)
        {
            log($"ascendant jewels: the client's passive tables could not be read ({e.Message})");
        }
        _ascendantNodes = nodes;
        log($"ascendant jewels: {nodes.Count} ascendancy nodes ({string.Join(", ", nodes.GroupBy(n => n.Group).Select(g => $"{g.Key} {g.Count()}"))}), {_passiveNotes.Count} passive note(s)");
    }

    IEnumerable<AscendantNode> AscendantPool(AscendantJewelChoices c)
    {
        var blacklist = new HashSet<string>(c.Blacklist ?? [], StringComparer.OrdinalIgnoreCase);
        return _ascendantNodes.Where(n => (!c.NotablesOnly || n.Notable)
            && n.Group switch { "normal" => c.Normal, "phrecia" => c.Phrecia, "special" => c.Special, _ => c.Unused }
            && !blacklist.Contains(n.Name) && !blacklist.Contains(n.Ascendancy) && AscendantWeight(c, n) > 0);
    }

    static double AscendantWeight(AscendantJewelChoices c, AscendantNode n)
    {
        double group = n.Group switch { "normal" => c.NormalWeight, "phrecia" => c.PhreciaWeight, "special" => c.SpecialWeight, _ => c.UnusedWeight };
        if (c.Weights is { } w)
        {
            if (w.FirstOrDefault(p => p.Key.Equals(n.Name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } own) return Math.Max(0, own.Value);
            if (w.FirstOrDefault(p => p.Key.Equals(n.Ascendancy, StringComparison.OrdinalIgnoreCase)) is { Key: not null } asc) group *= Math.Max(0, asc.Value);
        }
        return Math.Max(0, group);
    }

    static string AscendantGroupZh(string group) => group switch
    {
        "normal" => "常规", "phrecia" => "弗雷西亚", "special" => "特殊", "unused" => "未使用", _ => group,
    };
    static string AscendantLabel(AscendantNode n) =>
        n.ChoiceOf is { } parent ? $"{n.Name}（{n.Ascendancy}，{parent}的选项）" : $"{n.Name}（{n.Ascendancy}）";

    /// <summary>The jewel with count "Allocates" implicits (different nodes), the named node first when given; null if
    /// it is not a jewel this part touches or nothing can be rolled.</summary>
    (Item Item, List<AscendantNode> Nodes)? MakeAscendant(Player player, Item item, Random rng, int count, AscendantNode? first = null)
    {
        var c = _choices.AscendantJewels ?? new();
        var catalog = Game.ItemsFor(player);
        if (catalog.ByHash(item.TypeHash) is not { Class: "Jewel" or "AbyssJewel" }) return null;
        if (item.Mods.Any(m => catalog.Mods.ByHash(m.Hash) is { } def && GrantedPassiveMods.Contains(def.Id))) return null;
        var pool = AscendantPool(c).ToList();
        var picked = new List<AscendantNode>();
        if (first is not null) picked.Add(first);
        while (picked.Count < count && pool.Count > 0)
        {
            var open = pool.Where(n => !picked.Contains(n)).ToList();
            if (open.Count == 0) break;
            double at = rng.NextDouble() * open.Sum(n => AscendantWeight(c, n));
            picked.Add(open.First(n => (at -= AscendantWeight(c, n)) <= 0 || ReferenceEquals(n, open[^1])));
        }
        if (picked.Count == 0) return null;
        var mods = item.Mods.ToList();
        for (int i = 0; i < picked.Count && i < GrantedPassiveMods.Length; i++)
        {
            if (catalog.Mods.ById(GrantedPassiveMods[i]) is not { } def) return null;
            int place = mods.FindLastIndex(m => m.Section == ModSection.Implicit) + 1;
            mods.Insert(place, new ItemMod(ModSection.Implicit, def.Hash, [picked[i].Graph]));
        }
        var made = item with { Mods = mods, RequiredLevel = null };
        // Marked for loot filters (the Exciting enchantment, HasEnchantment "Exciting") and given an influence's look.
        if (c.Mark) made = Marked(catalog, made);
        made = made with { Influences = made.Influences | AscendantInfluence(c.Influence) };
        made = WithPassiveNotes(catalog, made);
        return (made, picked);
    }

    /// <summary>The influence look a setting names: none, shaper, elder, crusader, redeemer, hunter, warlord, both
    /// (Shaper and Elder) or all six.</summary>
    static ItemInfluence AscendantInfluence(string? name) => (name ?? "").ToLowerInvariant() switch
    {
        "shaper" => ItemInfluence.Shaper,
        "elder" => ItemInfluence.Elder,
        "crusader" => ItemInfluence.Crusader,
        "redeemer" => ItemInfluence.Redeemer,
        "hunter" => ItemInfluence.Hunter,
        "warlord" => ItemInfluence.Warlord,
        "both" => ItemInfluence.Shaper | ItemInfluence.Elder,
        "all" => ItemInfluence.Shaper | ItemInfluence.Elder | ItemInfluence.Crusader | ItemInfluence.Redeemer | ItemInfluence.Hunter | ItemInfluence.Warlord,
        _ => ItemInfluence.None,
    };

    int AscendantCount(AscendantJewelChoices c, Random rng) =>
        rng.NextDouble() < c.SecondChance ? (rng.NextDouble() < (c.SecondChance > 0 ? c.ThirdChance / c.SecondChance : 0) ? 3 : 2) : 1;

    IEnumerable<ItemDrops.Drop> AscendantChange(Player player, ItemDrops.Drop drop, Random rng)
    {
        var c = _choices.AscendantJewels ?? new();
        Item WithNotes(Item item) => c.DescribeInNote && drop.Type.Class is "Jewel" or "AbyssJewel"
            ? WithPassiveNotes(Game.ItemsFor(player), item) : item;
        double chance = drop.Type.Class == "AbyssJewel" ? c.AbyssChance
            : drop.Type.Class != "Jewel" ? 0
            : drop.Type.Name.Contains("Cluster Jewel", StringComparison.Ordinal) ? c.ClusterChance : c.JewelChance;
        if (chance <= 0 || rng.NextDouble() >= chance) return [drop with { Item = WithNotes(drop.Item) }];
        if (c.MapsOnly && Game.MapRunOf(player) is not { Atlas: true }) return [drop with { Item = WithNotes(drop.Item) }];
        if (drop.Item.Rarity == ItemRarity.Unique && !c.Uniques) return [drop with { Item = WithNotes(drop.Item) }];
        if (MakeAscendant(player, drop.Item, rng, AscendantCount(c, rng)) is not { } made) return [drop with { Item = WithNotes(drop.Item) }];
        if (c.Announce) Tell(player, $"* 掉落了一颗升阶宝石：分配{string.Join(", ", made.Nodes.Select(AscendantLabel))}。");
        return [drop with { Item = made.Item }];
    }

    void AscendantDrops(DropRoll d)
    {
        var c = _choices.AscendantJewels ?? new();
        if (!c.Enabled && !c.DescribeInNote) return;
        var player = d.Player;
        // Jewels that drop anyway can come with nodes (and any jewel with passives gets its note).
        if (c.DescribeInNote || !c.MapsOnly || Game.MapRunOf(player) is { Atlas: true })
            d.Changes.Add((drop, rng) => AscendantChange(player, drop, rng));
        if (!c.Enabled) return;
        // And each source drops new ones of its own.
        var s = c.Sources ?? new();
        var m = d.Monster;
        string id = m.VarietyId;
        bool map = Game.MapRunOf(player) is { Atlas: true };
        var (source, label) = id.Contains("Monsters/Labyrinth/LabyrinthBoss", StringComparison.Ordinal) ? (s.Izaro, "Izaro")
            : IsEndlessStrandBoss(player, m) ? (map ? (s.MapBosses, "a map boss") : (s.CampaignBosses, "a boss"))
            : IsRogueExile(m) ? (s.RogueExiles, "a rogue exile")
            : id.Contains("Uber", StringComparison.OrdinalIgnoreCase) && m.Rarity == MonsterRarity.Unique ? (s.UberBosses, "an uber boss")
            : IsPinnacle(m) ? (s.PinnacleBosses, "a pinnacle boss")
            : m.Rarity == MonsterRarity.Unique ? (map ? (s.MapBosses, "a map boss") : (s.CampaignBosses, "a boss"))
            : m.Rarity switch
            {
                MonsterRarity.Rare => (s.RareMonsters, "a rare monster"),
                MonsterRarity.Magic => (s.MagicMonsters, "a magic monster"),
                _ => (s.NormalMonsters, "a monster"),
            };
        double quantity = s.Quantity ? Math.Max(0, d.Quantity) : 1;
        if (AscendantSourceRoll(player, source, quantity, m.Level) is { } jewel) Dropped(d, jewel, label);
        // The Labyrinth's treasure chests are not in the server yet: their roll comes with Izaro's death instead.
        if (label == "Izaro" && s.LabChestsAtIzaro)
            for (int i = 0; i < Math.Clamp(s.LabChestCount, 0, 10); i++)
                if (AscendantSourceRoll(player, s.LabChests, 1, m.Level) is { } chestJewel) Dropped(d, chestJewel, "a Labyrinth chest");
    }

    void Dropped(DropRoll d, (Item Item, List<AscendantNode> Nodes) made, string from)
    {
        d.Made.Add(made.Item);
        if ((_choices.AscendantJewels ?? new()).Announce)
            Tell(d.Player, $"* {from}掉落了一颗升华珠宝：分配{string.Join(", ", made.Nodes.Select(AscendantLabel))}。");
    }

    /// <summary>A source's roll: three nodes, else two, else one, each at its own "1 in N"; null when none hits or the
    /// map tier is below the source's.</summary>
    (Item Item, List<AscendantNode> Nodes)? AscendantSourceRoll(Player player, AscendantSource? source, double quantity, int level)
    {
        if (source is null || source.One <= 0 && source.Two <= 0 && source.Three <= 0) return null;
        if (source.MinTier > 0 && (Game.MapRunOf(player) is not { Atlas: true } run || run.Area.Tier < source.MinTier)) return null;
        bool Hit(int n) => n > 0 && Random.Shared.NextDouble() * n < quantity;
        int count = Hit(source.Three) ? 3 : Hit(source.Two) ? 2 : Hit(source.One) ? 1 : 0;
        if (count == 0) return null;
        var s = (_choices.AscendantJewels ?? new()).Sources ?? new();
        string[] bases = s.Bases is { Length: > 0 } own ? own : ["Cobalt Jewel", "Crimson Jewel", "Viridian Jewel"];
        var catalog = Game.ItemsFor(player);
        string want = bases[Random.Shared.Next(bases.Length)];
        if (catalog.All.FirstOrDefault(t => t.Name.Equals(want, StringComparison.OrdinalIgnoreCase) && t.Supported) is not { } type) return null;
        var jewel = ItemCatalog.Create(type) with { ItemLevel = (byte)Math.Clamp(level, 1, 100) };
        return MakeAscendant(player, jewel, Random.Shared, count);
    }

    /// <summary>Chests and strongboxes too (the private build's hand-over).</summary>
    void AscendantChests(Player player, string kind, string id, List<ItemDrops.Drop> drops)
    {
        var c = _choices.AscendantJewels ?? new();
        if (!c.Enabled && !c.DescribeInNote) return;
        if (c.DescribeInNote || (c.Enabled && c.Chests && (!c.MapsOnly || Game.MapRunOf(player) is { Atlas: true })))
        {
            var changed = drops.SelectMany(drop =>
                c.Enabled && c.Chests && (!c.MapsOnly || Game.MapRunOf(player) is { Atlas: true })
                    ? AscendantChange(player, drop, Random.Shared)
                    : [drop with { Item = drop.Type.Class is "Jewel" or "AbyssJewel" ? WithPassiveNotes(Game.ItemsFor(player), drop.Item) : drop.Item }]).ToList();
            drops.Clear();
            drops.AddRange(changed);
        }
        if (!c.Enabled) return;
        var s = c.Sources ?? new();
        // A real Labyrinth chest (once the server has them), or a strongbox.
        var (source, label) = id.Contains("Labyrinth", StringComparison.OrdinalIgnoreCase) ? (s.LabChests, "a Labyrinth chest")
            : kind.EndsWith("strongbox", StringComparison.Ordinal) ? (s.Strongboxes, "a strongbox") : (null, "");
        if (AscendantSourceRoll(player, source, 1, Game.MapRunOf(player)?.Area.Level ?? 68) is not { } made) return;
        if (Game.ItemsFor(player).ByHash(made.Item.TypeHash) is { } type) drops.Add(new ItemDrops.Drop(made.Item, type));
        if (c.Announce) Tell(player, $"* 从{label}掉落的升华宝石：分配{string.Join(", ", made.Nodes.Select(AscendantLabel))}。");
    }

    /// <summary>"/exciting ascendant [list [filter] | node or ascendancy name] [count]": a test jewel, or what can roll.</summary>
    async Task AscendantCommand(Player player, string[] args)
    {
        var who = Program.PlayerOf(player);
        var c = _choices.AscendantJewels ?? new();
        if (args.Length > 1 && args[1].Equals("list", StringComparison.OrdinalIgnoreCase))
        {
            string filter = string.Join(' ', args.Skip(2));
            var pool = AscendantPool(c).Where(n => filter.Length == 0 || n.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || n.Ascendancy.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            await who.Tell($"惊喜装备：可掷出 {pool.Count} 个节点（{string.Join("，", pool.GroupBy(n => n.Group).Select(g => $"{AscendantGroupZh(g.Key)}：{g.Count()} 个"))}）。");
            foreach (var g in pool.GroupBy(n => n.Ascendancy).Take(filter.Length > 0 ? 40 : 0))
                await who.Tell($"  类别 {g.Key}：{string.Join(", ", g.Select(n => n.ChoiceOf is { } p ? $"{n.Name}（{p}的选项）" : n.Name))}");
            return;
        }
        int count = 1;
        var words = args.Skip(1).ToList();
        if (words.Count > 0 && int.TryParse(words[^1], out int n)) { count = Math.Clamp(n, 1, 3); words.RemoveAt(words.Count - 1); }
        string want = string.Join(' ', words);
        AscendantNode? first = null;
        if (want.Length > 0)
        {
            // Any node by name (the settings' groups do not limit a test jewel), else a random one of that ascendancy.
            first = _ascendantNodes.FirstOrDefault(x => x.Name.Equals(want, StringComparison.OrdinalIgnoreCase))
                ?? _ascendantNodes.FirstOrDefault(x => x.Name.Contains(want, StringComparison.OrdinalIgnoreCase));
            if (first is null && _ascendantNodes.Where(x => x.Ascendancy.Equals(want, StringComparison.OrdinalIgnoreCase) && x.Notable).ToList() is { Count: > 0 } of)
                first = of[Random.Shared.Next(of.Count)];
            if (first is null) { await who.Tell($"令人兴奋的物品：没有升华节点或类似“{want}”的升华。"); return; }
        }
        var catalog = Game.ItemsFor(player);
        string[] bases = ["Cobalt Jewel", "Crimson Jewel", "Viridian Jewel"];
        if (catalog.All.FirstOrDefault(t => t.Name == bases[Random.Shared.Next(bases.Length)] && t.Supported) is not { } type) { await who.Tell("令人兴奋的物品：客户端数据中没有宝石底座。"); return; }
        var jewel = ItemCatalog.Create(type);
        if (MakeAscendant(player, jewel, Random.Shared, count, first) is not { } made) { await who.Tell("令人兴奋的物品：使用这些设置无法掷出升华节点。"); return; }
        await GiveItem(player, made.Item, type.Name);
        await who.Tell($"惊喜装备：{type.Name}分配了以下天赋：{string.Join("，", made.Nodes.Select(AscendantLabel))}。");
    }

    // ---- Jewel Passive/Ascendancy Notes (from client stat_descriptions) ----

    sealed record StatCond(int? Min, int? Max, bool NotZero)
    {
        public static StatCond Any { get; } = new(null, null, false);
        public bool Matches(int v) => NotZero ? v != 0 : (Min is null || v >= Min.Value) && (Max is null || v <= Max.Value);
    }

    sealed record StatDescEntry(StatCond[] Conds, string Template, string[] Flags);
    sealed record StatDescBlock(string[] Stats, List<StatDescEntry> Entries);

    static readonly Regex TagMarkupRegex = new(@"<[^>]+>\{([^}]*)\}", RegexOptions.Compiled);
    static readonly Regex FormatPlaceholderRegex = new(@"\{(\d+)(?::([^}]*))?\}", RegexOptions.Compiled);

    Item WithPassiveNotes(ItemCatalog catalog, Item item)
    {
        if (!(_choices.AscendantJewels ?? new()).DescribeInNote || _passiveNotes.Count == 0)
            return item;

        List<ushort>? graphs = null;
        foreach (var mod in item.Mods)
        {
            if (catalog.Mods.ByHash(mod.Hash) is not { } def) continue;
            for (int j = 0; j < def.Stats.Count; j++)
            {
                if (Array.IndexOf(PassiveHashStats, def.Stats[j].Id) < 0) continue;
                int raw = j < mod.Values.Count ? mod.Values[j] : def.Stats[j].Min;
                if (raw is <= 0 or > ushort.MaxValue) continue;
                ushort g = (ushort)raw;
                if (_passiveNotes.ContainsKey(g) && (graphs is null || !graphs.Contains(g)))
                    (graphs ??= []).Add(g);
            }
        }
        if (graphs is null) return item;

        string? note = ItemNotes.State(item);
        foreach (ushort g in graphs)
        {
            string entry = _passiveNotes[g];
            int nl = entry.IndexOf('\n');
            string header = nl >= 0 ? entry[..nl] : entry;
            if (!string.IsNullOrEmpty(note) && note.Contains(header, StringComparison.Ordinal))
                continue;
            note = WithLine(note, entry);
        }
        if (ReferenceEquals(note, ItemNotes.State(item))) return item;
        return ItemNotes.With(item, note, WithLine(item.Note, "先祖珠宝：附加的天赋效果详见物品词缀与天赋树。"));
    }

    static Dictionary<ushort, string> BuildPassiveNotes(
        List<ClientRow> passiveRows,
        List<ClientRow> ascendancies,
        Dictionary<ushort, string> parentOf,
        Action<string> log)
    {
        var result = new Dictionary<ushort, string>();
        try
        {
            var statsByRow = new Dictionary<int, string>();
            foreach (var s in ClientTables.TableOrEmpty("Stats"))
                if (s.TextOrNull("Id") is { Length: > 0 } sid)
                    statsByRow[s.Index] = sid;

            var activeSkillNames = new Dictionary<int, string>();
            foreach (var a in ClientTables.TableOrEmpty("ActiveSkills"))
                if (a.TextOrNull("DisplayedName") is { Length: > 0 } aname)
                    activeSkillNames[a.Index] = aname;

            var grantedEffects = new Dictionary<int, (string Id, int? ActiveSkill)>();
            foreach (var ge in ClientTables.TableOrEmpty("GrantedEffects"))
                grantedEffects[ge.Index] = (ge.TextOrNull("Id") ?? "", ge.IntOrNull("ActiveSkill"));

            var grantedPerLevel = new Dictionary<int, (string SkillName, int Level)>();
            foreach (var gl in ClientTables.TableOrEmpty("GrantedEffectsPerLevel"))
            {
                int geRow = gl.Int("GrantedEffect");
                int lvl = gl.Int("Level");
                if (grantedEffects.TryGetValue(geRow, out var ge))
                {
                    string sname = ge.ActiveSkill is int asRow && activeSkillNames.TryGetValue(asRow, out var disp)
                        ? disp : ge.Id;
                    if (!string.IsNullOrWhiteSpace(sname))
                        grantedPerLevel[gl.Index] = (sname, lvl);
                }
            }

            var (singleBlocks, multiBlocks) = LoadStatDescBlocks();

            foreach (var r in passiveRows)
            {
                int graphRaw = r.Int("PassiveSkillGraphId");
                if (graphRaw is <= 0 or > ushort.MaxValue) continue;
                ushort graph = (ushort)graphRaw;
                string name = r.TextOrNull("Name") ?? "";
                if (name.Length == 0 || name.StartsWith("<<", StringComparison.Ordinal)) continue;
                if (r.BoolOrNull("IsJewelSocket") == true || r.BoolOrNull("IsAscendancyStartingNode") == true) continue;

                var statIds = r.Ints("Stats");
                int[] rawVals =
                [
                    r.IntOrNull("Stat1Value") ?? 0,
                    r.IntOrNull("Stat2Value") ?? 0,
                    r.IntOrNull("Stat3Value") ?? 0,
                    r.IntOrNull("Stat4Value") ?? 0,
                    r.IntOrNull("Stat5Value") ?? 0,
                ];

                var nodeStats = new List<(string Id, int Value)>(statIds.Length);
                var statMap = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < statIds.Length; i++)
                {
                    if (!statsByRow.TryGetValue(statIds[i], out string? statId)) continue;
                    int val = i < rawVals.Length ? rawVals[i] : 0;
                    nodeStats.Add((statId, val));
                    statMap.TryAdd(statId, val);
                }

                var lines = new List<string>();
                if (r.IntOrNull("GrantedEffectsPerLevel") is int gepl && grantedPerLevel.TryGetValue(gepl, out var sk))
                    lines.Add($"Grants Level {sk.Level} {sk.SkillName} Skill");

                var consumed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (statId, _) in nodeStats)
                {
                    if (consumed.Contains(statId) || !multiBlocks.TryGetValue(statId, out var candidates)) continue;
                    foreach (var block in candidates)
                    {
                        if (consumed.Overlaps(block.Stats)) continue;
                        var rendered = RenderStatBlock(block, block.Stats.Select(s => statMap.GetValueOrDefault(s, 0)).ToArray());
                        if (rendered is null) continue;
                        foreach (string s in block.Stats)
                            if (statMap.ContainsKey(s)) consumed.Add(s);
                        AddStatLine(lines, rendered);
                        break;
                    }
                }

                foreach (var (statId, val) in nodeStats)
                {
                    if (consumed.Contains(statId)) continue;
                    if (singleBlocks.TryGetValue(statId, out var block))
                    {
                        if (RenderStatBlock(block, [val]) is { } rendered)
                            AddStatLine(lines, rendered);
                    }
                    else if (FallbackAttributeLine(statId, val) is { } attrLine)
                    {
                        AddStatLine(lines, attrLine);
                    }
                }

                if (lines.Count == 0) continue;

                string header = FormatPassiveHeader(r, name, graph, ascendancies, parentOf);
                result[graph] = header + "\n" + string.Join("\n", lines.Select(l => "- " + l));
            }
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or InvalidDataException or FormatException)
        {
            log($"ascendant jewels: passive descriptions skipped ({e.Message})");
        }
        return result;
    }

    static string FormatPassiveHeader(
        ClientRow r,
        string name,
        ushort graph,
        List<ClientRow> ascendancies,
        Dictionary<ushort, string> parentOf)
    {
        if (r.IntOrNull("AscendancyKey") is int key && key >= 0 && key < ascendancies.Count)
        {
            var asc = ascendancies[key];
            string id = r.TextOrNull("Id") ?? "";
            string ascName = asc.TextOrNull("Name") ?? "";
            if (id.StartsWith("AscendancyCustom", StringComparison.Ordinal) && asc.TextOrNull("LeagueName") is { Length: > 0 } league)
                ascName = league;
            if (r.BoolOrNull("IsMultipleChoiceOption") == true && parentOf.TryGetValue(graph, out string? parent))
                return $"[{name} ({ascName} - {parent})]";
            return string.IsNullOrEmpty(ascName) ? $"[{name}]" : $"[{name} ({ascName})]";
        }
        return $"[{name}]";
    }

    static void AddStatLine(List<string> lines, string text)
    {
        string clean = string.Join(' ', text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim())).Trim();
        if (clean.Length > 0 && !lines.Contains(clean, StringComparer.Ordinal))
            lines.Add(clean);
    }

    static (Dictionary<string, StatDescBlock> Single, Dictionary<string, List<StatDescBlock>> Multi) LoadStatDescBlocks()
    {
        var single = new Dictionary<string, StatDescBlock>(StringComparer.Ordinal);
        var multi = new Dictionary<string, List<StatDescBlock>>(StringComparer.Ordinal);

        foreach (var row in ClientTables.TableOrEmpty("stat_descriptions"))
        {
            string? raw = row.TextOrNull("block");
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var lines = raw.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            if (lines.Length < 4 || !lines[0].Equals("description", StringComparison.Ordinal)) continue;

            var hdr = lines[1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (hdr.Length < 2 || !int.TryParse(hdr[0], out int count) || count <= 0 || hdr.Length < 1 + count) continue;

            var stats = new string[count];
            for (int i = 0; i < count; i++) stats[i] = hdr[1 + i];

            if (!int.TryParse(lines[2], out int entryCount) || entryCount <= 0) continue;
            var entries = new List<StatDescEntry>(entryCount);
            for (int i = 3; i < lines.Length && entries.Count < entryCount; i++)
            {
                if (ParseStatDescEntry(lines[i], count) is { } parsed)
                    entries.Add(parsed);
            }
            if (entries.Count == 0) continue;

            var block = new StatDescBlock(stats, entries);
            if (count == 1)
            {
                single.TryAdd(stats[0], block);
            }
            else
            {
                foreach (string s in stats)
                {
                    if (!multi.TryGetValue(s, out var list))
                        multi[s] = list = [];
                    list.Add(block);
                }
            }
        }

        return (single, multi);
    }

    static StatDescEntry? ParseStatDescEntry(string line, int statCount)
    {
        int q1 = line.IndexOf('"');
        if (q1 < 0) return null;
        int q2 = line.IndexOf('"', q1 + 1);
        while (q2 > q1 && line[q2 - 1] == '\\')
            q2 = line.IndexOf('"', q2 + 1);
        if (q2 <= q1) return null;

        var condParts = line[..q1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (condParts.Length < statCount) return null;

        var conds = new StatCond[statCount];
        for (int i = 0; i < statCount; i++)
            conds[i] = ParseStatCond(condParts[i]);

        string template = line[(q1 + 1)..q2].Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\\"", "\"", StringComparison.Ordinal);
        var flags = line[(q2 + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return new StatDescEntry(conds, template, flags);
    }

    static StatCond ParseStatCond(string tok)
    {
        if (tok == "#") return StatCond.Any;
        if (tok == "!0") return new(null, null, NotZero: true);
        int bar = tok.IndexOf('|');
        if (bar >= 0)
        {
            int? min = int.TryParse(tok[..bar], NumberStyles.Integer, CultureInfo.InvariantCulture, out int lo) ? lo : null;
            int? max = int.TryParse(tok[(bar + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hi) ? hi : null;
            return new(min, max, NotZero: false);
        }
        return int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out int exact)
            ? new(exact, exact, NotZero: false)
            : StatCond.Any;
    }

    static string? RenderStatBlock(StatDescBlock block, int[] values)
    {
        foreach (var entry in block.Entries)
        {
            bool match = true;
            for (int i = 0; i < entry.Conds.Length; i++)
            {
                if (!entry.Conds[i].Matches(values[i])) { match = false; break; }
            }
            if (!match) continue;

            double[] transformed = new double[values.Length];
            for (int i = 0; i < values.Length; i++) transformed[i] = values[i];
            int[] decimals = new int[values.Length];
            Array.Fill(decimals, -1);
            ApplyStatTransforms(entry.Flags, transformed, decimals);

            string text = TagMarkupRegex.Replace(entry.Template, "$1");
            text = FormatPlaceholderRegex.Replace(text, m =>
            {
                int idx = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (idx < 0 || idx >= transformed.Length) return m.Value;
                double v = transformed[idx];
                string fmt = m.Groups[2].Value;
                bool signed = fmt.StartsWith('+');
                string body = signed ? fmt[1..] : fmt;
                int dp = decimals[idx];
                string num;
                if (body.Contains(".1f", StringComparison.Ordinal) || dp == 1)
                    num = v.ToString("0.0", CultureInfo.InvariantCulture);
                else if (body.Contains(".2f", StringComparison.Ordinal) || dp == 2)
                    num = v.ToString("0.00", CultureInfo.InvariantCulture);
                else if (dp == 0)
                    num = Math.Round(v).ToString("0", CultureInfo.InvariantCulture);
                else if (body.Contains('f') || Math.Abs(v - Math.Round(v)) >= 1e-6)
                    num = v.ToString("0.##", CultureInfo.InvariantCulture);
                else
                    num = ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture);
                return signed && v >= 0 && !num.StartsWith('-') ? "+" + num : num;
            });
            return text.Trim();
        }
        return null;
    }

    static void ApplyStatTransforms(string[] flags, double[] values, int[] decimals)
    {
        for (int i = 0; i < flags.Length; i++)
        {
            string op = flags[i];
            if (op is "canonical_line" or "canonical_stat" or "reminderstring" || op.StartsWith("ReminderText", StringComparison.Ordinal))
            {
                if (op is "canonical_stat" or "reminderstring" && i + 1 < flags.Length) i++;
                continue;
            }
            if (int.TryParse(op, out _)) continue;
            if (i + 1 >= flags.Length || !int.TryParse(flags[i + 1], out int slot)) continue;
            int idx = slot - 1;
            i++;
            if (idx < 0 || idx >= values.Length) continue;
            values[idx] = op switch
            {
                "negate" => -values[idx],
                "negate_and_double" => -values[idx] * 2.0,
                "double" => values[idx] * 2.0,
                "multiply_by_four" => values[idx] * 4.0,
                "times_twenty" => values[idx] * 20.0,
                "divide_by_ten" or "divide_by_ten_0dp" or "divide_by_ten_1dp" or "deciseconds_to_seconds" or "locations_to_metres" => values[idx] / 10.0,
                "divide_by_one_hundred" or "divide_by_one_hundred_2dp" or "divide_by_one_hundred_2dp_if_required" => values[idx] / 100.0,
                "milliseconds_to_seconds" or "milliseconds_to_seconds_0dp" or "milliseconds_to_seconds_1dp" or "milliseconds_to_seconds_2dp" or "milliseconds_to_seconds_2dp_if_required" => values[idx] / 1000.0,
                "per_minute_to_per_second" or "per_minute_to_per_second_0dp" or "per_minute_to_per_second_1dp" or "per_minute_to_per_second_2dp" or "per_minute_to_per_second_2dp_if_required" => values[idx] / 60.0,
                "multiplicative_damage_modifier" => values[idx] + 100.0,
                "30%_of_value" => values[idx] * 0.3,
                "60%_of_value" => values[idx] * 0.6,
                _ => values[idx],
            };
            if (op.EndsWith("_0dp", StringComparison.Ordinal)) decimals[idx] = 0;
            else if (op.EndsWith("_1dp", StringComparison.Ordinal)) decimals[idx] = 1;
            else if (op.EndsWith("_2dp", StringComparison.Ordinal)) decimals[idx] = 2;
        }
    }

    static string? FallbackAttributeLine(string statId, int val) => val == 0 ? null : statId switch
    {
        "base_strength" => $"+{val} to Strength",
        "base_dexterity" => $"+{val} to Dexterity",
        "base_intelligence" => $"+{val} to Intelligence",
        "base_strength_and_dexterity" => $"+{val} to Strength and Dexterity",
        "base_strength_and_intelligence" => $"+{val} to Strength and Intelligence",
        "base_dexterity_and_intelligence" => $"+{val} to Dexterity and Intelligence",
        "base_all_attributes" => $"+{val} to all Attributes",
        _ => null,
    };
}
