using System.Runtime.CompilerServices;
using GameServer.Core.Protocol.Instance;

public sealed partial class ExcitingItemsMod
{
    const int MaxStatMagnitude = 1_000_000;
    readonly ConditionalWeakTable<Player, object> _boundsChecked = new();

    static int SafeScale(int value, double factor, bool floor = false)
    {
        if (value == 0) return 0;
        if (factor == 1.0) return Math.Clamp(value, -MaxStatMagnitude, MaxStatMagnitude);
        double scaled = floor ? Math.Floor(value * factor) : Math.Round(value * factor, MidpointRounding.AwayFromZero);
        if (!double.IsFinite(scaled)) return value >= 0 ? MaxStatMagnitude : -MaxStatMagnitude;
        if (scaled > MaxStatMagnitude) return MaxStatMagnitude;
        if (scaled < -MaxStatMagnitude) return -MaxStatMagnitude;
        return (int)scaled;
    }

    static bool IsProtectedStat(ModCatalog.Mod? def, int statIndex, string? statName) =>
        (def is not null && IsIndexedMod(def) && statIndex == 0)
        || (statName is not null && PicksSomething(statName));

    static bool IsLocalFlaskPctFloor90(string statName) => statName is
        "local_flask_duration_+%"
        or "local_flask_duration_+%_final"
        or "local_flask_recovery_speed_+%"
        or "local_flask_life_to_recover_+%"
        or "local_flask_mana_to_recover_+%"
        or "local_flask_amount_to_recover_+%"
        or "local_max_charges_+%"
        or "local_charges_added_+%";

    static bool IsLocalRequirementPct(string statName) => statName is
        "local_attribute_requirements_+%"
        or "local_strength_requirement_+%"
        or "local_dexterity_requirement_+%"
        or "local_intelligence_requirement_+%";

    static int ClampStatValue(uint statId, string? statName, int value)
    {
        if (statName is not null && PicksSomething(statName)) return value;
        value = Math.Clamp(value, -MaxStatMagnitude, MaxStatMagnitude);
        if (string.IsNullOrEmpty(statName)) return value;

        if (statName == "local_charges_used_+%" || statName.EndsWith("charges_used_+%", StringComparison.Ordinal))
            return Math.Max(-80, value);
        if (statName == "flasks_%_chance_to_not_consume_charges")
            return Math.Clamp(value, 0, 80);
        if (statName == "local_flask_recovery_amount_%_to_recover_instantly")
            return Math.Clamp(value, 0, 100);
        if (IsLocalFlaskPctFloor90(statName))
            return Math.Max(-90, value);
        if (statName is "local_attack_speed_+%" or "local_critical_strike_chance_+%")
            return Math.Max(-90, value);
        if (statName == "local_physical_damage_+%")
            return Math.Max(-99, value);
        if (statName.StartsWith("local_minimum_added_", StringComparison.Ordinal)
            || statName.StartsWith("local_maximum_added_", StringComparison.Ordinal))
            return Math.Max(0, value);
        if (IsLocalRequirementPct(statName))
            return Math.Max(-100, value);
        if ((statName.EndsWith("_cost_+%", StringComparison.Ordinal)
                || statName.EndsWith("_reservation_+%", StringComparison.Ordinal))
            && !OnEnemies.IsMatch(statName))
            return Math.Max(-90, value);
        if (statName is "base_mana_cost_-%" or "skill_cooldown_-%")
            return Math.Min(90, value);
        if (statName.Contains("damage_taken", StringComparison.Ordinal)
            && (statName.EndsWith("_+%", StringComparison.Ordinal) || statName.EndsWith("_%", StringComparison.Ordinal))
            && !OnEnemies.IsMatch(statName))
            return Math.Max(-80, value);

        return value;
    }

