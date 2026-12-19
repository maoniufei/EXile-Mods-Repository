using GameServer.Core.Protocol.Instance;

// Grand Heist Blueprint Curio Display Case integration (GameEvents.HeistCurioRoll):
//   1. Appropriate Unique/Replica cases ("Replica Unique" / "Heist Unique") have a configurable chance
//      (BlueprintCurioTwistedChance, default 25%) to become a Twisted Replica (with whole-item cohesion,
//      20% chance for one of that unique's 2 special rare twisted outcomes, Twisted foil, and "X replaced with Y" note).
//   2. Appropriate Currency cases ("Rare currency" / "Heist exclusive currency" / "Common currency stack") have a
//      configurable chance (BlueprintCurioRareOrbChance, default 20% on Rare/Heist currency, half on Common) to contain
//      rare Exciting Items chase orbs such as Blueprint of the Forged, Eternal Orb, Radiant Orb, Defiled Vaal Orb,
//      Reflecting Mist, Orb of Enshrinement, Orb of the Twin-Soul, etc.
//   3. Never overwrites non-matching cases (Experimented Bases, Trinkets, Enchanted Equipment, Scarabs remain intact!).
public sealed partial class ExcitingItemsMod
{
    const string EternalOrbId = "Metadata/Items/Currency/CurrencyImprintOrb";

    static readonly (string Id, int Weight, bool LegacyOnly)[] HeistCurioRareOrbs =
    [
        (BlueprintId, 36, false),           // Blueprint of the Forged — flagship Heist chase orb
        (EternalOrbId, 24, false),          // Eternal Orb
        (OrbId, 18, false),                 // Radiant Orb
        (PrismId, 16, false),               // Flawless Prism
        (PrefixTuningId, 14, false),        // Prefix Tuning Orb
        (SuffixTuningId, 14, false),        // Suffix Tuning Orb
        (LimitBreakId, 12, false),          // Limit Break Orb
        (KrangleId, 12, false),             // Krangle Orb
        (DefiledId, 12, false),             // Defiled Vaal Orb
        (MistId, 10, false),                // Reflecting Mist
        (TranspositionId, 10, false),       // Orb of Transposition
        (EntropyId, 9, false),              // Shard of Entropy
        (VialId, 8, false),                 // Vial of Symbiosis
        (UsurpationId, 8, false),           // Orb of Usurpation
        (TinctureId, 8, false),             // Tincture of Severance
        (MoteId, 7, false),                 // Mote of Convergence
        (InkId, 7, false),                  // Ink of the Ancestors
        (ParableId, 7, false),              // Gemcutter's Parable
        (CullingId, 6, false),              // Orb of Culling
        (CrystallizationId, 6, false),      // Orb of Crystallization
        (ChiselId, 5, false),               // Scribe's Chisel
        (EnshrinementId, 4, false),         // Orb of Enshrinement (ultra-rare)
        (TwinSoulId, 3, false),             // Orb of the Twin-Soul (ultra-rare)
        // Legacy rare orbs (when LegacyCurrencies is enabled)
        (LegacyCurrencies.TaintedMythic, 8, true),
        (LegacyCurrencies.TaintedTeardrop, 8, true),
        (LegacyCurrencies.Dominance, 7, true),
        ("Metadata/Items/Currency/CurrencyDuplicateShard", 4, true), // Mirror Shard
    ];

