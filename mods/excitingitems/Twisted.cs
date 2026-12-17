using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

// Blueprint of the Forged & Twisted Replicas + Ink of the Ancestors (content/craftorbs.json, content/twistedmods.json):
//   - Blueprint of the Forged: turns a unique into a Twisted Replica with:
//       1) Whole-item coherent family replacement: if a twist changes an element (Fire/Cold/Lightning/Chaos/Physical) or
//          stat (Dex/Str/Int, Life/Mana/ES, Armour/Evasion/ES/Ward, Attack/Cast/Movement Speed, Charge, Weapon, etc.),
//          ALL other lines on the item containing that same source word/family member are replaced with the same outcome!
//       2) Data-driven EffectRules custom twisted mods (twistedrules.json, Pair A & Pair B) unlocking previously untouchable
//          signature lines such as Original Sin's "Nearby Enemies' Chaos Resistance is 0" & "All Elemental Converted to Chaos",
//          Doryani's Prototype's "Nearby Enemies have Lightning Resistance equal to yours", and 90+ thematic powers!
//       3) 2 special rare unique-specific twisted outcomes for EVERY unique in the game (uniquetwists.json, 2,758 outcomes
//          + runtime thematic fallback for custom/modded uniques), rolled at BlueprintRareTwistChance (default 20%).
//       4) Explicit "X replaced with Y" outcome notes on every Twisted Replica!
//   - Ink of the Ancestors: right-click; a tattooed passive gets its own bonus back beside the tattoo's, plus a small bonus.
public sealed partial class ExcitingItemsMod
{
    const string BlueprintId = "Metadata/Items/Currency/LocalExileForgedBlueprint";
    const string InkId = "Metadata/Items/Currency/LocalExileAncestorInk";
    const string TwistedNote = "Twisted Replica";
    const string FxPrefixA = "LocalExileTwistFxA_";
    const string FxPrefixB = "LocalExileTwistFxB_";

    Dictionary<uint, string>? _statNames;
    Dictionary<uint, string>? _wordTexts;
    IDisposable? _twistedRules;

    string? WordTextOf(uint hash)
    {
        if (_wordTexts is null)
        {
            var map = new Dictionary<uint, string>();
            if (GameServer.Core.ClientTables.TableOrNull("Words") is { } words)
            {
                foreach (var row in words)
                {
                    if (row.IntOrNull("Wordlist") == 6 && row.Text("Text") is { Length: > 0 } text && row.UIntOrNull("HASH32") is uint h)
                        map.TryAdd(h, text);
                }
            }
            _wordTexts = map;
        }
        return _wordTexts.TryGetValue(hash, out var t) ? t : null;
    }

    string DisplayUniqueName(Item item, UniqueCatalog.Definition def)
    {
        if (!string.IsNullOrEmpty(item.CustomName)) return item.CustomName;
        if (item.NameWords.Count > 0 && WordTextOf(item.NameWords[0]) is { Length: > 0 } wordName)
            return wordName;
        return def.Name;
    }

    string StatNameOf(uint id)
    {
        if (_statNames is null)
        {
            if (_statIds is null) HeresyRules();
            _statNames = _statIds!.GroupBy(p => p.Value).ToDictionary(g => g.Key, g => g.First().Key);
        }
        return _statNames.GetValueOrDefault(id, "");
    }

    /// <summary>One twist of a unique's line (twistedmods.json, tools/make_twisted_mods.py): the modifier it becomes,
    /// its "X replaced with Y" label, fixed values per stat (null keeps the line's own roll), whether the server's code
    /// names its stats, and optional coherent family-swap metadata (Family, From, To).</summary>
    sealed record TwistEntry(string Mod, string Label, int?[][]? Values, bool Known,
        string? Family = null, string? From = null, string? To = null);

    /// <summary>One of a unique's special rare twisted outcomes (uniquetwists.json). Supports per-outcome rarity
    /// <see cref="Weight"/> (higher = more common, default 100) and either custom FX IDs (<see cref="FxA"/>/<see cref="FxB"/>)
    /// or real Mods.dat IDs (<see cref="ReplaceWithMod"/>/<see cref="ReplaceWithMod2"/>) such as another unique's mod.</summary>
    sealed record UniqueSpecialTwist(string Title, string Outcome, string? ReplaceMod, string? ReplaceMod2,
        string FxA, string? FxB, string? Family, string? From, string? To,
        double Weight = 100.0, string? ReplaceWithMod = null, string? ReplaceWithMod2 = null);

    Dictionary<string, TwistEntry[]>? _twists;
    Dictionary<string, UniqueSpecialTwist[]>? _uniqueTwists;
    Dictionary<string, (int Min, int Max, string Text)>? _fxMeta;