    static Item SanitizeItemBounds(ItemCatalog catalog, ItemCatalog.BaseType? type, Item item, out bool changed)
    {
        changed = false;
        if (item.Mods.Count == 0) return item;

        Dictionary<int, List<int>>? edited = null;

        int GetVal(int modIdx, int statIdx) =>
            edited is not null && edited.TryGetValue(modIdx, out var vals)
                ? vals[statIdx]
                : item.Mods[modIdx].Values[statIdx];

        void SetVal(int modIdx, int statIdx, int value)
        {
            int current = GetVal(modIdx, statIdx);
            if (current == value) return;
            edited ??= new Dictionary<int, List<int>>();
            if (!edited.TryGetValue(modIdx, out var vals))
            {
                vals = [.. item.Mods[modIdx].Values];
                edited[modIdx] = vals;
            }
            vals[statIdx] = value;
        }

        var slots = new List<(int ModIdx, int StatIdx, uint StatId, string? StatName)>();
        for (int m = 0; m < item.Mods.Count; m++)
        {
            var im = item.Mods[m];
            if (catalog.Mods.ByHash(im.Hash) is not { } def) continue;
            int count = Math.Min(im.Values.Count, def.Stats.Count);
            for (int s = 0; s < count; s++)
            {
                uint statId = def.Stats[s].Id;
                string? statName = StatName(statId);
                if (IsProtectedStat(def, s, statName)) continue;
                slots.Add((m, s, statId, statName));
                int clamped = ClampStatValue(statId, statName, GetVal(m, s));
                SetVal(m, s, clamped);
            }
        }

        void EnforceStatSumFloor(Func<uint, string?, bool> match, int minTotal)
        {
            long sum = 0;
            var negatives = new List<(int ModIdx, int StatIdx)>();
            foreach (var (m, s, statId, statName) in slots)
            {
                if (!match(statId, statName)) continue;
                int v = GetVal(m, s);
                sum += v;
                if (v < 0) negatives.Add((m, s));
            }
            if (sum >= minTotal || negatives.Count == 0) return;

            negatives.Sort((a, b) => GetVal(a.ModIdx, a.StatIdx).CompareTo(GetVal(b.ModIdx, b.StatIdx)));
            long deficit = minTotal - sum;
            foreach (var (m, s) in negatives)
            {
                if (deficit <= 0) break;
                int cur = GetVal(m, s);
                if (cur >= 0) continue;
                int add = (int)Math.Min(-(long)cur, deficit);
                SetVal(m, s, cur + add);
                deficit -= add;
            }
        }

        if (type is not null && catalog.FlaskChargesOf(type) is { } flask)
        {
            int minChargesPct = flask.ChargesPerUse <= 0 ? -80
                : flask.ChargesPerUse == 1 ? 0
                : Math.Max(-80, -(int)Math.Floor((1.0 - 1.0 / flask.ChargesPerUse) * 100.0));
            while (minChargesPct < 0 && (int)Math.Floor(flask.ChargesPerUse * (100 + minChargesPct) / 100.0) < 1)
                minChargesPct++;

            EnforceStatSumFloor((id, _) => id == Stat.LocalChargesUsedPlusPct, minChargesPct);
            EnforceStatSumFloor((id, _) => id == Stat.LocalExtraMaxCharges, 1 - Math.Max(1, flask.MaxCharges));
            EnforceStatSumFloor((_, n) => n == "local_flask_duration_+%", -90);
            EnforceStatSumFloor((_, n) => n == "local_flask_duration_+%_final", -90);
            EnforceStatSumFloor((_, n) => n == "local_flask_amount_to_recover_+%", -90);
            EnforceStatSumFloor((_, n) => n == "local_flask_recovery_speed_+%", -90);
            EnforceStatSumFloor((_, n) => n == "local_flask_life_to_recover_+%", -90);
            EnforceStatSumFloor((_, n) => n == "local_flask_mana_to_recover_+%", -90);
            EnforceStatSumFloor((_, n) => n == "local_charges_added_+%", -90);
            EnforceStatSumFloor((_, n) => n == "local_max_charges_+%", -90);
        }

        EnforceStatSumFloor((_, n) => n == "local_attack_speed_+%", -90);
        EnforceStatSumFloor((_, n) => n == "local_critical_strike_chance_+%", -90);
        EnforceStatSumFloor((_, n) => n == "local_physical_damage_+%", -99);
        EnforceStatSumFloor((_, n) => n == "local_attribute_requirements_+%", -100);
        EnforceStatSumFloor((_, n) => n == "local_strength_requirement_+%", -100);
        EnforceStatSumFloor((_, n) => n == "local_dexterity_requirement_+%", -100);
        EnforceStatSumFloor((_, n) => n == "local_intelligence_requirement_+%", -100);

        if (type is not null)
        {
            var defences = catalog.Defences(type);
            var flat = new Dictionary<char, long>
            {
                ['a'] = defences?.ArmourMin ?? 0,
                ['e'] = defences?.EvasionMin ?? 0,
                ['s'] = defences?.EnergyShieldMin ?? 0,
                ['w'] = defences?.WardMin ?? 0,
            };
            var pct = new Dictionary<char, long> { ['a'] = 100, ['e'] = 100, ['s'] = 100, ['w'] = 100 };

            foreach (var (m, s, statId, _) in slots)
            {
                if (LocalDefence(statId) is not { } d) continue;
                int val = GetVal(m, s);
                if (val <= 0) continue;
                var pool = d.Pct ? pct : flat;
                foreach (char kind in d.Kinds) pool[kind] += val;
            }
            foreach (var (m, s, statId, _) in slots)
            {
                if (LocalDefence(statId) is not { } d) continue;
                int val = GetVal(m, s);
                if (val >= 0) continue;
                var pool = d.Pct ? pct : flat;
                long room = d.Kinds.Min(kind => pool[kind]);
                int clamped = (int)Math.Max(val, -Math.Max(0, room));
                SetVal(m, s, clamped);
                foreach (char kind in d.Kinds) pool[kind] += clamped;
            }
        }

        if (edited is null) return item;
        var nextMods = item.Mods.ToList();
        foreach (var (modIdx, vals) in edited)
            nextMods[modIdx] = nextMods[modIdx] with { Values = vals };
        changed = true;
        return item with { Mods = nextMods };
    }