    void HookHeistCurios(string ownerId)
    {
        // Resolved via reflection so Exciting Items loads cleanly even on servers without GameEvents.HeistCurioRoll.
        var field = typeof(GameEvents).GetField("HeistCurioRoll");
        if (field?.GetValue(null) is not { } evt) return;
        var ctxType = typeof(GameEvents).Assembly.GetType("HeistCurioRollContext");
        if (ctxType is null) return;
        var addMethod = evt.GetType().GetMethod("Add", [typeof(string), typeof(Action<>).MakeGenericType(ctxType)]);
        if (addMethod is null) return;
        var handler = Delegate.CreateDelegate(typeof(Action<>).MakeGenericType(ctxType), this,
            typeof(ExcitingItemsMod).GetMethod(nameof(OnHeistCurioRollBoxed),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .MakeGenericMethod(ctxType));
        addMethod.Invoke(evt, [ownerId, handler]);
        _log("Exciting Items: hooked Grand Heist Curio Display Cases (Twisted Replicas & rare chase orbs)");
    }

    void OnHeistCurioRollBoxed<TContext>(TContext ctx) where TContext : class
    {
        try
        {
            var c = _choices.CraftOrbs ?? new();
            if (!c.Enabled) return;
            var t = typeof(TContext);
            if (t.GetProperty("Player")?.GetValue(ctx) is not Player player) return;
            if (t.GetProperty("Random")?.GetValue(ctx) is not Random rng) return;
            int areaLevel = t.GetProperty("AreaLevel")?.GetValue(ctx) is int lv ? lv : 83;
            if (t.GetProperty("Offers")?.GetValue(ctx) is not System.Collections.IList offers || offers.Count == 0) return;

            var catalog = Game.ItemsFor(player);
            var uniques = Game.UniquesFor(player);
            bool legacyOn = (_choices.LegacyCurrencies ?? new()).Enabled;
            var orbPool = HeistCurioRareOrbs
                .Where(o => (!o.LegacyOnly || legacyOn) && catalog.Find(o.Id) is { Supported: true })
                .Select(o => (Type: catalog.Find(o.Id)!, o.Weight))
                .ToList();
            int orbWeightTotal = orbPool.Sum(o => o.Weight);

            foreach (var entry in offers)
            {
                if (entry is null) continue;
                var et = entry.GetType();
                string category = et.GetProperty("Category")?.GetValue(entry) as string ?? "";
                if (et.GetProperty("Item")?.GetValue(entry) is not Item curItem) continue;

                // 1. Appropriate Unique / Replica cases -> chance to become a Twisted Replica!
                if (category is "Replica Unique" or "Heist Unique")
                {
                    if (c.BlueprintCurioTwistedChance <= 0 || rng.NextDouble() * 100 >= c.BlueprintCurioTwistedChance)
                        continue;

                    Item candidate = curItem;
                    string uniqueName = et.GetProperty("Label")?.GetValue(entry) as string ?? "Unique";
                    // 50% twist the Replica/Heist Unique itself; 50% roll another iconic/weighted unique from the full catalog!
                    if (rng.Next(2) == 0)
                    {
                        var allSupported = uniques.All.Where(u => catalog.Find(u.BaseTypeId) is { Supported: true } && u.Mods.Length > 0).ToList();
                        if (allSupported.Count > 0)
                        {
                            var pick = allSupported[rng.Next(allSupported.Count)];
                            if (uniques.Create(pick, rng) is { } created)
                            {
                                candidate = created with { ItemLevel = (byte)Math.Clamp(areaLevel, 68, 84), Identified = true };
                                uniqueName = pick.Name;
                            }
                        }
                    }

                    if (TryForgeTwistedReplica(player, candidate, rng, c, out string summary, out string? rareTitle) is { } forged
                        && catalog.ByHash(forged.TypeHash) is { Supported: true } forgedType)
                    {
                        // Twisted Replicas in Blueprint Curios are also eligible for Exciting drop traits
                        // (borrowed unique implicits, custom implicits, empowered modifiers, extra fractured modifiers, jackpots)!
                        var exciteLog = new List<string>();
                        var forced = Volatile.Read(ref _forced);
                        if (Excite(player, forged, rng, forced, out string exciteEffects, exciteLog) is { } excited)
                        {
                            forged = excited;
                            if (forced is not null) Interlocked.CompareExchange(ref _forced, null, forced);
                            summary = $"{summary}；惊喜效果：{exciteEffects}";
                        }

                        string label = rareTitle is not null
                            ? $"扭曲复制品：{rareTitle}"
                            : "扭曲复制品";
                        et.GetProperty("Item")?.SetValue(entry, forged);
                        et.GetProperty("Type")?.SetValue(entry, forgedType);
                        et.GetProperty("Category")?.SetValue(entry, "扭曲复制品");
                        et.GetProperty("Label")?.SetValue(entry, label);
                        _log($"Heist Curio: spawned {label} ({summary})");
                    }
                    continue;
                }

                // 2. Appropriate Currency cases -> chance for rare Exciting Items chase orbs (Blueprint of the Forged, Eternal Orb, etc.)!
                if (category is "Rare currency" or "Heist exclusive currency" or "Common currency stack" && orbWeightTotal > 0)
                {
                    double chance = category == "Common currency stack"
                        ? c.BlueprintCurioRareOrbChance * 0.75
                        : Math.Min(100, c.BlueprintCurioRareOrbChance * 1.25);
                    if (chance <= 0 || rng.NextDouble() * 100 >= chance) continue;

                    int draw = rng.Next(orbWeightTotal);
                    ItemCatalog.BaseType chosenOrb = orbPool[^1].Type;
                    foreach (var (otype, w) in orbPool)
                        if ((draw -= w) < 0) { chosenOrb = otype; break; }

                    var orbItem = MakeOrbItem(chosenOrb, 1);
                    et.GetProperty("Item")?.SetValue(entry, orbItem);
                    et.GetProperty("Type")?.SetValue(entry, chosenOrb);
                    et.GetProperty("Category")?.SetValue(entry, "惊喜稀有宝珠");
                    et.GetProperty("Label")?.SetValue(entry, chosenOrb.Name);
                    _log($"Heist Curio: spawned rare orb {chosenOrb.Name} in {category} case");
                }
            }
        }
        catch (Exception e)
        {
            _log($"Heist Curio hook error: {e.Message}");
        }
    }
}
