using System.Globalization;
using System.IO.Compression;
using System.Text;
using GameServer.Core;

namespace Necropolis;

/// <summary>
/// Simplified Chinese display data and wording for the server half. All of it is compiled into
/// <c>necropolis.dll</c> (see <see cref="NecropolisZhData"/>); nothing is read from disk at runtime.
/// </summary>
internal static class NecropolisZh
{
    static readonly Lazy<Dictionary<string, string>> BaseNames = new(() => LoadMap(NecropolisZhData.BaseNames));
    static readonly Lazy<Dictionary<string, string>> ModNames = new(() => LoadMap(NecropolisZhData.ModNames));
    static readonly Lazy<Dictionary<string, string>> ClassNames = new(() => LoadMap(NecropolisZhData.ClassNames));
    static readonly Lazy<StatDescriptions> Descriptions = new(LoadDescriptions);

    static Dictionary<string, string> LoadMap(string gzBase64)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in Decompress(gzBase64).Split('\n'))
        {
            int tab = line.IndexOf('\t');
            if (tab <= 0) continue;
            map.TryAdd(line[..tab], line[(tab + 1)..].TrimEnd('\r'));
        }
        return map;
    }

    static string Decompress(string gzBase64)
    {
        byte[] raw = Convert.FromBase64String(gzBase64);
        using var input = new MemoryStream(raw);
        using var gz = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    static StatDescriptions LoadDescriptions() =>
        StatDescriptions.Parse(Decompress(NecropolisZhData.DescriptionBlocks).Split('\n'));

    /// <summary>The Chinese stat descriptions (stat id → wording), parsed into the same model as the English table.</summary>
    public static StatDescriptions StatDescriptions => Descriptions.Value;

    static string? Lookup(Dictionary<string, string> map, string? key) =>
        !string.IsNullOrEmpty(key) && map.TryGetValue(key, out string? value) && value.Length > 0 ? value : null;

    public static string BaseName(ItemCatalog.BaseType? baseType, string? fallback = null)
    {
        if (!NecropolisText.On) return baseType?.Name ?? fallback ?? "";
        return baseType is not null ? Lookup(BaseNames.Value, baseType.Id) ?? baseType.Name : fallback ?? "";
    }

    public static string BaseNameById(string? id, string fallback) => Lookup(BaseNames.Value, id) ?? fallback;

    public static string ModName(string modId, string fallback) => Lookup(ModNames.Value, modId) ?? fallback;

    public static string ItemClass(string rawClass, string fallback) => Lookup(ClassNames.Value, rawClass) ?? fallback;

    public static string CorpseType(string en) => en.ToLowerInvariant() switch
    {
        "undead" => "亡灵",
        "beast" => "野兽",
        "demon" => "恶魔",
        "construct" => "构造体",
        "humanoid" => "人形生物",
        "eldritch" => "邪魔",
        _ => en,
    };

    public static string ArchetypeName(string en) => en.ToLowerInvariant() switch
    {
        "auto" => "自动",
        "helmet" => "头盔",
        "body armour" => "胸甲",
        "gloves" => "手套",
        "boots" => "鞋子",
        "shield" => "盾牌",
        "belt" => "腰带",
        "amulet" => "项链",
        "ring" => "戒指",
        "dagger" => "匕首",
        "rune dagger" => "符文匕首",
        "bow" => "弓",
        "quiver" => "箭袋",
        "one-handed mace" => "单手锤",
        "sceptre" => "短杖",
        "two-handed mace" => "双手锤",
        "one-handed axe" => "单手斧",
        "two-handed axe" => "双手斧",
        "one-handed sword" => "单手剑",
        "two-handed sword" => "双手剑",
        "staff" => "长杖",
        "warstaff" => "战杖",
        "claw" => "爪",
        "wand" => "法杖",
        "perandus" => "普兰德斯",
        "phrecia" => "费西亚",
        "veruso" => "维鲁索",
        "nevalius" => "涅瓦里乌斯",
        "grattus" => "格拉图斯",
        "talisman" => "魔符",
        _ => en,
    };

    public static string UniqueFamily(string en) => en.ToLowerInvariant() switch
    {
        "perandus" => "普兰德斯",
        "phrecia" => "费西亚",
        "veruso" => "维鲁索",
        "nevalius" => "涅瓦里乌斯",
        "grattus" => "格拉图斯",
        _ => en,
    };

    static bool HasUniqueFamily(string en) => en.ToLowerInvariant() is
        "perandus" or "phrecia" or "veruso" or "nevalius" or "grattus";

    static string TagName(string tag) => tag.ToLowerInvariant() switch
    {
        "physical" => "物理",
        "fire" => "火焰",
        "cold" => "冰霜",
        "lightning" => "闪电",
        "chaos" => "混沌",
        "life" => "生命",
        "mana" => "魔力",
        "attack" => "攻击",
        "caster" => "施法",
        "elemental" => "元素",
        "defences" => "防御",
        "critical" => "暴击",
        "speed" => "速度",
        "attribute" => "属性",
        "resistance" => "抗性",
        "gem" => "宝石",
        "minion" => "召唤生物",
        "unique" => "传奇",
        _ => tag,
    };

    /// <summary>The short tag word the server toast/label uses ("Fire", "Def", "Res", "Crit"…) in Chinese.</summary>
    public static string TagNameForShortTag(string modId)
    {
        string combined = modId;
        if (combined.Contains("Cold", StringComparison.OrdinalIgnoreCase)) return "冰霜";
        if (combined.Contains("Fire", StringComparison.OrdinalIgnoreCase)) return "火焰";
        if (combined.Contains("Lightning", StringComparison.OrdinalIgnoreCase)) return "闪电";
        if (combined.Contains("Chaos", StringComparison.OrdinalIgnoreCase)) return "混沌";
        if (combined.Contains("Life", StringComparison.OrdinalIgnoreCase)) return "生命";
        if (combined.Contains("Mana", StringComparison.OrdinalIgnoreCase)) return "魔力";
        if (combined.Contains("Speed", StringComparison.OrdinalIgnoreCase)) return "速度";
        if (combined.Contains("Crit", StringComparison.OrdinalIgnoreCase)) return "暴击";
        if (combined.Contains("Defenc", StringComparison.OrdinalIgnoreCase) || combined.Contains("Defens", StringComparison.OrdinalIgnoreCase)) return "防御";
        if (combined.Contains("Physical", StringComparison.OrdinalIgnoreCase)) return "物理";
        if (combined.Contains("Resist", StringComparison.OrdinalIgnoreCase)) return "抗性";
        if (combined.Contains("Attr", StringComparison.OrdinalIgnoreCase)) return "属性";
        if (combined.Contains("Gem", StringComparison.OrdinalIgnoreCase)) return "宝石";
        if (combined.Contains("Caster", StringComparison.OrdinalIgnoreCase)) return "施法";
        if (combined.Contains("Attack", StringComparison.OrdinalIgnoreCase)) return "攻击";
        if (combined.Contains("Minion", StringComparison.OrdinalIgnoreCase)) return "召唤生物";
        if (combined.Contains("Elemental", StringComparison.OrdinalIgnoreCase)) return "元素";
        return "";
    }

    static string Signed(int value) => value >= 0 ? "+" + value.ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Pick the direction word from the sign so a negative value never reads "increased -20%".</summary>
    static string Direction(int value, string positive, string negative) =>
        value >= 0 ? $"{positive} {value.ToString(CultureInfo.InvariantCulture)}%" : $"{negative} {Math.Abs(value).ToString(CultureInfo.InvariantCulture)}%";

    static string? StatLine(string statId, int value)
    {
        string sv = Signed(value);
        string iv = value.ToString(CultureInfo.InvariantCulture);

        if (statId.Equals("necropolis_mod_condensing_%", StringComparison.OrdinalIgnoreCase))
            return $"所有词缀等阶 {sv}";
        if (statId.Equals("necropolis_exclusive_mod_weight_+%", StringComparison.OrdinalIgnoreCase))
            return $"专属词缀权重 {sv}%";
        if (statId.Equals("necropolis_influence_mod_weight_+%", StringComparison.OrdinalIgnoreCase))
            return $"影响词缀权重 {sv}%";
        if (statId.StartsWith("necropolis_rarer_", StringComparison.OrdinalIgnoreCase) &&
            statId.EndsWith("_mod_+%", StringComparison.OrdinalIgnoreCase))
            return $"{TagName(statId["necropolis_rarer_".Length..^"_mod_+%".Length].Replace('_', ' '))}词缀等阶 {sv}";
        if (statId.StartsWith("necropolis_", StringComparison.OrdinalIgnoreCase) &&
            statId.EndsWith("_mod_weight_+%", StringComparison.OrdinalIgnoreCase))
            return $"{TagName(statId["necropolis_".Length..^"_mod_weight_+%".Length].Replace('_', ' '))}词缀权重{Direction(value, "提高", "降低")}";
        if (statId.StartsWith("necropolis_", StringComparison.OrdinalIgnoreCase) &&
            statId.EndsWith("_mod_condensing_%", StringComparison.OrdinalIgnoreCase))
            return $"{TagName(statId["necropolis_".Length..^"_mod_condensing_%".Length].Replace('_', ' '))}词缀出现率{Direction(value, "降低", "提高")}";

        if (statId.StartsWith("necropolis_adjacent_", StringComparison.OrdinalIgnoreCase) &&
            statId.EndsWith("_corpse_effect_+%", StringComparison.OrdinalIgnoreCase))
            return $"相邻{CorpseType(statId["necropolis_adjacent_".Length..^"_corpse_effect_+%".Length])}灵柩效果{Direction(value, "提高", "降低")}";
        if (statId.StartsWith("necropolis_", StringComparison.OrdinalIgnoreCase) &&
            statId.EndsWith("_corpses_not_consumed_chance_%", StringComparison.OrdinalIgnoreCase))
            return $"{CorpseType(statId["necropolis_".Length..^"_corpses_not_consumed_chance_%".Length])}灵柩不被消耗几率 {sv}%";
        if (statId.StartsWith("necropolis_craft_is_", StringComparison.OrdinalIgnoreCase))
        {
            string key = statId["necropolis_craft_is_".Length..];
            string? name = key switch
            {
                "breach_ring" => "裂隙戒指",
                "stygian_vise" => "深渊腰带",
                "talisman" => "魔符",
                "bone_ring" => "骨环",
                "minion_wand" => "召唤法杖",
                "ritual_armour" => "仪式护甲",
                "ward_armour" => "结界护甲",
                "heist_weapon" => "夺宝奇兵武器",
                "grasping_mail" => "扼杀链甲",
                "sacrificial_garb" => "祭礼束衣",
                "vermillion_ring" => "朱砂之戒",
                "steel_ring" => "合金戒指",
                "opal_ring" => "蛋白石戒指",
                "iolite_ring" => "青石戒指",
                "cerulean_ring" => "天蓝之戒",
                "ring" => "戒指",
                "amulet" => "项链",
                "belt" => "腰带",
                _ => null,
            };
            if (name is not null) return $"工艺基底限定为{name}";
        }
        if (statId.StartsWith("necropolis_base_has_", StringComparison.OrdinalIgnoreCase))
        {
            string attr = statId.Contains("_str_", StringComparison.OrdinalIgnoreCase) ? "力量"
                : statId.Contains("_dex_", StringComparison.OrdinalIgnoreCase) ? "敏捷"
                : statId.Contains("_int_", StringComparison.OrdinalIgnoreCase) ? "智慧"
                : "";
            if (attr.Length > 0)
                return statId.Contains("_has_no_", StringComparison.OrdinalIgnoreCase)
                    ? $"基底不需要{attr}"
                    : $"基底需要{attr}";
        }
        if (statId.StartsWith("necropolis_unique_", StringComparison.OrdinalIgnoreCase))
        {
            // e.g. necropolis_unique_perandus_1 -> known family "perandus"; anything else keeps English.
            string[] parts = statId.Split('_');
            string fam = parts.Length >= 3 ? parts[2] : "";
            if (HasUniqueFamily(fam)) return $"可制作{UniqueFamily(fam)}家族传奇";
        }
        const string linkedPrefix = "necropolis_minimum_linked_sockets_+_up_to_";
        if (statId.StartsWith(linkedPrefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(statId[linkedPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int cap))
        {
            return $"最低连接插槽 {sv}（上限 {cap.ToString(CultureInfo.InvariantCulture)}）";
        }

        switch (statId)
        {
            case "necropolis_item_level_+": return $"物品等级 {sv}";
            case "necropolis_num_explicit_modifiers_+": return $"外延词缀数量 {sv}";
            case "necropolis_quality_+": return $"品质 {sv}%";
            case "necropolis_fracture_chance_%": return $"破裂几率 {sv}%";
            case "necropolis_additional_item_chance_%": return $"额外物品几率 {sv}%";
            case "necropolis_split_crafted_items_chance_%": return $"分裂已制作物品几率 {sv}%";
            case "necropolis_mirror_crafted_items_chance_%": return $"镜像已制作物品几率 {sv}%";
            case "necropolis_prefix_weighting_+%": return $"前缀权重 {sv}%";
            case "necropolis_suffix_weighting_+%": return $"后缀权重 {sv}%";
            case "necropolis_can_roll_exclusive_mods": return "可掷出专属词缀";
            case "necropolis_add_sell_price_implicit": return "附加高额商人售价基底词缀";
            case "necropolis_display_requires_matching_monster": return $"需要 {iv} 个同名怪物灵柩";
            case "necropolis_this_and_adjacent_graves_random_when_buried": return "埋葬时随机化此灵柩及相邻灵柩的工艺效果";
            case "necropolis_random_craft_rare_crafts_more_common": return "用随机词缀替换一条已制作的外延词缀";
            case "necropolis_row_effect_+%": return $"该行灵柩效果{Direction(value, "提高", "降低")}";
            case "necropolis_column_effect_+%": return $"该列灵柩效果{Direction(value, "提高", "降低")}";
            case "necropolis_reroll_links_x_times": return $"重置连接 {iv} 次";
            case "necropolis_reroll_sockets_x_times": return $"重置插槽 {iv} 次";
            case "necropolis_reroll_base_defences_x_times": return $"重置基底防御 {iv} 次";
            case "necropolis_reroll_implicits_x_times": return $"重置基底词缀 {iv} 次";
            case "necropolis_roll_base_x_times_for_highest_level": return $"重掷基底 {iv} 次并取最高等级";
            case "necropolis_num_lucky_explicit_values_rerolls": return $"重置外延词缀数值 {iv} 次（保留最佳）";
            case "necropolis_corrupt_item": return "腐化物品";
            case "necropolis_corrupted_item_implicit_chance_+%": return $"腐化基底词缀几率 {sv}%";
            case "necropolis_add_elder_or_shaper_influence": return "添加塑界者或裂界者影响";
            case "necropolis_add_conqueror_influence": return "添加征服者影响";
        }
        return null;
    }

    /// <summary>Chinese wording for a Necropolis crafting stat, or null when the stat has no reviewed wording.</summary>
    public static string? Humanize(string statId, int value) => StatLine(statId, value);

    public static string? PreviewTierCutHint(string? hint) => hint switch
    {
        null or "" => null,
        "cuts none" => "不剔除任何等阶",
        _ when hint.StartsWith("cuts up to ~T", StringComparison.Ordinal) => FormatGlobalHint(hint),
        _ when hint.StartsWith("cuts up to T", StringComparison.Ordinal) => FormatRangeHint(hint),
        _ => hint,
    };

    static string FormatGlobalHint(string hint)
    {
        // "cuts up to ~T5 / ~20% lowest tiers"
        int slash = hint.IndexOf(" / ~", StringComparison.Ordinal);
        if (slash < 0) return hint;
        int pct = hint.IndexOf('%', slash + 4);
        if (pct < 0) return hint;
        string tier = hint[(hint.IndexOf('T') + 1)..slash];
        string percent = hint[(slash + 4)..pct];
        return $"约剔除至 T{tier} / 最低约 {percent}% 的词缀";
    }

    static string FormatRangeHint(string hint)
    {
        // "cuts up to T1" or "cuts up to T1-T3"
        int t = hint.IndexOf('T');
        if (t < 0) return hint;
        string rest = hint[t..];
        int dash = rest.IndexOf('-');
        return dash > 0 ? $"剔除 {rest[..dash]} 至 {rest[(dash + 1)..]}" : $"最高剔除至 {rest}";
    }
}
