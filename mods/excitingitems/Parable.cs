using GameServer.Core.Protocol.Instance;

// Gemcutter's Parable (content/craftorbs.json; settings: craftOrbs): corrupts a level 20 active skill gem and gives it
// one more gem tag, so supports for that tag apply to it. The tag is kept in the gem's note ("Parable: Projectile");
// the server asks for it through LocalHooks.SkillTypes (a hook of the local build), and the cost through SkillStats.
public sealed partial class ExcitingItemsMod
{
    const string ParableId = "Metadata/Items/Currency/LocalExileGemcuttersParable";

    // A tag the gem shows and the skill types (ActiveSkillType Ids) that open that tag's supports.
    static readonly string[] DefaultParableTags =
    [
        "Projectile: Projectile, ProjectilesFromUser, ProjectileNumber, ProjectileSpeed",
        "AoE: Area",
        "Duration: Duration",
        "Chaining: Chains",
        "Melee: Melee, Multistrikeable",
        "Trap: Trappable",
        "Mine: Mineable",
        "Totem: Totemable",
        "Trigger: Triggerable",
        "Multicast: Multicastable",
        "Cascade: Cascadable",
        
        "Minion: Minion",
        "Physical: Physical", "Fire: Fire", "Cold: Cold", "Lightning: Lightning", "Chaos: Chaos",
    ];

    static readonly System.Text.RegularExpressions.Regex ParableNote = new(@"Parable: ([^\n(]+?) \(");
    Dictionary<string, int>? _skillTypeRows;
    bool _parableHooked;

    static string ParableTagZh(string tag) => tag.ToLowerInvariant() switch
    {
        "projectile" => "投射物",
        "aoe" => "范围效果",
        "duration" => "持续时间",
        "chaining" => "连锁",
        "melee" => "近战",
        "trap" => "陷阱",
        "mine" => "地雷",
        "totem" => "图腾",
        "trigger" => "触发",
        "multicast" => "多重施放",
        "cascade" => "连锁爆裂",
        "minion" => "召唤生物",
        "physical" => "物理",
        "fire" => "火焰",
        "cold" => "冰霜",
        "lightning" => "闪电",
        "chaos" => "混沌",
        _ => tag,
    };

    Dictionary<string, int[]> ParableTags()
    {
        _skillTypeRows ??= GameServer.Core.ClientTables.TableOrNull("ActiveSkillType") is { } table
            ? table.Select((r, i) => (Id: r.Text("Id") ?? "", i)).Where(p => p.Id.Length > 0).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First().i, StringComparer.OrdinalIgnoreCase) : [];
        var result = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in (_choices.CraftOrbs ?? new()).ParableTags is { Length: > 0 } own ? own : DefaultParableTags)
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            int[] rows = [.. line[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(id => _skillTypeRows.TryGetValue(id, out int row) ? row : -1).Where(row => row >= 0)];
            if (rows.Length > 0) result[line[..colon].Trim()] = rows;
        }
        return result;
    }

    /// <summary>Subscribes to GameHooks (or legacy LocalHooks) by name; false when the server has no skill-types hook.</summary>
    bool HookParable(string id)
    {
        var hooks = typeof(Game).Assembly.GetType("GameHooks") ?? typeof(Game).Assembly.GetType("LocalHooks");
        if (hooks?.GetField("SkillTypes")?.GetValue(null) is not GameEvent<Func<Player, Item, IEnumerable<int>?>> types) return _parableHooked = false;
        types.Add(id, (_, gem) => ItemNotes.State(gem) is { Length: > 0 } note && ParableNote.Match(note) is { Success: true } m
            && ParableTags().TryGetValue(m.Groups[1].Value.Trim(), out int[]? rows) ? rows : null);
        if (hooks.GetField("SkillStats")?.GetValue(null) is GameEvent<Action<Player, ushort, int, int, int, Item, Item, Dictionary<uint, int>>> stats)
            stats.Add(id, (_, _, _, _, _, gem, _, own) =>
            {
                if (ItemNotes.State(gem) is not { Length: > 0 } note || !ParableNote.IsMatch(note)) return;
                double factor = 1 + Math.Max(0, (_choices.CraftOrbs ?? new()).ParableCostPercent) / 100.0;
                foreach (uint stat in new[] { Stat.ManaCost, Stat.BaseManaCost, Stat.LifeCost, Stat.BaseLifeCost, Stat.EsCost, Stat.BaseEsCost,
                    Stat.ManaCostPerMinute, Stat.BaseManaCostPerMinute })
                    if (own.TryGetValue(stat, out int cost) && cost > 0) own[stat] = (int)Math.Ceiling(cost * factor);
            });
        return _parableHooked = true;
    }

    Item ParableUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "宝石匠的寓言";
        if (!_parableHooked) { Tell(player, $"{name}：此服务器尚无技能石标签接口（请更新服务器并重新启动）；没有消耗物品。"); return target; }
        var catalog = Game.ItemsFor(player);
        if (catalog.ByHash(target.TypeHash) is not { } type || catalog.Gem(type) is not { IsSupport: false } gem || !target.Components.Contains("SkillGem"))
        { Tell(player, $"{name}：请对主动技能石使用。"); return target; }
        if (target.Corrupted) { Tell(player, $"{name}：不能对已腐化的技能石使用。"); return target; }
        int level = catalog.GemLevel(target);
        if (level < Math.Max(1, c.ParableLevel)) { Tell(player, $"{name}：技能石等级必须为 {c.ParableLevel}（当前为 {level}）。"); return target; }
        // The skill's own types: a tag it already has (every type of it) is not offered.
        int effect = gem.Variants.Count > 0 ? gem.Variants[Math.Clamp((int)target.GemVariant, 0, gem.Variants.Count - 1)].Effect : -1;
        var has = Game.Supports.Of(effect)?.Types.ToHashSet() ?? [];
        var open = ParableTags().Where(t => !t.Value.All(has.Contains)).Select(t => t.Key).ToList();
        if (open.Count == 0) { Tell(player, $"{name}：该技能石已拥有寓言之石可以赋予的所有标签。"); return target; }
        string tag = open[random.Next(open.Count)];
        string line = $"Parable: {tag} (supports for {tag} skills apply; costs {c.ParableCostPercent}% more)";
        string shownTag = ParableTagZh(tag);
        string display = $"寓言：{shownTag}（{shownTag}技能的辅助可作用于该技能石；消耗提高 {c.ParableCostPercent}%）";
        Tell(player, $"{name}：技能石已腐化，现在会被辅助技能视为 {shownTag} 技能；技能石消耗提高 {c.ParableCostPercent}%。");
        return ItemNotes.Append(target, line, display) with
        {
            Corrupted = true, Quality = c.ParableKeepsQuality ? target.Quality : (byte)0,
        };
    }
}