    void SanitizeHeldItems(Player player, byte? onlyRow = null)
    {
        try
        {
            if (onlyRow is null)
            {
                if (_boundsChecked.TryGetValue(player, out _)) return;
                _boundsChecked.AddOrUpdate(player, new object());
            }
            else if (onlyRow == PlayerInventories.Cursor)
            {
                return;
            }

            var catalog = Game.ItemsFor(player);
            var inventory = Game.ItemsOf(player);
            IEnumerable<(byte Row, InventoryItem Item)> held;
            if (onlyRow is byte row)
            {
                held = inventory.Items(row).Select(i => (row, i));
            }
            else
            {
                byte[] scanRows =
                [
                    PlayerInventories.MainInventory,
                    PlayerInventories.Flask,
                    PlayerInventories.ExpandedInventory,
                    PlayerInventories.PassiveJewels,
                ];
                var seen = new HashSet<(byte Row, uint Id)>();
                var list = new List<(byte Row, InventoryItem Item)>();
                foreach (byte r in scanRows)
                    foreach (var entry in inventory.Items(r))
                        if (seen.Add((r, entry.Id))) list.Add((r, entry));
                foreach (var entry in inventory.EquipmentSnapshot())
                    if (seen.Add((entry.Row, entry.Item.Id))) list.Add((entry.Row, entry.Item));
                held = list;
            }

            foreach (var (r, entry) in held.ToList())
            {
                var type = catalog.ByHash(entry.Item.TypeHash);
                var sanitized = SanitizeItemBounds(catalog, type, entry.Item, out bool changed);
                if (!changed) continue;
                Swap(player, r, entry, sanitized, "clamping out-of-bounds item modifiers");
                _log($"bounds: repaired {type?.Name ?? "item"} in row {r}");
            }
        }
        catch (Exception e) { _log($"bounds check failed: {e.Message}"); }
    }
}