    void LoadTwistedRules(IModContext mod)
    {
        _twistedRules?.Dispose();
        _twistedRules = null;
        _twists = null;
        _uniqueTwists = null;
        _fxMeta = new(StringComparer.Ordinal);
        string file = Path.Combine(mod.Folder, "twistedrules.json");
        if (!File.Exists(file)) return;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(file))!;
            var rules = new List<object>();
            var entries = (root["entries"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            foreach (var n in entries)
            {
                string fx = (string)n["fx"]!;
                string slot = (string)n["slot"]!;
                string modId = (string)n["mod"]!;
                string text = (string)n["text"]!;
                int min = (int)n["min"]!;
                int max = (int)n["max"]!;
                if (slot == "a") _fxMeta[fx] = (min, max, text);
                if (Program.Items.Mods.ById(modId) is null) continue;
                string J(JsonNode? x) => x?.ToJsonString() ?? "{}";
                int part = 0;
                foreach (var rule in (n["rules"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    rules.Add(Engine.NewRule("excitingitems_twist_" + (string)n["id"]! + (part++ == 0 ? "" : "_" + part),
                        text.Replace("{0}", "#"),
                        [((string?)rule["source"] ?? "item", (string)rule["key"]!)],
                        [.. (rule["when"] as JsonArray ?? []).Select(w => ((string)w!["trigger"]!, J(w["args"])))],
                        [.. (rule["if"] as JsonArray ?? []).Select(i => ((int)i!["group"]!, (string)i["condition"]!, (bool)i["negate"]!, J(i["args"])))],
                        [.. (rule["do"] as JsonArray ?? []).Select(d => ((string)d!["action"]!, J(d["args"]), (string)d["target"]!, J(d["targetArgs"]),
                            J(d["value"]), d["timers"]?.ToJsonString() ?? "[]"))]));
                }
            }
            if (rules.Count > 0)
            {
                _twistedRules = Engine.Add(rules);
                mod.Log($"Twisted Replicas: {_fxMeta.Count} data-driven signature effects ({rules.Count} effect rules active)");
            }
            else if (entries.Count > 0)
            {
                mod.Log("Twisted Replicas: data-driven FX rows not yet in client.db (run content-patch apply for full FX rules)");
            }
        }
        catch (Exception e)
        {
            _twistedRules?.Dispose();
            _twistedRules = null;
            mod.Log($"Twisted Replicas rules skipped: {e.Message}");
        }
    }

    Dictionary<string, TwistEntry[]> Twists()
    {
        if (_twists is not null) return _twists;
        var map = new Dictionary<string, TwistEntry[]>(StringComparer.Ordinal);
        string file = Path.Combine(_folder, "twistedmods.json");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var line in doc.RootElement.EnumerateObject())
                map[line.Name] = [.. line.Value.EnumerateArray().Select(e => new TwistEntry(
                    e[0].GetString()!,
                    e[1].GetString()!,
                    e[2].ValueKind == JsonValueKind.Array
                        ? [.. e[2].EnumerateArray().Select(v => new int?[] { v[0].ValueKind == JsonValueKind.Number ? v[0].GetInt32() : null, v[1].ValueKind == JsonValueKind.Number ? v[1].GetInt32() : null })]
                        : null,
                    e.GetArrayLength() > 3 && e[3].ValueKind == JsonValueKind.Number && e[3].GetInt32() == 1,
                    e.GetArrayLength() > 4 && e[4].ValueKind == JsonValueKind.String ? e[4].GetString() : null,
                    e.GetArrayLength() > 5 && e[5].ValueKind == JsonValueKind.String ? e[5].GetString() : null,
                    e.GetArrayLength() > 6 && e[6].ValueKind == JsonValueKind.String ? e[6].GetString() : null))];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { _log($"twistedmods.json not read: {e.Message}"); }
        return _twists = map;
    }

    Dictionary<string, UniqueSpecialTwist[]> UniqueTwists()
    {
        if (_uniqueTwists is not null) return _uniqueTwists;
        var map = new Dictionary<string, UniqueSpecialTwist[]>(StringComparer.OrdinalIgnoreCase);
        string file = Path.Combine(_folder, "uniquetwists.json");
        if (!File.Exists(file)) return _uniqueTwists = map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var list = new List<UniqueSpecialTwist>();
                foreach (var o in prop.Value.EnumerateArray())
                {
                    string Str(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                    string? Opt(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                    double WeightOf(string k, double def) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double dv) ? dv : def;
                    list.Add(new(Str("title"), Str("outcome"), Opt("replaceMod"), Opt("replaceMod2"), Str("fxA"), Opt("fxB"), Opt("family"), Opt("from"), Opt("to"),
                        Math.Max(0.0, WeightOf("weight", 100.0)), Opt("replaceWithMod"), Opt("replaceWithMod2")));
                }
                if (list.Count > 0) map[prop.Name] = [.. list];
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { _log($"uniquetwists.json not read: {e.Message}"); }
        return _uniqueTwists = map;
    }

    /// <summary>How many twists a Blueprint makes: the first percent always rolls, then each next one while they keep
    /// hitting; the last percent repeats ("100,30,10,1": one, 30% a second, 10% a third, 1% a fourth, 1% each after).</summary>
    static int TwistCount(string chances, Random random, int cap)
    {
        var list = chances.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(s => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 100) : 0).ToList();
        if (list.Count == 0) list.Add(100);
        int n = 0;
        while (n < cap && random.NextDouble() * 100 < list[Math.Min(n, list.Count - 1)]) n++;
        return n;
    }

    static readonly string[] SynergyWords = ["fire", "cold", "lightning", "chaos", "physical", "minion", "curse", "critical", "bleed", "poison", "totem", "trap", "mine",
        "aura", "flask", "block", "life", "energy_shield", "mana", "attack", "spell", "projectile", "melee", "charge", "ailment", "ignite", "shock", "freeze", "leech", "regeneration"];

    static (int Min, int Max) Wider((int Min, int Max) range, int percent, uint? statId = null)
    {
        if (Math.Abs(range.Min) <= 1 && Math.Abs(range.Max) <= 1) return range;   // a flag
        int low = Math.Min(range.Min, range.Max), high = Math.Max(range.Min, range.Max);
        double wLow = Math.Floor(low - Math.Abs(low) * (double)percent / 100.0);
        double wHigh = Math.Ceiling(high + Math.Abs(high) * (double)percent / 100.0);
        int cLow = double.IsFinite(wLow) ? (int)Math.Clamp(wLow, -MaxStatMagnitude, MaxStatMagnitude) : -MaxStatMagnitude;
        int cHigh = double.IsFinite(wHigh) ? (int)Math.Clamp(wHigh, -MaxStatMagnitude, MaxStatMagnitude) : MaxStatMagnitude;
        if (statId is uint sid && StatName(sid) is { } sn)
        {
            cLow = ClampStatValue(sid, sn, cLow);
            cHigh = ClampStatValue(sid, sn, cHigh);
        }
        return cLow <= cHigh ? (cLow, cHigh) : (cHigh, cLow);
    }

    /// <summary>Resolves an FX mod ID to Pair A (first custom FX line on the item) or Pair B (second custom FX line on
    /// the same item), so two data-driven signature mods (like Original Sin's conversion + zero-resistance) coexist
    /// cleanly on one Twisted Replica without stat collision.</summary>
    static ModCatalog.Mod? ResolveFxSlotMod(ModCatalog mods, string modId, ref bool usedA, ref bool usedB)
    {
        if (!modId.StartsWith(FxPrefixA, StringComparison.Ordinal) && !modId.StartsWith(FxPrefixB, StringComparison.Ordinal))
            return mods.ById(modId);
        string fxKey = modId.StartsWith(FxPrefixA, StringComparison.Ordinal) ? modId[FxPrefixA.Length..] : modId[FxPrefixB.Length..];
        if (!usedA && mods.ById(FxPrefixA + fxKey) is { } mA) { usedA = true; return mA; }
        if (!usedB && mods.ById(FxPrefixB + fxKey) is { } mB) { usedB = true; return mB; }
        return null;
    }

    /// <summary>Synthesizes 2 thematic fallback rare outcomes if a custom/modded unique is not in uniquetwists.json.</summary>
    static UniqueSpecialTwist[] FallbackSpecialTwists(UniqueCatalog.Definition def)
    {
        string firstMod = def.Mods.Length > 0 ? def.Mods[0] : "";
        string lastMod = def.Mods.Length > 1 ? def.Mods[^1] : firstMod;
        return
        [
            new($"Ascended {def.Name}", "Primary Modifier replaced with 12-22% Chance to Deal Double Damage", firstMod, null, "overclock_double_damage", null, null, null, null),
            new($"Perfected {def.Name}", "Secondary Modifier replaced with +2-4% to all Maximum Elemental Resistances", lastMod, null, "overclock_all_max_res", null, null, null, null),
        ];
    }

    /// <summary>Core Twisted Replica forge shared by Blueprint of the Forged, Grand Heist Curio Display Cases, and
    /// <c>/exciting twisted</c>. Returns null if the target cannot be forged.</summary>
    Item? TryForgeTwistedReplica(Player player, Item target, Random random, CraftOrbChoices c,
        out string summary, out string? rareTitle, int? forceRareIndex = null, bool allowEmptyMods = true)
    {
        summary = "";
        rareTitle = null;
        var catalog = Game.ItemsFor(player);
        var mods = catalog.Mods;
        var uniques = Game.UniquesFor(player);
        if (catalog.ByHash(target.TypeHash) is not { } type) return null;

        var carried = target.Mods.Where(m => m.Section == ModSection.Explicit).Select(m => m.Hash).ToHashSet();
        var definition = uniques.All.FirstOrDefault(d => catalog.Find(d.BaseTypeId)?.Hash == target.TypeHash
                && uniques.NameWord(d) is uint w && target.NameWords.Contains(w))
            ?? uniques.All.Where(d => catalog.Find(d.BaseTypeId)?.Hash == target.TypeHash)
                .OrderByDescending(d => d.Mods.Count(id => mods.ById(id) is { } m && carried.Contains(m.Hash)))
                .ThenBy(d => Math.Abs(d.Mods.Length - carried.Count)).FirstOrDefault();
        if (definition is null || (!allowEmptyMods && definition.Mods.Length == 0)) return null;

        var twists = Twists();
        var lines = definition.Mods.Select(id => mods.ById(id)).ToList();
        var options = new Dictionary<int, List<TwistEntry>>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i] is not { Stats.Count: > 0 } line) continue;
            string key = string.Join(",", line.Stats.Select(s => StatNameOf(s.Id)));
            if (!twists.TryGetValue(key, out var all)) continue;
            var usable = all.Where(e => (c.BlueprintUntested || e.Known) && mods.ById(e.Mod) is { } m && !definition.Mods.Contains(m.Id)).ToList();
            if (usable.Count > 0) options[i] = usable;
        }

        // Helper: propagate any coherent (Family, From -> To) swap across ALL other lines on this unique!
        void PropagateFamily(Dictionary<int, TwistEntry> chosenMap, string? family, string? from, string? to)
        {
            if (string.IsNullOrEmpty(family) || string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) return;
            foreach (var (idx, list) in options)
            {
                if (chosenMap.ContainsKey(idx)) continue;
                var match = list.FirstOrDefault(e =>
                    string.Equals(e.Family, family, StringComparison.Ordinal)
                    && string.Equals(e.From, from, StringComparison.Ordinal)
                    && string.Equals(e.To, to, StringComparison.Ordinal));
                if (match is not null) chosenMap[idx] = match;
            }
        }

        // Preserve any fractured explicit mods on target (never overwrite or remove them!)
        var targetExplicits = target.Mods.Where(m => m.Section == ModSection.Explicit).ToList();
        int keepFracturedCount = Math.Clamp((int)target.FracturedCount, 0, targetExplicits.Count);
        var targetFractured = targetExplicits.Take(keepFracturedCount).ToList();
        var fracturedHashes = targetFractured.Select(m => m.Hash).ToHashSet();

        var ids = new List<string>();
        var ranges = new List<UniqueCatalog.RollRange>();
        var untouchedHashes = new HashSet<uint>();
        bool usedFxA = false, usedFxB = false;

        void Take(ModCatalog.Mod mod, UniqueCatalog.RollRange[]? own, ModCatalog.Mod? from = null, int?[][]? values = null, bool isFxPair = false, bool widened = false)
        {
            if (ids.Contains(mod.Id)) return;
            ids.Add(mod.Id);
            if (!widened) untouchedHashes.Add(mod.Hash);
            var source = from ?? mod;
            for (int s = 0; s < mod.Stats.Count; s++)
            {
                // For Pair A/B FX mods, stat 0 is the fixed index (never widen!), stat 1 is the roll value (widen cleanly!).
                if (isFxPair && s == 0)
                {
                    ranges.Add(new UniqueCatalog.RollRange(mod.Id, 0, mod.Stats[0].Min, mod.Stats[0].Max));
                    continue;
                }
                (int, int) range;
                if (values is not null && s < values.Length && values[s][0] is int low && values[s][1] is int high) range = (low, high);
                else if (isFxPair)
                {
                    range = (mod.Stats[s].Min, mod.Stats[s].Max);
                }
                else
                {
                    var had = own?.FirstOrDefault(r => r.Mod == source.Id && r.Stat == s && !r.Implicit);
                    range = had is not null ? (had.Min, had.Max) : s < source.Stats.Count ? (source.Stats[s].Min, source.Stats[s].Max) : (mod.Stats[s].Min, mod.Stats[s].Max);
                }
                if (widened && c.BlueprintWiderPercent > 0)
                    range = Wider(range, c.BlueprintWiderPercent, mod.Stats[s].Id);
                ranges.Add(new UniqueCatalog.RollRange(mod.Id, s, range.Item1, range.Item2));
            }
        }

        // ---- Check for one of this unique's Special Rare Twisted Outcomes (including its rarest curated borrowed-unique chase outcome!) ----
        bool rollRare = forceRareIndex is not null
            || (c.BlueprintRareTwistChance > 0 && random.NextDouble() * 100 < c.BlueprintRareTwistChance)
            || options.Count == 0; // Uniques with no standard stat-swap lines (e.g., Tabula Rasa, Original Sin) always roll a curated outcome!

        UniqueSpecialTwist? pickedRare = null;
        if (rollRare)
        {
            var specials = UniqueTwists().TryGetValue(definition.Name, out var found) && found.Length > 0
                ? found
                : FallbackSpecialTwists(definition);
            bool CanResolvePrimary(UniqueSpecialTwist s) =>
                (!string.IsNullOrEmpty(s.ReplaceWithMod) && mods.ById(s.ReplaceWithMod) is not null)
                || (!string.IsNullOrEmpty(s.FxA) && mods.ById(FxPrefixA + s.FxA) is not null);
            if (forceRareIndex is int fi)
            {
                var cand = specials[Math.Clamp(fi, 0, specials.Length - 1)];
                if (CanResolvePrimary(cand)) pickedRare = cand;
            }
            else
            {
                var eligible = specials.Where(s => s.Weight > 0 && CanResolvePrimary(s)).ToList();
                double totalW = eligible.Sum(s => s.Weight);
                if (totalW > 0)
                {
                    double draw = random.NextDouble() * totalW;
                    foreach (var cand in eligible)
                        if ((draw -= cand.Weight) <= 0) { pickedRare = cand; break; }
                    pickedRare ??= eligible[^1];
                }
            }
        }

        var outcomeLines = new List<string>();
        var chosen = new Dictionary<int, TwistEntry>();

        if (pickedRare is not null)
        {
            rareTitle = pickedRare.Title;
            // Coherent whole-item family shift if the rare outcome shifts an element/stat/pool/defence/speed!
            if (!string.IsNullOrEmpty(pickedRare.Family))
                PropagateFamily(chosen, pickedRare.Family, pickedRare.From, pickedRare.To);

            int rep1Idx = !string.IsNullOrEmpty(pickedRare.ReplaceMod)
                ? Array.FindIndex(definition.Mods, m => m.Equals(pickedRare.ReplaceMod, StringComparison.OrdinalIgnoreCase))
                : -1;
            int rep2Idx = !string.IsNullOrEmpty(pickedRare.ReplaceMod2)
                ? Array.FindIndex(definition.Mods, m => m.Equals(pickedRare.ReplaceMod2, StringComparison.OrdinalIgnoreCase))
                : -1;

            bool modAIsFx = string.IsNullOrEmpty(pickedRare.ReplaceWithMod);
            var modA = !modAIsFx
                ? mods.ById(pickedRare.ReplaceWithMod!)
                : (!string.IsNullOrEmpty(pickedRare.FxA) ? ResolveFxSlotMod(mods, FxPrefixA + pickedRare.FxA, ref usedFxA, ref usedFxB) : null);
            bool modBIsFx = string.IsNullOrEmpty(pickedRare.ReplaceWithMod2);
            var modB = !modBIsFx
                ? mods.ById(pickedRare.ReplaceWithMod2!)
                : (!string.IsNullOrEmpty(pickedRare.FxB) ? ResolveFxSlotMod(mods, FxPrefixB + pickedRare.FxB, ref usedFxA, ref usedFxB) : null);

            bool placedA = false, placedB = false;
            for (int i = 0; i < definition.Mods.Length; i++)
            {
                bool lineFractured = lines[i] is { } lf && fracturedHashes.Contains(lf.Hash);
                if (i == rep1Idx && modA is not null && !lineFractured)
                {
                    Take(modA, null, isFxPair: modAIsFx, widened: true);
                    placedA = true;
                    continue;
                }
                if (i == rep2Idx && modB is not null && !lineFractured)
                {
                    Take(modB, null, isFxPair: modBIsFx, widened: true);
                    placedB = true;
                    continue;
                }
                if (lines[i] is not { Stats.Count: > 0 } line) { ids.Add(definition.Mods[i]); continue; }
                if (!lineFractured && chosen.TryGetValue(i, out var twist))
                {
                    var resolved = ResolveFxSlotMod(mods, twist.Mod, ref usedFxA, ref usedFxB);
                    if (resolved is not null)
                    {
                        bool isFx = resolved.Id.StartsWith(FxPrefixA, StringComparison.Ordinal) || resolved.Id.StartsWith(FxPrefixB, StringComparison.Ordinal);
                        Take(resolved, definition.Ranges, line, twist.Values, isFxPair: isFx, widened: true);
                        continue;
                    }
                }
                Take(line, definition.Ranges, widened: false);
            }
            if (!placedA && modA is not null) Take(modA, null, isFxPair: modAIsFx, widened: true);
            if (!placedB && modB is not null) Take(modB, null, isFxPair: modBIsFx, widened: true);
            outcomeLines.Add(pickedRare.Outcome);
        }
        else
        {
            // Normal twisted forge with whole-item family cohesion!
            // Random uncurated borrowing is disabled by default (BlueprintBorrowChance == 0);
            // curated borrowed unique mods live in uniquetwists.json as each unique's rarest weighted chase outcome.
            var borrowed = new List<(string Unique, ModCatalog.Mod Mod, int Score)>();
            if (c.BlueprintBorrowChance > 0)
            {
                var theme = lines.Where(m => m is not null).SelectMany(m => m!.Stats.Select(s => StatNameOf(s.Id)))
                    .SelectMany(n => SynergyWords.Where(w => n.Contains(w, StringComparison.Ordinal))).ToHashSet();
                var families = lines.Where(m => m is not null).SelectMany(m => m!.Families).ToHashSet();
                borrowed = uniques.All.Where(d => d.Name != definition.Name && catalog.Find(d.BaseTypeId)?.Class == type.Class)
                    .SelectMany(d => d.Mods.Select(mid => (Unique: d.Name, Mod: mods.ById(mid))))
                    .Where(p => p.Mod is { Stats.Count: > 0 } && !definition.Mods.Contains(p.Mod.Id) && !p.Mod.Families.Any(families.Contains)
                        && (p.Mod.Stats.Count >= 2 || p.Mod.Stats.All(s => s.Min == s.Max)))
                    .GroupBy(p => p.Mod!.Id).Select(g => g.First())
                    .Select(p => (p.Unique, Mod: p.Mod!, Score: p.Mod!.Stats.Select(s => StatNameOf(s.Id)).SelectMany(n => SynergyWords.Where(w => n.Contains(w, StringComparison.Ordinal))).Distinct().Count(theme.Contains)))
                    .OrderByDescending(p => p.Score).ThenBy(p => p.Mod.Id, StringComparer.Ordinal).Take(Math.Max(1, c.BlueprintBorrowPool)).ToList();
            }

            int count = TwistCount(c.BlueprintChances, random, options.Count + (c.BlueprintBorrowChance > 0 ? borrowed.Count : 0));
            var gained = new List<(string Unique, ModCatalog.Mod Mod)>();
            var seenLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int n = 0; n < count; n++)
            {
                var open = options.Keys.Where(k => !chosen.ContainsKey(k)).ToList();
                bool borrow = c.BlueprintBorrowChance > 0 && borrowed.Count > 0 && (open.Count == 0 || random.NextDouble() * 100 < c.BlueprintBorrowChance);
                if (borrow)
                {
                    var pick = borrowed[random.Next(borrowed.Count)];
                    borrowed.Remove(pick);
                    gained.Add((pick.Unique, pick.Mod));
                }
                else if (open.Count > 0)
                {
                    int at = open[random.Next(open.Count)];
                    var picked = options[at][random.Next(options[at].Count)];
                    chosen[at] = picked;
                    if (seenLabels.Add(picked.Label)) outcomeLines.Add(picked.Label);
                    // Whole-item cohesion: replace ALL other instances of that element/stat/word on this item!
                    PropagateFamily(chosen, picked.Family, picked.From, picked.To);
                }
            }

            if (chosen.Count == 0 && gained.Count == 0) return null;

            for (int i = 0; i < definition.Mods.Length; i++)
            {
                if (lines[i] is not { Stats.Count: > 0 } line) { ids.Add(definition.Mods[i]); continue; }
                if (!fracturedHashes.Contains(line.Hash) && chosen.TryGetValue(i, out var twist))
                {
                    var resolved = ResolveFxSlotMod(mods, twist.Mod, ref usedFxA, ref usedFxB);
                    if (resolved is not null)
                    {
                        bool isFx = resolved.Id.StartsWith(FxPrefixA, StringComparison.Ordinal) || resolved.Id.StartsWith(FxPrefixB, StringComparison.Ordinal);
                        Take(resolved, definition.Ranges, line, twist.Values, isFxPair: isFx, widened: true);
                        continue;
                    }
                }
                Take(line, definition.Ranges, widened: false);
            }
            foreach (var (srcUnique, mod) in gained)
            {
                Take(mod, null, widened: true);
                string statHint = mod.Stats.Count > 0
                    ? string.Join(" ", StatNameOf(mod.Stats[0].Id).Replace("_+%", "").Replace("_%", "").Replace("_+", "").Split('_').Where(w => w.Length > 0).Take(4).Select(w => char.ToUpperInvariant(w[0]) + w[1..]))
                    : mod.Id;
                outcomeLines.Add($"Latent Line replaced with {statHint} (from {srcUnique})");
            }
        }

        if (ids.Count == 0) return null;
        Item? made;
        try
        {
            made = uniques.Create(definition with
            {
                Mods = [.. ids],
                Ranges = [.. ranges, .. (definition.Ranges ?? []).Where(r => r.Implicit)],
                Variants = null,
                CreationVariant = null,
            }, random);
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            _log($"blueprint: {definition.Name}: {e.Message}");
            return null;
        }
        if (made is null) return null;

        string displayName = DisplayUniqueName(made, definition);
        string outcomeText = string.Join("; ", outcomeLines.Distinct(StringComparer.OrdinalIgnoreCase));
        summary = rareTitle is not null
            ? $"[Rare Twist: {rareTitle}] {outcomeText}"
            : outcomeText;
        string widerTag = c.BlueprintWiderPercent > 0 ? $" (twisted ranges +{c.BlueprintWiderPercent}% wider)" : "";
        string noteLine = rareTitle is not null
            ? $"{TwistedNote} of {displayName} [Rare: {rareTitle}]: {outcomeText}{widerTag}"
            : $"{TwistedNote} of {displayName}: {outcomeText}{widerTag}";

        // Splice twisted explicits onto target so ALL existing Exciting / crafting traits stay intact:
        // - Borrowed unique implicits, custom implicits, Vaal/Defiled/Enshrinement implicits (target's ModSection.Implicit)
        // - Enchants (Exciting marker, Lab enchants, anoints) and Scourge/Krangle/Crucible mods
        // - Fractured explicit mods (kept at front of ModSection.Explicit with FracturedCount intact)
        // - Extra explicit mods added by ExtraModifier / Radiant Orb (not in definition.Mods)
        // - Empowered rolls on any untouched original explicit mod (kept verbatim from target!)
        var defModHashes = definition.Mods.Select(mid => mods.ById(mid)?.Hash ?? 0u).Where(h => h != 0u).ToHashSet();
        var targetNonFracturedExplicits = targetExplicits.Skip(keepFracturedCount).ToList();
        var targetUntouchedByHash = new Dictionary<uint, ItemMod>();
        var targetExtraExplicits = new List<ItemMod>();
        foreach (var em in targetNonFracturedExplicits)
        {
            if (defModHashes.Contains(em.Hash)) targetUntouchedByHash.TryAdd(em.Hash, em);
            else targetExtraExplicits.Add(em);
        }

        var finalMods = new List<ItemMod>();
        bool targetHasImplicits = target.Mods.Any(m => m.Section == ModSection.Implicit);
        foreach (var m in target.Mods)
            if (m.Section != ModSection.Explicit)
                finalMods.Add(m);
        if (!targetHasImplicits)
            foreach (var m in made.Mods)
                if (m.Section == ModSection.Implicit)
                    finalMods.Add(m);

        // 1. Fractured explicits first (client reads the first FracturedCount explicits as fractured!)
        finalMods.AddRange(targetFractured);
        // 2. Twisted & untouched explicits (untouched lines preserve target's exact values, including Empowered rolls!)
        foreach (var m in made.Mods.Where(m => m.Section == ModSection.Explicit))
        {
            if (fracturedHashes.Contains(m.Hash)) continue;
            if (untouchedHashes.Contains(m.Hash) && targetUntouchedByHash.TryGetValue(m.Hash, out var existing))
                finalMods.Add(existing);
            else
                finalMods.Add(m);
        }
        // 3. Extra unfractured explicits already on target (e.g. extra rare affixes from Radiant Orb on an already-fractured unique)
        foreach (var em in targetExtraExplicits)
            if (finalMods.All(x => x.Section != ModSection.Explicit || x.Hash != em.Hash))
                finalMods.Add(em);

        var look = Enum.TryParse<ItemInfluence>(c.BlueprintLook, true, out var influence) ? influence : ItemInfluence.None;
        var result = target with
        {
            Influences = target.Influences | look,
            RelicStyle = look == ItemInfluence.None ? FoilStyle(c.BlueprintLook) ?? target.RelicStyle : target.RelicStyle,
            Identified = true,
            FracturedCount = (byte)targetFractured.Count,
            Mods = finalMods,
            Note = WithLine(target.Note, noteLine),
        };
        return SanitizeItemBounds(catalog, catalog.ByHash(result.TypeHash), result, out _);
    }

    Item BlueprintUse(Player player, Item target, Random random, CraftOrbChoices c)
    {
        const string name = "Blueprint of the Forged";
        if (target.Rarity != ItemRarity.Unique || (!c.AnyItem && (target.Corrupted || target.Mirrored)))
        { Tell(player, $"{name}: use it on a unique{(c.AnyItem ? "" : " that is not corrupted or mirrored")}."); return target; }
        if (target.Note?.Contains(TwistedNote, StringComparison.Ordinal) == true) { Tell(player, $"{name}: that is a Twisted Replica already."); return target; }

        var made = TryForgeTwistedReplica(player, target, random, c, out string summary, out _);
        if (made is null)
        {
            Tell(player, $"{name}: the forge could not twist that unique; nothing was spent.");
            return target;
        }
        Tell(player, $"{name}: forged into a Twisted Replica — {summary}; twisted ranges +{c.BlueprintWiderPercent}% wider.");
        return made;
    }

    /// <summary>The RelicItemEffectVariations row of a look: "twisted" (our own foil, the game's unused sickly green into
    /// purple gradient, content/twistedfoil.json; the Amethyst foil where the game data lacks it), a foil's name as the
    /// game shows it (Amethyst, Verdant, Ruby, Cobalt, Sunset, Aureate, Celestial Quartz ...), or null for none.</summary>
    static byte? FoilStyle(string look)
    {
        if (GameServer.Core.ClientTables.TableOrNull("RelicItemEffectVariations") is not { } table) return null;
        int Row(Func<string, string, bool> match)
        {
            int i = 0;
            foreach (var row in table) { if (match(row.Text("Id") ?? "", row.Text("Description") ?? "")) return i; i++; }
            return -1;
        }
        int at = look.Equals("twisted", StringComparison.OrdinalIgnoreCase)
            ? Row((id, _) => id == "LocalExileTwisted") is var own and >= 0 ? own : Row((id, _) => id == "TealPurple")
            : Row((_, name) => name.Length > 0 && name.Equals(look, StringComparison.OrdinalIgnoreCase));
        return at is >= 0 and <= 255 ? (byte)at : null;
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, object> _foilChecked = new();

    /// <summary>Twisted Replicas wear the look the settings give: in the inventory and equipment once per player after
    /// loading (AreaTick), and in any inventory an item moves into (InventoryChanged).</summary>
    void FoilKeep(Player player, IEnumerable<byte>? rows = null)
    {
        try
        {
            var c = _choices.CraftOrbs ?? new();
            if (Enum.TryParse<ItemInfluence>(c.BlueprintLook, true, out _) || FoilStyle(c.BlueprintLook) is not byte look) return;
            if (rows is null)
            {
                if (_foilChecked.TryGetValue(player, out _)) return;
                _foilChecked.AddOrUpdate(player, new object());
            }
            var inventory = Game.ItemsOf(player);
            var held = (rows ?? [PlayerInventories.MainInventory]).SelectMany(r => inventory.Items(r).Select(i => (Row: r, Item: i)))
                .Concat(rows is null ? inventory.EquipmentSnapshot().Select(e => (e.Row, e.Item)) : []).ToList();
            foreach (var (row, item) in held)
                if (item.Item.Note?.Contains(TwistedNote, StringComparison.Ordinal) == true && item.Item.RelicStyle is byte style && style != look)
                    Swap(player, row, item, item.Item with { RelicStyle = look }, "a Twisted Replica's foil");
        }
        catch (Exception e) { _log($"foils not checked: {e.Message}"); }
    }

    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Item, object> _naturalTwistChecked = new();

    /// <summary>1-in-X natural chance (default 1 in 200) for any unique item from any source to become a Twisted
    /// Replica without spending a Blueprint of the Forged. Tracks rolled items so no drop/reward is rolled twice.</summary>
    Item? TryNaturalTwistUnique(Player player, Item item, Random random, out string? summary, bool announce = true)
    {
        summary = null;
        var c = _choices.CraftOrbs ?? new();
        if (!c.Enabled || c.BlueprintNaturalUniqueChance <= 0) return null;
        if (item.Rarity != ItemRarity.Unique) return null;
        if (item.Note?.Contains(TwistedNote, StringComparison.Ordinal) == true) return null;
        if (_naturalTwistChecked.TryGetValue(item, out _)) return null;
        _naturalTwistChecked.AddOrUpdate(item, new object());
        if (random.Next(c.BlueprintNaturalUniqueChance) != 0) return null;
        if (TryForgeTwistedReplica(player, item, random, c, out string sum, out _) is not { } forged) return null;
        _naturalTwistChecked.AddOrUpdate(forged, new object());
        summary = sum;
        if (announce && _choices.Announce)
        {
            string name = Game.ItemsFor(player).ByHash(forged.TypeHash)?.Name ?? "Unique";
            Tell(player, $"* A Twisted Replica formed ({name}): {sum}");
        }
        return forged;
    }

    /// <summary>GameEvents.Gambles: vendor/gold-gamble offers that roll Unique also get the natural Twisted Replica roll.</summary>
    void GambleTwistedOffers(GambleWindow window)
    {
        var c = _choices.CraftOrbs ?? new();
        if (!c.Enabled || c.BlueprintNaturalUniqueChance <= 0) return;
        var player = window.Player;
        for (int i = 0; i < window.Offers.Count; i++)
        {
            var offer = window.Offers[i];
            var prevRoll = offer.Roll;
            window.Offers[i] = offer with
            {
                Roll = rng =>
                {
                    var rolled = prevRoll(rng);
                    if (rolled is { Rarity: ItemRarity.Unique } && TryNaturalTwistUnique(player, rolled, rng, out _) is { } twisted)
                        return twisted;
                    return rolled;
                }
            };
        }
    }

    /// <summary>GameEvents.CurrencyCrafted: orbs that birth a new unique (Orb of Chance, Ancient Orb, Tainted Mythic
    /// Orb, Vaal Orb unique brick) roll the natural Twisted Replica chance without touching Divine/Chrome/Socket crafts.</summary>
    void CraftedTwistedUnique(CurrencyCraftedContext ctx)
    {
        if (ctx.Preview || ctx.Result.Rarity != ItemRarity.Unique) return;
        bool isNewUnique = ctx.Before.Rarity != ItemRarity.Unique
            || ctx.Before.TypeHash != ctx.Result.TypeHash
            || !ctx.Before.NameWords.SequenceEqual(ctx.Result.NameWords);
        if (!isNewUnique) return;
        if (TryNaturalTwistUnique(ctx.Player, ctx.Result, ctx.Random, out _) is { } twisted)
            ctx.Result = twisted;
    }

    /// <summary>Checks the NPC Divination Card exchange reward slot so unique rewards turned in from Divination Cards
    /// also get the natural 1-in-X Twisted Replica roll.</summary>
    void CheckDivinationTwisted(Player player)
    {
        try
        {
            var c = _choices.CraftOrbs ?? new();
            if (!c.Enabled || c.BlueprintNaturalUniqueChance <= 0) return;
            var list = Game.ItemsOf(player).Items(InstanceDivination.InventoryRow);
            for (int i = 0; i < list.Count; i++)
            {
                var inv = list[i];
                if (inv.Item.Rarity == ItemRarity.Unique && TryNaturalTwistUnique(player, inv.Item, Random.Shared, out _) is { } twisted)
                    Swap(player, InstanceDivination.InventoryRow, inv, twisted, "natural Twisted Replica from Divination Card");
            }
        }
        catch (Exception e) { _log($"divination twisted check failed: {e.Message}"); }
    }

    /// <summary>The Blueprint drops inside any Heist mission (both native Heist* areas and Path A Heist.Run instances).</summary>
    void BlueprintDrops(DropRoll d, CraftOrbChoices c, double weight)
    {
        if (c.BlueprintDrop <= 0 || Random.Shared.NextDouble() * c.BlueprintDrop >= weight) return;
        string area = Program.PlayerOf(d.Player).AreaId ?? "";
        bool inHeist = (area.StartsWith("Heist", StringComparison.OrdinalIgnoreCase) && !area.StartsWith("HeistHub", StringComparison.OrdinalIgnoreCase))
            || d.Player.Instance.ContentState.ContainsKey("Heist.Run");
        if (!inHeist) return;
        if (Game.ItemsFor(d.Player).Find(BlueprintId) is not { Supported: true }) return;
        d.Stacks.Add((BlueprintId, 1));
        if (_choices.Announce) Tell(d.Player, "* A Blueprint of the Forged dropped.");
    }

    /// <summary><c>/exciting twisted [unique name] [rare1|rare2]</c>: drops a Twisted Replica at your feet (optionally
    /// forcing Rare Outcome 1 or 2 for testing!).</summary>
    async Task TwistedCommand(Player player, string[] args)
    {
        var who = Program.PlayerOf(player);
        var c = _choices.CraftOrbs ?? new();
        var words = args.Skip(1).ToList();
        int? forceRare = null;
        if (words.Count > 0 && words[^1].Equals("rare1", StringComparison.OrdinalIgnoreCase)) { forceRare = 0; words.RemoveAt(words.Count - 1); }
        else if (words.Count > 0 && words[^1].Equals("rare2", StringComparison.OrdinalIgnoreCase)) { forceRare = 1; words.RemoveAt(words.Count - 1); }
        else if (words.Count > 0 && words[^1].Equals("rare", StringComparison.OrdinalIgnoreCase)) { forceRare = Random.Shared.Next(2); words.RemoveAt(words.Count - 1); }

        string want = string.Join(' ', words);
        var catalog = Game.ItemsFor(player);
        var uniques = Game.UniquesFor(player);
        UniqueCatalog.Definition? def = null;
        if (want.Length > 0)
        {
            def = uniques.All.FirstOrDefault(u => u.Name.Equals(want, StringComparison.OrdinalIgnoreCase))
                ?? uniques.All.FirstOrDefault(u => u.Name.Contains(want, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            var pool = uniques.All.Where(u => catalog.Find(u.BaseTypeId) is { Supported: true }).ToList();
            if (pool.Count > 0) def = pool[Random.Shared.Next(pool.Count)];
        }
        if (def is null || uniques.Create(def, Random.Shared) is not { } baseItem)
        {
            await who.Tell($"Exciting Items: no unique matching \"{want}\" found.");
            return;
        }
        baseItem = baseItem with { ItemLevel = (byte)Math.Clamp((int)who.Level, 68, 84), Identified = true };
        var forged = TryForgeTwistedReplica(player, baseItem, Random.Shared, c, out string summary, out _, forceRareIndex: forceRare);
        if (forged is null)
        {
            await who.Tell($"Exciting Items: could not twist {def.Name}.");
            return;
        }
        var forced = Volatile.Read(ref _forced);
        var exciteLog = new List<string>();
        if (Excite(player, forged, Random.Shared, forced, out string exciteEffects, exciteLog) is { } excited)
        {
            forged = excited;
            if (forced is not null) Interlocked.CompareExchange(ref _forced, null, forced);
            summary = $"{summary} + Exciting ({exciteEffects})";
        }
        await GiveItem(player, forged, $"Twisted Replica of {def.Name}");
        await who.Tell($"Exciting Items: Twisted Replica of {def.Name} — {summary}");
    }

    static uint StableHash(string text)
    {
        uint hash = 2166136261;
        foreach (char ch in text) hash = (hash ^ ch) * 16777619;
        return hash;
    }

    // ---- Ink of the Ancestors ----

    sealed class Inked { public ushort Node { get; set; } public string Bonus { get; set; } = ""; public int Value { get; set; } }
    Dictionary<string, List<Inked>>? _inked;
    readonly object _inkLock = new();
    static string InkFile => Path.GetFullPath(Path.Combine("data", "moddata", "excitingitems", "ink.json"));
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<Player, System.Runtime.CompilerServices.StrongBox<int>> _inkChoice = new();
    static readonly string[] DefaultInkBonuses =
    [
        "maximum_life_+% 2", "maximum_energy_shield_+% 2", "maximum_mana_+% 2", "base_resist_all_elements_% 2", "attack_and_cast_speed_+% 2",
        "base_movement_velocity_+% 2", "damage_+% 2", "base_additional_physical_damage_reduction_% 2", "base_spell_suppression_chance_% 2",
        "life_regeneration_rate_per_minute_% 12",
    ];

    Dictionary<string, List<Inked>> InkedNodes()
    {
        if (_inked is not null) return _inked;
        try { _inked = File.Exists(InkFile) ? JsonSerializer.Deserialize<Dictionary<string, List<Inked>>>(File.ReadAllText(InkFile)) : null; }
        catch (Exception e) when (e is IOException or JsonException) { _log($"ink.json not read: {e.Message}"); }
        return _inked ??= new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The tattooed, allocated passives of the player that are not inked yet.</summary>
    List<PassiveTree.Node> Inkable(Player player)
    {
        var tree = Game.PassivesFor(player);
        HashSet<ushort> done;
        lock (_inkLock) done = [.. InkedNodes().GetValueOrDefault(Program.CharacterName(player), []).Select(i => i.Node)];
        return [.. player.Character.Tattoos.Keys.Where(n => player.Character.Passives.Contains(n) && !done.Contains(n))
            .Select(n => tree.Find(n)).OfType<PassiveTree.Node>().OrderBy(n => n.Name).ThenBy(n => n.GraphId)];
    }

    /// <summary>"/exciting ink [n]": the tattooed passives an Ink can take, or which one the next Ink takes.</summary>
    void InkCommand(Player player, string choice)
    {
        var open = Inkable(player);
        lock (_inkLock)
            if (InkedNodes().GetValueOrDefault(Program.CharacterName(player)) is { Count: > 0 } done)
                Tell(player, "Inked passives: " + string.Join("; ", done.Select(i => $"{Game.PassivesFor(player).Find(i.Node)?.Name ?? i.Node.ToString()} (+{i.Value} {i.Bonus})")));
        if (open.Count == 0) { Tell(player, "Ink of the Ancestors: you have no tattooed passive it could take."); return; }
        if (int.TryParse(choice, out int n) && n >= 1 && n <= open.Count)
        {
            _inkChoice.AddOrUpdate(player, new(open[n - 1].GraphId));
            Tell(player, $"Ink of the Ancestors: the next Ink takes {open[n - 1].Name} ({player.Character.Tattoos[open[n - 1].GraphId]}). Right-click an Ink to use it.");
            return;
        }
        Tell(player, "Tattooed passives an Ink can take: " + string.Join("; ", open.Select((node, i) => $"{i + 1}: {node.Name}")) + ". /exciting ink <number> chooses one.");
    }

    /// <summary>GameEvents.ItemUse: an Ink of the Ancestors right-clicked.</summary>
    async Task<bool> InkUse(Player player, byte row, InventoryItem used, ItemCatalog.BaseType type)
    {
        if (type.Id != InkId) return false;
        var c = _choices.CraftOrbs ?? new();
        var open = Inkable(player);
        if (!c.Enabled || open.Count == 0) { Tell(player, "Ink of the Ancestors: you have no tattooed passive it could take."); return true; }
        var node = _inkChoice.TryGetValue(player, out var chosen) ? open.FirstOrDefault(n => n.GraphId == chosen.Value) : null;
        if (node is null && open.Count == 1) node = open[0];
        if (node is null) { Tell(player, $"Ink of the Ancestors: choose the passive first with /exciting ink ({open.Count} to choose from)."); return true; }
        if (_statIds is null) HeresyRules();
        var bonuses = (c.InkBonuses is { Length: > 0 } own ? own : DefaultInkBonuses).Select(b => b.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(b => b.Length == 2 && int.TryParse(b[1], out _) && _statIds!.ContainsKey(b[0])).ToList();
        if (bonuses.Count == 0) return true;
        var bonus = bonuses[Random.Shared.Next(bonuses.Count)];
        lock (_inkLock)
        {
            var all = InkedNodes();
            string who = Program.CharacterName(player);
            if (!all.TryGetValue(who, out var mine)) all[who] = mine = [];
            mine.Add(new Inked { Node = node.GraphId, Bonus = bonus[0], Value = int.Parse(bonus[1]) });
            try { Directory.CreateDirectory(Path.GetDirectoryName(InkFile)!); File.WriteAllText(InkFile, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log($"ink.json not written: {e.Message}"); }
        }
        _inkChoice.Remove(player);
        if (used.Item.StackSize > 1) Swap(player, row, used, used.Item with { StackSize = (ushort)(used.Item.StackSize - 1) }, "an Ink of the Ancestors spent");
        else Destroy(player, row, used.Id, "ink");
        Tell(player, $"Ink of the Ancestors: {node.Name} keeps its tattoo and has its own bonus back, with {bonus[1]} {bonus[0]} besides.");
        await Task.Delay(300);
        try { await Game.SendCharacterStats(player, PlayerStatChange.Build); } catch (Exception e) { _log($"ink: stats not refreshed: {e.Message}"); }
        return true;
    }

    /// <summary>GameEvents.Stats: every inked passive that is still allocated and still tattooed gives the node's own
    /// stats (the tattoo replaced them) and its Ink's bonus.</summary>
    void InkStats(StatSheet sheet)
    {
        var player = sheet.Player;
        List<Inked>? mine;
        lock (_inkLock) mine = InkedNodes().GetValueOrDefault(Program.CharacterName(player))?.ToList();
        if (mine is null || mine.Count == 0) return;
        if (_statIds is null) HeresyRules();
        var tree = Game.PassivesFor(player);
        foreach (var ink in mine)
        {
            if (!player.Character.Tattoos.ContainsKey(ink.Node) || !player.Character.Passives.Contains(ink.Node) || tree.Find(ink.Node) is not { } node) continue;
            foreach (var (key, value) in node.Stats) sheet.Add(key, value);
            if (_statIds!.TryGetValue(ink.Bonus, out uint bonus)) sheet.Add(bonus, ink.Value);
        }
    }
}
