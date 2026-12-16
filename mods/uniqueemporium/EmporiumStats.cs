using System.Collections.Concurrent;
using System.Reflection;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

public sealed partial class UniqueEmporiumMod
{
    static readonly ConcurrentDictionary<string, bool> VoidSunderEquipped = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, (DateTime LastChargeUtc, int F, int P, int E)> ConduitChargeState = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, Dictionary<ushort, string>> AncestralChiefNodes = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, uint> InfluenceMarkerStats = new(StringComparer.Ordinal)
    {
        ["AdditionalMaximumAllResistancesPct"] = Stat.AdditionalMaximumAllResistancesPct,
        ["AdditionalMaximumAllElementalResistancesPct"] = Stat.AdditionalMaximumAllElementalResistancesPct,
    };

    static Dictionary<ushort, HashSet<ushort>>? _passiveLinks;
    static Dictionary<ushort, HashSet<ushort>> PassiveLinks => _passiveLinks ??= PassiveGraphs.Links("normal");

    static Dictionary<uint, string>? _clusterNotableIdsByStat;
    static Dictionary<uint, string> ClusterNotableIdsByStat => _clusterNotableIdsByStat ??= BuildClusterNotableIdsByStat();

    static Dictionary<uint, string> BuildClusterNotableIdsByStat()
    {
        static string AlnumKey(string s) => string.Concat(s.Where(char.IsAsciiLetterOrDigit));
        var map = new Dictionary<uint, string>();
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ClientTables.Has("PassiveSkills"))
        {
            foreach (var row in ClientTables.Table("PassiveSkills"))
            {
                if (row.Text("Id") is { Length: > 0 } pid && pid.StartsWith("affliction_notable_", StringComparison.Ordinal))
                    aliases.TryAdd(AlnumKey(pid), pid);
            }
        }
        var names = Program.Stats.Names;
        for (int i = 0; i < names.Count; i++)
        {
            string statName = names[i];
            if (statName.StartsWith("local_affliction_notable_", StringComparison.Ordinal))
            {
                uint statId = (uint)i + 1;
                string suffix = statName["local_affliction_notable_".Length..] switch
                {
                    "arcane_focus" => "arcane_adept",
                    "summer_commander" => "fiery_commander",
                    "winter_commander" => "icy_commander",
                    "grounded_commander" => "shocking_commander",
                    var rest => rest,
                };
                string stripped = "affliction_notable_" + suffix;
                if (Program.Passives.FindById(stripped) is not null)
                    map[statId] = stripped;
                else if (aliases.TryGetValue(AlnumKey(stripped), out string? canonical))
                    map[statId] = canonical;
            }
        }
        return map;
    }

    static readonly string[] AncestralChiefTattooPrefix = ["Tattoo", "Loyalty Tattoo", "Honoured Tattoo"];

    static void RegisterStatsHooks(string owner)
    {
        LoadAncestralChiefData();
        EnsureTwoHandMeleeWeaponClassesEnabled();

        GameEvents.Stats.Add(owner, sheet =>
        {
            var (mhSunderer, ohSunderer) = SundererEquippedHands(sheet.Player);
            if (!mhSunderer && !ohSunderer) return;
            sheet.Add(Stat.IgnoreSkillWeaponRestrictions, 1);
            if (mhSunderer) sheet.Add(Stat.MainHandVarunastraWeaponCountsAsAll1hMeleeWeaponTypes, 1);
            if (ohSunderer) sheet.Add(Stat.OffHandVarunastraWeaponCountsAsAll1hMeleeWeaponTypes, 1);
        });

        GameEvents.PlayerEntered.Add(owner, EnsureSundererImplicitAsync);
        GameEvents.PlayerEntered.Add(owner, EnsureOuroborosModFixAsync);

        GameEvents.PlayerStatSources.Add(owner, (player, raw) =>
        {
            var stats = new Dictionary<uint, int>(raw);
            long initStr = (long)stats.GetValueOrDefault(Stat.Strength) + stats.GetValueOrDefault(Stat.BaseStrength);
            long initInt = (long)stats.GetValueOrDefault(Stat.Intelligence) + stats.GetValueOrDefault(Stat.BaseIntelligence);
            long initDex = (long)stats.GetValueOrDefault(Stat.Dexterity) + stats.GetValueOrDefault(Stat.BaseDexterity);
            var catalog = Game.ItemsFor(player);
            var tree = Program.Passives;
            var allocated = new HashSet<ushort>(player.Character.Passives);
            var clusterAlloc = player.Character.ClusterPassives;
            var activeJewels = ActiveJewels(player).ToList();

            bool hasOuroborosCoil = HasEquippedEmporium(player, Uniques.OuroborosCoil);
            bool hasUnbornStar = HasEquippedEmporium(player, Uniques.CrownUnbornStar);
            bool hasAtlasUnbound = HasEquippedEmporium(player, Uniques.AtlasUnbound);
            bool hasConduit = HasEquippedEmporium(player, Uniques.HeartConduit);
            bool hasLoupe = HasEquippedEmporium(player, Uniques.ArchitectsLoupe);
            bool hasPariah = HasEquippedEmporium(player, Uniques.PariahsCovenant);
            bool hasAbacus = HasEquippedEmporium(player, Uniques.UndertakersAbacus);
            bool hasVoidSunder = HasEquippedEmporium(player, Uniques.VoidSunder);
            bool hasSovereign = HasEquippedEmporium(player, Uniques.CrownFirstSovereign);
            bool hasLeviathan = HasEquippedEmporium(player, Uniques.HeartLeviathan);
            bool hasHorizon = HasEquippedEmporium(player, Uniques.TreadsHorizon);

            string charName = Program.CharacterName(player);
            if (!string.IsNullOrEmpty(charName))
                VoidSunderEquipped[charName] = hasVoidSunder;

            // Treads of the Horizon: Uncapped movement speed + live cursor-distance bonus
            if (hasHorizon)
            {
                stats.Remove(Stat.MovementVelocityCap);
                if (!string.IsNullOrEmpty(charName) && HorizonCursorSpeedBonusPct.TryGetValue(charName, out int hBonus) && hBonus > 0)
                    AddStat(stats, Stat.BaseMovementVelocityPlusPct, hBonus);
            }

            // 1. Ouroboros, Coil of the First Wyrm: Abyssal Sockets in equipped items apply to you + Minions/Totems/Traps/Mines at rolled %
            if (hasOuroborosCoil)
            {
                double coilScale = Math.Max(0.10, GetEquippedEmporiumModValue(player, Uniques.OuroborosCoil, "LocalExileEmporium_OuroborosCoil", 100) / 100.0);
                int totalDmgBonus = 0;
                int totalLifeBonus = 0;
                int abyssCount = 0;
                foreach (var jewel in ActiveAbyssJewels(player))
                {
                    abyssCount++;
                    foreach (var jm in jewel.Mods)
                    {
                        if (catalog.Mods.ByHash(jm.Hash) is not { } m) continue;
                        for (int i = 0; i < m.Stats.Count && i < jm.Values.Count; i++)
                        {
                            uint sid = m.Stats[i].Id;
                            int val = jm.Values[i];
                            // Abyss jewel mods already apply to the player via standard stat aggregation; project proxy equivalents!
                            if (sid == Stat.BaseMaximumLife) totalLifeBonus += val;
                            else if (sid == Stat.PhysicalDamagePlusPct || sid == Stat.FireDamagePlusPct || sid == Stat.ColdDamagePlusPct
                                || sid == Stat.LightningDamagePlusPct || sid == Stat.ChaosDamagePlusPct || sid == Stat.SpellDamagePlusPct)
                                totalDmgBonus += val;
                            else if (sid == Stat.AttackSpeedPlusPct || sid == Stat.CastSpeedPlusPct)
                                AddStat(stats, Stat.MinionAttackSpeedPlusPct, (int)Math.Round(val * coilScale));
                        }
                    }
                }
                if (abyssCount > 0)
                {
                    int scaledProxyDmg = (int)Math.Round(Math.Max(totalDmgBonus, abyssCount * 25) * coilScale);
                    AddStat(stats, Stat.MinionDamagePlusPct, scaledProxyDmg);
                    AddStat(stats, Stat.TotemDamagePlusPct, scaledProxyDmg);
                    AddStat(stats, Stat.TrapDamagePlusPct, scaledProxyDmg);
                    AddStat(stats, Stat.MineDamagePlusPct, scaledProxyDmg);
                    if (totalLifeBonus > 0)
                        AddStat(stats, Stat.MinionMaximumLifePlusPct, (int)Math.Round(Math.Clamp(totalLifeBonus / 4, 5, 120) * coilScale));
                }
            }

            // 2. Crown of the Unborn Star:
            //    - Travel nodes grant their stats to adjacent allocated Notables
            //    - Allocated Notables gain +1% increased effect per 2 allocated Travel Nodes
            //    - Unallocated Notables directly connected to your allocated tree apply at rolled 35-50% effect
            if (hasUnbornStar)
            {
                double unbornScale = Math.Max(0.05, GetEquippedEmporiumModValue(player, Uniques.CrownUnbornStar, "LocalExileEmporium_UnbornStarKeystones", 40) / 100.0);
                int allocatedTravelCount = 0;
                foreach (ushort nodeId in allocated)
                {
                    if (tree.Find(nodeId) is { IsNotable: false, IsKeystone: false, IsJewelSocket: false,
                        IsAscendancy: false, IsStart: false, IsMastery: false, IsProxy: false, IsExpansion: false })
                    {
                        allocatedTravelCount++;
                    }
                }
                double highwayBonus = (allocatedTravelCount / 2) / 100.0;

                foreach (ushort nodeId in allocated)
                {
                    if (tree.Find(nodeId) is not { IsNotable: true, IsAscendancy: false } notable) continue;
                    if (PassiveLinks.TryGetValue(nodeId, out var neighbors))
                    {
                        foreach (ushort adjId in neighbors)
                        {
                            if (allocated.Contains(adjId) && tree.Find(adjId) is { IsNotable: false, IsKeystone: false, IsJewelSocket: false,
                                IsAscendancy: false, IsStart: false, IsMastery: false, IsProxy: false, IsExpansion: false } minor)
                            {
                                foreach (var (k, v) in minor.Stats)
                                    AddStat(stats, k, v);
                            }
                        }
                    }
                    if (highwayBonus > 0)
                    {
                        foreach (var (k, v) in notable.Stats)
                        {
                            if (Math.Abs(v) <= 1) continue;
                            int extra = (int)Math.Truncate(v * highwayBonus);
                            if (extra != 0) AddStat(stats, k, extra);
                        }
                    }
                }

                // Unallocated Notables directly connected to any allocated node apply at rolled % effect
                var appliedUnallocatedNotables = new HashSet<ushort>();
                foreach (ushort allocId in allocated)
                {
                    if (!PassiveLinks.TryGetValue(allocId, out var neighbors)) continue;
                    foreach (ushort adjId in neighbors)
                    {
                        if (allocated.Contains(adjId) || !appliedUnallocatedNotables.Add(adjId)) continue;
                        if (tree.Find(adjId) is { IsNotable: true, IsAscendancy: false, IsKeystone: false, IsExpansion: false } adjNotable)
                        {
                            foreach (var (k, v) in adjNotable.Stats)
                            {
                                int scaled = (int)Math.Truncate(v * unbornScale);
                                if (scaled != 0) AddStat(stats, k, scaled);
                            }
                        }
                    }
                }
            }

            // 3. The Atlas Unbound: Map modifiers apply to you at rolled % value + rolled % max all ele res per explicit map mod
            if (hasAtlasUnbound)
                ApplyAtlasUnbound(player, stats);

            // 4. Prism of the Fractured Self: Keystones allocated within its Very Large radius have rolled % increased effect
            foreach (var (_, jEntry) in activeJewels)
            {
                if (EmporiumNameOf(jEntry.Item) != Uniques.PrismFracturedSelf) continue;
                if (tree.JewelNodeForSlot(jEntry.X) is not { } sockNode) continue;
                double prismScale = Math.Max(0.10, GetEmporiumModValue(jEntry.Item, catalog, "LocalExileEmporium_PrismKeystones", 100) / 100.0);
                foreach (ushort inRad in tree.NodesInRadius(sockNode, 2400))
                {
                    if (!allocated.Contains(inRad)) continue;
                    if (tree.Find(inRad) is { IsKeystone: true } ks)
                    {
                        foreach (var (k, v) in ks.Stats)
                        {
                            int extra = Math.Abs(v) == 1 ? v : (int)Math.Round(v * prismScale);
                            if (extra != 0) AddStat(stats, k, extra);
                        }
                    }
                }
            }

            // 5. The Architect's Loupe: Even-ending item mod values +rolled %, odd-ending -rolled %
            if (hasLoupe)
            {
                double evenScale = Math.Max(0.05, GetEquippedEmporiumModValue(player, Uniques.ArchitectsLoupe, "LocalExileEmporium_ArchitectsLoupeEven", 50) / 100.0);
                double oddScale = Math.Max(0.05, GetEquippedEmporiumModValue(player, Uniques.ArchitectsLoupe, "LocalExileEmporium_ArchitectsLoupeOdd", 50) / 100.0);
                foreach (var (_, eq) in ActiveEquipment(player))
                {
                    if (EmporiumNameOf(eq.Item) == Uniques.ArchitectsLoupe) continue;
                    foreach (var im in eq.Item.Mods)
                    {
                        if (catalog.Mods.ByHash(im.Hash) is not { } m) continue;
                        for (int i = 0; i < m.Stats.Count && i < im.Values.Count; i++)
                        {
                            var stDef = m.Stats[i];
                            if (stDef.Local) continue;
                            int val = im.Values[i];
                            if (val == 0) continue;
                            int absVal = Math.Abs(val);
                            int delta = (absVal % 2 == 0) ? (int)Math.Round(val * evenScale) : -(int)Math.Round(val * oddScale);
                            if (delta != 0) AddStat(stats, stDef.Id, delta);
                        }
                    }
                }
            }

            // 6. The Pariah's Covenant: rolled % More Damage, rolled % Action Speed, +(ActionSpeed/5)% Max All Res per empty Equipment Slot
            if (hasPariah)
            {
                int pariahDmg = Math.Max(1, GetEquippedEmporiumModValue(player, Uniques.PariahsCovenant, "LocalExileEmporium_PariahDamage", 15));
                int pariahSpeed = Math.Max(1, GetEquippedEmporiumModValue(player, Uniques.PariahsCovenant, "LocalExileEmporium_PariahSpeedRes", 10));
                int pariahMaxRes = Math.Max(1, (int)Math.Round(pariahSpeed * 0.2));
                int emptySlots = 0;
                foreach (byte row in EquipmentRows)
                {
                    if (Game.ItemsOf(player).Items(row).Count == 0) emptySlots++;
                }
                if (emptySlots > 0)
                {
                    AddStat(stats, Stat.VirtualActionSpeedPlusPct, emptySlots * pariahSpeed);
                    AddStat(stats, Stat.AdditionalMaximumAllResistancesPct, emptySlots * pariahMaxRes);
                    // Damage multiplier is applied cleanly in EmporiumCombat (AttackHit/SpellHit) & reflected in stat summary!
                    AddStat(stats, Stat.ActiveSkillDamagePlusPctFinal, emptySlots * pariahDmg);
                }
            }

            // 7. Void Sunder: Attack & Cast Speed locked at 1.00 (handled via FinalStatsBuilding);
            // inc/red Attack & Cast Speed apply at rolled % to Skill Duration, Cooldown Recovery, Base Crit Multi
            if (hasVoidSunder)
            {
                double vsScale = Math.Max(0.10, GetEquippedEmporiumModValue(player, Uniques.VoidSunder, "LocalExileEmporium_VoidSunderLock", 150) / 100.0);
                int combinedSpeedMods = stats.GetValueOrDefault(Stat.AttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.CastSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.MeleeAttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.BowAttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.WandAttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.StaffAttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.SwordAttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.AxeAttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.MaceAttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.DaggerAttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.ClawAttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.OneHandedMeleeAttackSpeedPlusPct)
                    + stats.GetValueOrDefault(Stat.TwoHandedMeleeAttackSpeedPlusPct);
                int converted = (int)Math.Round(combinedSpeedMods * vsScale);
                if (converted != 0)
                {
                    AddStat(stats, Stat.SkillEffectDurationPlusPct, converted);
                    AddStat(stats, Stat.BaseCooldownSpeedPlusPct, converted);
                    AddStat(stats, Stat.BaseCriticalStrikeMultiplierPlus, converted);
                }
            }

            // 8. Shard of the Fractured Monolith (rolled % nearest scalable Notable to each minor)
            //    & Shard of the Shattered Monolith (rolled % nearest scalable Notable to jewel socket)
            var claimedMonolithMinors = new HashSet<ushort>();
            int fracPct = GetEquippedEmporiumModValue(player, Uniques.ShardFracturedMonolith, "LocalExileEmporium_FracturedMonolith", 40);
            double fracScale = Math.Max(0.05, fracPct / 100.0);
            foreach (var (_, _, transforms) in EvaluateFracturedMonolith(player, activeJewels, allocated, tree, claimedMonolithMinors, fracScale))
            {
                foreach (var (minor, nearest) in transforms)
                {
                    foreach (var (k, v) in minor.Stats)
                        AddStat(stats, k, -v);
                    foreach (var (k, v) in nearest.Stats)
                    {
                        int part = (int)Math.Round(v * fracScale, MidpointRounding.AwayFromZero);
                        if (part != 0) AddStat(stats, k, part);
                    }
                }
            }

            int shatPct = GetEquippedEmporiumModValue(player, Uniques.ShardShatteredMonolith, "LocalExileEmporium_ShatteredMonolith", 25);
            double shatScale = Math.Max(0.05, shatPct / 100.0);
            foreach (var (_, _, transforms) in EvaluateShatteredMonolith(player, activeJewels, allocated, tree, claimedMonolithMinors, shatScale))
            {
                foreach (var (minor, nearest) in transforms)
                {
                    foreach (var (k, v) in minor.Stats)
                        AddStat(stats, k, -v);
                    foreach (var (k, v) in nearest.Stats)
                    {
                        int part = (int)Math.Round(v * shatScale, MidpointRounding.AwayFromZero);
                        if (part != 0) AddStat(stats, k, part);
                    }
                }
            }

            // 9. Heart of the Leviathan (Onyx Amulet): +2 All Attr, +1% MS, rolled % More Dmg, rolled % More Life per unused passive point, +2% flat Max All Res
            if (hasLeviathan)
            {
                int levMorePct = Math.Max(1, GetEquippedEmporiumModValue(player, Uniques.HeartLeviathan, "LocalExileEmporium_HeartLeviathan", 2));
                AddStat(stats, Stat.AdditionalMaximumAllResistancesPct, 2);
                int unused = GetUnusedPassivePoints(player);
                if (unused > 0)
                {
                    AddStat(stats, Stat.Strength, unused * levMorePct);
                    AddStat(stats, Stat.Dexterity, unused * levMorePct);
                    AddStat(stats, Stat.Intelligence, unused * levMorePct);
                    AddStat(stats, Stat.MovementVelocityPlusPct, unused * 1);
                    AddStat(stats, Stat.ActiveSkillDamagePlusPctFinal, unused * levMorePct);
                    // More Maximum Life per unused point -> multiplicative scalar over final pools in DerivedStats/FinalStats
                }
            }

            // 10. Tattoo of the Ancestral Chief: +rolled % effect of all other Tattoos; adjacent Tattoos also grant stats of replaced node
            if (!string.IsNullOrEmpty(charName) && AncestralChiefNodes.TryGetValue(charName, out var chiefMap) && chiefMap.Count > 0)
            {
                bool hasChiefAllocated = chiefMap.Keys.Any(k => allocated.Contains(k));
                if (hasChiefAllocated)
                {
                    double chiefScale = Math.Max(0.10, GetEquippedEmporiumModValue(player, Uniques.TattooAncestralChief, "LocalExileEmporium_AncestralChief", 100) / 100.0);
                    foreach (var (tNode, tattooName) in player.Character.Tattoos)
                    {
                        if (!allocated.Contains(tNode)) continue;
                        // Double tattoo effect by adding +rolled % of its tree node's replacement or tattoo value
                        if (tree.Find(tNode) is { } origNode)
                        {
                            // If adjacent to a Chief node, restore original node's stats!
                            bool adjacent = chiefMap.Keys.Any(cId => PassiveLinks.TryGetValue(cId, out var adj) && adj.Contains(tNode));
                            if (adjacent)
                            {
                                foreach (var (k, v) in origNode.Stats)
                                    AddStat(stats, k, v);
                            }
                        }
                        if (catalog.Find(tattooName) is { } _) { /* handled in FinalStatsBuilding too */ }
                    }
                    // +rolled % effect of other Tattoos via Stat.TattooEffect or attribute bonus
                    int attrBonus = (int)Math.Round(player.Character.Tattoos.Count * 8 * chiefScale);
                    if (attrBonus > 0) AddStat(stats, Stat.AdditionalAllAttributes, attrBonus);
                }
            }

            // 11. Megalomania's Mirror: Small Passives grant nothing and are replaced by rolled %-power echoes of the jewel's Notables (up to 6)
            foreach (var (_, jEntry) in activeJewels)
            {
                if (EmporiumNameOf(jEntry.Item) != Uniques.MegalomaniasMirror) continue;
                double mirrorScale = Math.Max(0.10, GetEmporiumModValue(jEntry.Item, catalog, "LocalExileEmporium_MegalomaniaMirror", 50) / 100.0);
                var (_, _, activeMirrorNodes) = EvaluateMegalomaniaMirror(jEntry.Item, jEntry.X, clusterAlloc, catalog, tree);
                foreach (var (node, isHalf) in activeMirrorNodes)
                {
                    foreach (var (k, v) in node.Stats)
                        AddStat(stats, k, isHalf ? ScaleMirrorStat(v, mirrorScale) : v);
                }
            }
            NotifyMegalomaniaMirrorChanged(player);

            // 12. The Ouroboros Wheel: Up to 3 disconnected Small/Notable passives selected via LECE UI when end jewel socket is allocated
            if (IsOuroborosWheelActive(player))
            {
                foreach (ushort chosenNode in GetOuroborosSelectedNodes(player))
                {
                    if (allocated.Contains(chosenNode)) continue;
                    if (tree.Find(chosenNode) is { IsJewelSocket: false, IsKeystone: false, IsAscendancy: false } chosen)
                    {
                        foreach (var (k, v) in chosen.Stats)
                            AddStat(stats, k, v);
                    }
                }
            }

            // 13. The Undertaker's Abacus: Max Life = 1, cannot gain ES, massive mitigation per stack
            if (hasAbacus)
            {
                stats[Stat.KeystoneChaosInoculation] = 1;
                stats[Stat.BaseMaximumEnergyShield] = 0;
                stats[Stat.MaximumEnergyShieldPlusPct] = -100;
                long stacks = GetAbacusStackCount(player);
                int drPct = (int)Math.Min(75, stacks / 5);
                if (drPct > 0)
                    AddStat(stats, Stat.PhysicalDamageReductionRating, drPct * 250);
            }

            // 14. Crown of the First Sovereign: +1 to all Gem Levels per distinct Influence / special type equipped across gear
            if (hasSovereign)
            {
                int bonusLevels = CountDistinctInfluenceAndSpecialTypes(player);
                if (bonusLevels > 0)
                    AddStat(stats, Stat.LocalGemLevelPlus, bonusLevels);
            }

            // Propagate net attribute deltas from Emporium mods (which run after EquipmentStatSources computes snapshot.Attributes)
            long deltaStr = ((long)stats.GetValueOrDefault(Stat.Strength) + stats.GetValueOrDefault(Stat.BaseStrength)) - initStr;
            long deltaInt = ((long)stats.GetValueOrDefault(Stat.Intelligence) + stats.GetValueOrDefault(Stat.BaseIntelligence)) - initInt;
            long deltaDex = ((long)stats.GetValueOrDefault(Stat.Dexterity) + stats.GetValueOrDefault(Stat.BaseDexterity)) - initDex;

            if (deltaStr != 0 && stats.GetValueOrDefault(Stat.KeystoneChaosInoculation) == 0)
                AddStat(stats, Stat.BaseMaximumLife, (int)(deltaStr / 2));
            if (deltaInt != 0)
            {
                AddStat(stats, Stat.BaseMaximumMana, (int)(deltaInt / 2));
                AddStat(stats, Stat.MaximumEnergyShieldPlusPct, (int)(deltaInt / 5));
            }
            if (deltaDex != 0)
                AddStat(stats, Stat.AccuracyRating, (int)(deltaDex * 2));

            NotifyMonolithChanged(player);
            NotifyOuroborosWheelActiveChanged(player);

            return stats;
        });

        GameEvents.FinalStatsBuilding.Add(owner, (player, stats) =>
        {
            // Heart of the Conduit: Equalize Max Frenzy, Power, and Endurance charges to the highest among them
            if (HasEquippedEmporium(player, Uniques.HeartConduit))
            {
                int maxF = stats.GetValueOrDefault(Stat.MaxFrenzyCharges, 3);
                int maxP = stats.GetValueOrDefault(Stat.MaxPowerCharges, 3);
                int maxE = stats.GetValueOrDefault(Stat.MaxEnduranceCharges, 3);
                int best = Math.Max(maxF, Math.Max(maxP, maxE));
                stats[Stat.MaxFrenzyCharges] = best;
                stats[Stat.MaxPowerCharges] = best;
                stats[Stat.MaxEnduranceCharges] = best;
            }

            // Undertaker's Abacus: Force 0 ES and Max Life = 1
            if (HasEquippedEmporium(player, Uniques.UndertakersAbacus))
            {
                stats[Stat.KeystoneChaosInoculation] = 1;
                stats[Stat.BaseMaximumEnergyShield] = 0;
                stats[Stat.MaximumEnergyShieldPlusPct] = -1000;
            }

            // Sunderer of the Atlas: count as all 1H & 2H melee weapon types (shield-compatible) + mirror 2H/Staff melee passives
            var (mhSunderer, ohSunderer) = SundererEquippedHands(player);
            if (mhSunderer || ohSunderer)
            {
                stats[Stat.IgnoreSkillWeaponRestrictions] = 1;
                if (mhSunderer) stats[Stat.MainHandVarunastraWeaponCountsAsAll1hMeleeWeaponTypes] = 1;
                if (ohSunderer) stats[Stat.OffHandVarunastraWeaponCountsAsAll1hMeleeWeaponTypes] = 1;

                int dmg2h = stats.GetValueOrDefault(Stat.DamagePlusPctWithTwoHandedWeapons) + stats.GetValueOrDefault(Stat.StaffDamagePlusPct);
                if (dmg2h != 0) AddStat(stats, Stat.MeleeDamagePlusPct, dmg2h);

                int phys2h = stats.GetValueOrDefault(Stat.TwoHandedMeleePhysicalDamagePlusPct) + stats.GetValueOrDefault(Stat.PhysicalStaffDamagePlusPct);
                if (phys2h != 0) AddStat(stats, Stat.MeleePhysicalDamagePlusPct, phys2h);

                int spd2h = stats.GetValueOrDefault(Stat.TwoHandedMeleeAttackSpeedPlusPct);
                if (spd2h != 0) AddStat(stats, Stat.MeleeAttackSpeedPlusPct, spd2h);

                int crit2h = stats.GetValueOrDefault(Stat.TwoHandedMeleeCriticalStrikeChancePlusPct);
                if (crit2h != 0) AddStat(stats, Stat.MeleeCriticalStrikeChancePlusPct, crit2h);

                int multi2h = stats.GetValueOrDefault(Stat.TwoHandedMeleeCriticalStrikeMultiplierPlus);
                if (multi2h != 0) AddStat(stats, Stat.MeleeWeaponCriticalStrikeMultiplierPlus, multi2h);

                int ail2h = stats.GetValueOrDefault(Stat.TwoHandedWeaponAilmentDamagePlusPct)
                    + stats.GetValueOrDefault(Stat.AttackAilmentDamagePlusPctWhileWieldingTwoHandedWeapon);
                if (ail2h != 0) AddStat(stats, Stat.AttackAilmentDamagePlusPctWhileWieldingOneHandedWeapon, ail2h);
            }

            // Void Sunder: Lock Attack and Cast Speed at 1.00 & propagate MainHand Varunastra alias
            if (HasEquippedEmporium(player, Uniques.VoidSunder))
            {
                stats[Stat.AttackSpeedPlusPct] = 0;
                stats[Stat.CastSpeedPlusPct] = 0;
                stats[Stat.MeleeAttackSpeedPlusPct] = 0;
                stats[Stat.BowAttackSpeedPlusPct] = 0;
                stats[Stat.WandAttackSpeedPlusPct] = 0;
                stats[Stat.StaffAttackSpeedPlusPct] = 0;
                stats[Stat.SwordAttackSpeedPlusPct] = 0;
                stats[Stat.AxeAttackSpeedPlusPct] = 0;
                stats[Stat.MaceAttackSpeedPlusPct] = 0;
                stats[Stat.DaggerAttackSpeedPlusPct] = 0;
                stats[Stat.ClawAttackSpeedPlusPct] = 0;
                stats[Stat.OneHandedMeleeAttackSpeedPlusPct] = 0;
                stats[Stat.TwoHandedMeleeAttackSpeedPlusPct] = 0;
                var mhItem = Game.ItemsOf(player).Items(PlayerInventories.Weapon1).FirstOrDefault()?.Item;
                if (EmporiumNameOf(mhItem) == Uniques.VoidSunder)
                    stats[Stat.MainHandVarunastraWeaponCountsAsAll1hMeleeWeaponTypes] = 1;
            }

            // Heart of the Leviathan: rolled % More Maximum Life per unused Passive Skill Point
            if (HasEquippedEmporium(player, Uniques.HeartLeviathan))
            {
                int levMorePct = Math.Max(1, GetEquippedEmporiumModValue(player, Uniques.HeartLeviathan, "LocalExileEmporium_HeartLeviathan", 2));
                int unused = GetUnusedPassivePoints(player);
                if (unused > 0)
                    AddStat(stats, Stat.MaximumLifePlusPct, unused * levMorePct);
            }
        });

        GameEvents.DerivedStats.Add(owner, (player, statsMap) =>
        {
            if (HasEquippedEmporium(player, Uniques.UndertakersAbacus))
            {
                player.EnergyShield.SetMaximum(0);
                if (player.PlayerLife > 1) player.PlayerLife = 1;
            }
        });

        // The Seventh Seal: Socketed Support Gems support Main Hand, Off-Hand, and Helmet at rolled % effect
        GameHooks.Supports.Add(owner, (player, host, existingSupports) =>
        {
            var inv = Game.ItemsOf(player);
            var body = inv.Items(PlayerInventories.BodyArmour).FirstOrDefault()?.Item;
            if (body is null || EmporiumNameOf(body) != Uniques.SeventhSeal) return existingSupports;

            var mh = inv.Items(PlayerInventories.Weapon1).FirstOrDefault()?.Item;
            var oh = inv.Items(PlayerInventories.Offhand1).FirstOrDefault()?.Item;
            var helm = inv.Items(PlayerInventories.Helmet).FirstOrDefault()?.Item;
            if (!ReferenceEquals(host, mh) && !ReferenceEquals(host, oh) && !ReferenceEquals(host, helm))
                return existingSupports;

            var catalog = Game.ItemsFor(player);
            var skills = Game.SkillsFor(player);
            var gemSupports = Game.Supports;
            if (gemSupports is null) return existingSupports;

            var bodyLocal = ItemModStats.Local(body, catalog.Mods);
            var bodyCandidates = new List<GemSupports.Candidate>();
            for (int i = 0; i < body.Sockets.Count; i++)
            {
                if (body.Sockets[i].Gem is not { } gem) continue;
                if (catalog.ByHash(gem.TypeHash) is not { } gemType) continue;
                if (catalog.Gem(gemType) is not { IsSupport: true } gemDef) continue;

                var bonus = SocketedGemBonuses.For(body, i, gem, catalog, skills, bodyLocal, player.Pools.Level);
                int colourQual = body.Sockets[i].Colour is SocketColour.Red or SocketColour.Green or SocketColour.Blue
                    && ((int)body.Sockets[i].Colour == gemDef.Colour || bodyLocal.GetValueOrDefault(Stat.LocalCanSocketGemsIgnoringColour) != 0)
                    ? 10 : 0;
                int gemLevel = Math.Max(1, catalog.GemLevel(gem) + bonus.Level);
                int gemQuality = gem.Quality + bonus.Quality + colourQual;
                var variant = gemDef.Variant(gem.GemVariant);
                foreach (int effRow in new[] { variant.Effect, variant.Effect2 })
                {
                    if (effRow >= 0 && gemSupports.Of(effRow) is { Support: true })
                        bodyCandidates.Add(new GemSupports.Candidate(effRow, gemLevel, gemQuality, 300 + i));
                }
            }
            if (bodyCandidates.Count == 0) return existingSupports;

            var combinedCandidates = new List<GemSupports.Candidate>(existingSupports.Count + bodyCandidates.Count);
            var existingEffectRows = new HashSet<int>();
            var hostGroups = new HashSet<int>();
            foreach (var s in existingSupports)
            {
                existingEffectRows.Add(s.Effect.Row);
                combinedCandidates.Add(s.Gem);
                if (s.Gem.Socket >= 0 && s.Gem.Socket < host.Sockets.Count)
                    hostGroups.Add(GemSupports.LinkGroup(host, s.Gem.Socket));
            }
            combinedCandidates.AddRange(bodyCandidates);

            int? weaponClass = mh is not null
                ? catalog.ByHash(mh.TypeHash)?.ClassRow
                : catalog.ById("Metadata/Items/Weapons/Unarmed")?.ClassRow;

            var extraByEffect = new Dictionary<int, GemSupports.Applied>();
            void ResolveForActive(int activeEffect, int activeLevel, bool sourceIsGem)
            {
                foreach (var a in gemSupports.Resolve(activeEffect, combinedCandidates, skills, weaponClass, activeLevel, sourceIsGem))
                {
                    if (a.Gem.Socket < 300) continue;
                    if (existingEffectRows.Contains(a.Effect.Row)) continue;
                    if (!extraByEffect.TryGetValue(a.Effect.Row, out var prev) || a.Gem.Level > prev.Gem.Level)
                        extraByEffect[a.Effect.Row] = a;
                }
            }

            for (int i = 0; i < host.Sockets.Count; i++)
            {
                if (hostGroups.Count > 0 && !hostGroups.Contains(GemSupports.LinkGroup(host, i))) continue;
                if (host.Sockets[i].Gem is not { } activeGem) continue;
                if (catalog.ByHash(activeGem.TypeHash) is not { } activeType) continue;
                if (catalog.Gem(activeType) is not { IsSupport: false } activeDef) continue;
                var variant = activeDef.Variant(activeGem.GemVariant);
                int activeLevel = Math.Max(1, catalog.GemLevel(activeGem));
                if (variant.Effect >= 0 && gemSupports.Of(variant.Effect) is { Support: false })
                    ResolveForActive(variant.Effect, activeLevel, sourceIsGem: true);
                if (variant.Effect2 >= 0 && gemSupports.Of(variant.Effect2) is { Support: false })
                    ResolveForActive(variant.Effect2, activeLevel, sourceIsGem: true);
            }

            if (extraByEffect.Count == 0)
            {
                // Fallback for item-granted skills on Weapon/Offhand/Helmet without socketed active gems
                foreach (var im in host.Mods)
                {
                    if (catalog.Mods.ByHash(im.Hash) is not { GrantedEffectLevels: { } granted } modDef) continue;
                    foreach (int geRow in granted)
                    {
                        var geTable = ClientTables.TableOrEmpty("GrantedEffectsPerLevel");
                        if (geRow < 0 || geRow >= geTable.Count) continue;
                        int effRow = geTable[geRow].Int("GrantedEffect");
                        int lvl = geTable[geRow].Int("Level");
                        if (gemSupports.Of(effRow) is { Support: false })
                            ResolveForActive(effRow, Math.Max(1, lvl), sourceIsGem: false);
                    }
                }
            }

            if (extraByEffect.Count == 0) return existingSupports;

            double scale = Math.Max(0.10, GetEmporiumModValue(body, catalog, "LocalExileEmporium_SeventhSealSupport", 70) / 100.0);
            var supports = new List<GemSupports.Applied>(existingSupports.Count + extraByEffect.Count);
            supports.AddRange(existingSupports);
            foreach (var a in extraByEffect.Values.OrderBy(x => x.Gem.Socket))
            {
                var scaledStats = new List<(uint, int)>(a.Stats.Count);
                foreach (var (k, v) in a.Stats)
                    scaledStats.Add((k, Math.Abs(v) == 1 ? v : (int)Math.Round(v * scale)));
                supports.Add(new GemSupports.Applied(a.Gem, a.Effect, a.PerLevel, a.CostMultiplier, scaledStats));
            }
            return supports;
        });

        // Crown of the First Sovereign: boost socketed gem stats by +1 per influence type
        GameHooks.SkillStats.Add(owner, (player, _, _, level, _, _, _, skillStats) =>
        {
            if (!HasEquippedEmporium(player, Uniques.CrownFirstSovereign)) return;
            int bonus = CountDistinctInfluenceAndSpecialTypes(player);
            if (bonus > 0)
                AddStat(skillStats, Stat.LocalGemLevelPlus, bonus);
        });

        // The Seventh Seal: Cannot use Active Skill Gems socketed in this item
        GameEvents.SkillCastAt.Add(owner, (player, effectId, skillId, at, commit) =>
        {
            var inv = Game.ItemsOf(player);
            var body = inv.Items(PlayerInventories.BodyArmour).FirstOrDefault()?.Item;
            if (body is null || EmporiumNameOf(body) != Uniques.SeventhSeal) return null;

            var skills = Game.SkillsFor(player);
            var catalog = Game.ItemsFor(player);
            foreach (var socket in body.Sockets)
            {
                if (socket.Gem is not { } gem) continue;
                var bt = catalog.ByHash(gem.TypeHash);
                if (bt is null || catalog.Gem(bt) is not { IsSupport: false } gemDef) continue;
                var variant = gemDef.Variant(gem.GemVariant);
                foreach (int effRow in new[] { variant.Effect, variant.Effect2 })
                {
                    if (effRow >= 0 && effectId is not null
                        && string.Equals(skills.EffectId(effRow), effectId, StringComparison.OrdinalIgnoreCase))
                    {
                        Tell(player, "The Seventh Seal: Cannot use Active Skill Gems socketed in this item.");
                        return false;
                    }
                }
            }
            return null;
        });

        // Heart of the Conduit: Track charge gains + lose all Charges after 4 seconds without gaining one
        GameEvents.Combat.Add(owner, (player, evt) =>
        {
            if (!HasEquippedEmporium(player, Uniques.HeartConduit)) return;
            if (evt is ChargeEvent.Grant g && g.Why != "Heart of the Conduit")
            {
                string key = Program.CharacterName(player);
                if (string.IsNullOrEmpty(key)) return;
                var session = Game.ChargesOf(player);
                ConduitChargeState[key] = (DateTime.UtcNow, session.Effective(ChargeType.Frenzy), session.Effective(ChargeType.Power), session.Effective(ChargeType.Endurance));
                if (g.Type != ChargeType.Frenzy) session.Enqueue(new ChargeEvent.Grant(ChargeType.Frenzy, 1, "Heart of the Conduit"));
                if (g.Type != ChargeType.Power) session.Enqueue(new ChargeEvent.Grant(ChargeType.Power, 1, "Heart of the Conduit"));
                if (g.Type != ChargeType.Endurance) session.Enqueue(new ChargeEvent.Grant(ChargeType.Endurance, 1, "Heart of the Conduit"));
            }
        });

        GameEvents.AreaTick.Add(owner, GameEvents.Always(async (player, _) =>
        {
            if (!HasEquippedEmporium(player, Uniques.HeartConduit)) return;
            string key = Program.CharacterName(player);
            if (string.IsNullOrEmpty(key)) return;
            var session = Game.ChargesOf(player);
            int curF = session.Effective(ChargeType.Frenzy);
            int curP = session.Effective(ChargeType.Power);
            int curE = session.Effective(ChargeType.Endurance);
            var nowUtc = DateTime.UtcNow;

            if (ConduitChargeState.TryGetValue(key, out var prev))
            {
                if (curF > prev.F || curP > prev.P || curE > prev.E)
                {
                    ConduitChargeState[key] = (nowUtc, curF, curP, curE);
                }
                else if ((nowUtc - prev.LastChargeUtc).TotalSeconds >= 4.0 && (curF > 0 || curP > 0 || curE > 0))
                {
                    session.State.Clear();
                    ConduitChargeState[key] = (nowUtc, 0, 0, 0);
                }
            }
            else
            {
                ConduitChargeState[key] = (nowUtc, curF, curP, curE);
            }
            await Task.CompletedTask;
        }));

        // Refresh character stats immediately upon entering any map or Endless Strand area with The Atlas Unbound
        GameEvents.PlayerEntered.Add(owner, async player =>
        {
            if (!HasEquippedEmporium(player, Uniques.AtlasUnbound)) return;
            if (ActiveMapModsOf(player) is null) return;

            player.PlayerSkillsCache = null;
            player.Pools = Game.PoolsFor(player, player.Pools.Level);
            player.ApplyMovementSpeed();
            Game.MarkPlayerStats(player, PlayerStatStep.Sources);

            var dryRun = new Dictionary<uint, int>();
            var (explicitCount, appliedCount) = ApplyAtlasUnbound(player, dryRun);
            if (explicitCount > 0 || appliedCount > 0)
            {
                Tell(player, $"The Atlas Unbound: +{explicitCount}% Max Elemental Res and 30% of {appliedCount} map modifier(s) active.");
            }
            await Task.CompletedTask;
        });
    }

    static readonly HashSet<uint> AtlasUnboundExcludedMonsterEffects =
    [
        MonsterModCatalog.MapHiddenLifeStat,
        MonsterModCatalog.MapHiddenDamageStat,
        Stat.MapMonsterDamageTakenPlusPctFinalFromAtlasKeystone,
        Stat.MonsterLifePlusPctFinalFromVitalAtlas,
        Stat.MonsterLifePlusPctFinalFromDeadlyAtlas,
        Stat.MonsterDamagePlusPctFinalFromVitalAtlas,
        Stat.MonsterDamagePlusPctFinalFromDeadlyAtlas,
        Stat.MapMonstersStealCharges,
        Stat.MapMonstersCannotBeLeechedFrom,
        Stat.MapMonstersGainXFrenzyChargesEvery20Seconds,
        Stat.MapMonstersGainXEnduranceChargesEvery20Seconds,
        Stat.MapMonstersGainXPowerChargesEvery20Seconds,
        Stat.MapMonsterMaximumEnduranceCharges,
        Stat.MapMonsterMaximumFrenzyCharges,
        Stat.MapMonsterMaximumPowerCharges,
        Stat.MapMonstersChanceToImpalePct,
        Stat.MapImpalesOnPlayersDetonateWhenPlayersHaveXImpaleDebuffs,
        Stat.BaseCannotBeStunned,
        Stat.Hexproof,
        Stat.AlwaysIgnite,
        Stat.AllDamageCanPoison,
        Stat.AllDamageCanIgnite,
        Stat.AllDamageCanFreeze,
        Stat.AllDamageCanShock,
        Stat.UnaffectedByCurses,
        Stat.ReflectCurses,
        Stat.MovementSpeedCannotBeReducedBelowBase,
        Stat.ActionSpeedCannotBeReducedBelowBase,
        Stat.BaseCannotBeShocked,
        Stat.AlwaysPierce,
        Stat.CannotBeTaunted,
    ];

    static readonly (uint MapStat, uint PlayerStat)[] AtlasUnboundExtraMappings =
    [
        (Stat.MapMonstersAdditionalFireResistance, Stat.BaseFireDamageResistancePct),
        (Stat.MapMonstersAdditionalColdResistance, Stat.BaseColdDamageResistancePct),
        (Stat.MapMonstersAdditionalLightningResistance, Stat.BaseLightningDamageResistancePct),
        (Stat.MapMonstersAdditionalMaximumAllElementalResistancesPct, Stat.AdditionalMaximumAllElementalResistancesPct),
        (Stat.MapBossDamagePlusPct, Stat.DamagePlusPct),
        (Stat.MapBossMaximumLifePlusPct, Stat.MaximumLifePlusPct),
        (Stat.MapBossAttackAndCastSpeedPlusPct, Stat.AttackSpeedPlusPct),
        (Stat.MapBossAttackAndCastSpeedPlusPct, Stat.BaseCastSpeedPlusPct),
        (Stat.MapBossAreaOfEffectPlusPct, Stat.BaseSkillAreaOfEffectPlusPct),
        (Stat.MapAdditionalPlayerMaximumResistancesPct, Stat.AdditionalMaximumAllElementalResistancesPct),
        (Stat.MapPlayerMovementVelocityPlusPct, Stat.BaseMovementVelocityPlusPct),
        (Stat.MapPlayersAndMonstersMovementSpeedPlusPct, Stat.BaseMovementVelocityPlusPct),
        (Stat.MapPlayerCooldownSpeedPlusPctFinal, Stat.BaseCooldownSpeedPlusPct),
        (Stat.MapPlayerAccuracyRatingPlusPctFinal, Stat.AccuracyRatingPlusPct),
        (Stat.MapItemDropQuantityPlusPct, Stat.BaseItemFoundQuantityPlusPct),
        (Stat.MapItemDropRarityPlusPct, Stat.BaseItemFoundRarityPlusPct),
    ];

    static (int ExplicitCount, int AppliedCount) ApplyAtlasUnbound(Player player, Dictionary<uint, int> stats)
    {
        if (ActiveMapModsOf(player) is not { } mapMods) return (0, 0);

        double mapModScale = Math.Max(0.05, GetEquippedEmporiumModValue(player, Uniques.AtlasUnbound, "LocalExileEmporium_AtlasUnboundMods", 30) / 100.0);
        int resPerMod = Math.Max(1, GetEquippedEmporiumModValue(player, Uniques.AtlasUnbound, "LocalExileEmporium_AtlasUnboundMaxRes", 1));

        int explicitCount = CountActiveMapExplicitMods(player, mapMods);
        if (explicitCount > 0)
            AddStat(stats, Stat.AdditionalMaximumAllElementalResistancesPct, explicitCount * resPerMod);

        int appliedCount = 0;
        var monsterEffects = Game.MapMonsterEffects(mapMods);
        foreach (var (statId, val) in monsterEffects)
        {
            if (val == 0 || AtlasUnboundExcludedMonsterEffects.Contains(statId)) continue;
            int scaled = (int)Math.Round(val * mapModScale, MidpointRounding.AwayFromZero);
            if (scaled == 0) continue;
            AddStat(stats, statId, scaled);
            appliedCount++;
        }

        foreach (var (mapStat, playerStat) in AtlasUnboundExtraMappings)
        {
            int val = mapMods.Get(mapStat);
            if (val == 0) continue;
            int scaled = (int)Math.Round(val * mapModScale, MidpointRounding.AwayFromZero);
            if (scaled == 0) continue;
            AddStat(stats, playerStat, scaled);
            appliedCount++;
        }

        return (explicitCount, appliedCount);
    }

    internal static int GetUnusedPassivePoints(Player player)
    {
        int totalEarned = Math.Max(0, player.Pools.Level - 1)
            + player.Character.ExtraPassivePoints
            + QuestStaticRewards.Default.PassivePoints(player.Character.QuestFlags);
        int spent = player.Character.Passives.Count + player.Character.ClusterPassives.Count;
        return Math.Max(0, totalEarned - spent);
    }

    internal static int CountDistinctInfluenceAndSpecialTypes(Player player)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, eq) in ActiveEquipment(player))
        {
            Item it = eq.Item;
            if (it.Influences != ItemInfluence.None)
            {
                foreach (ItemInfluence flag in Enum.GetValues<ItemInfluence>())
                {
                    if (flag != ItemInfluence.None && (it.Influences & flag) != 0)
                        seen.Add("inf_" + flag);
                }
            }
            if (it.Synthesised) seen.Add("synthesised");
            if (it.FracturedCount > 0) seen.Add("fractured");
        }
        return seen.Count;
    }

    static int CountMapExplicitMods(Player player) =>
        ActiveMapModsOf(player) is { } mapMods ? CountActiveMapExplicitMods(player, mapMods) : 0;

    static void AddStat(Dictionary<uint, int> dict, uint key, int delta)
    {
        if (delta == 0) return;
        dict[key] = (int)Math.Clamp((long)dict.GetValueOrDefault(key) + delta, int.MinValue, int.MaxValue);
    }

    internal static void ApplyAncestralChief(Player player, ushort nodeId)
    {
        string charName = Program.CharacterName(player);
        if (string.IsNullOrEmpty(charName)) return;
        var map = AncestralChiefNodes.GetOrAdd(charName, _ => new Dictionary<ushort, string>());
        map.Clear();
        map[nodeId] = Uniques.TattooAncestralChief;
        SaveAncestralChiefData();
        player.Character.TattooRevision++;
        player.Character.StatsChanged?.Invoke(StatInput.Passives);
    }

    static void LoadAncestralChiefData()
    {
        try
        {
            string path = Path.Combine(ModContext?.Folder ?? ".", "data", "ancestral-chief.json");
            if (!File.Exists(path)) return;
            var loaded = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<ushort, string>>>(File.ReadAllText(path));
            if (loaded is null) return;
            foreach (var (k, v) in loaded)
                AncestralChiefNodes[k] = v;
        }
        catch { }
    }

    internal static int ScaleHalfStat(int value) => ScaleMirrorStat(value, 0.5);

    internal static int ScaleMirrorStat(int value, double scale)
    {
        if (value == 0) return 0;
        int scaled = (int)Math.Round(value * scale, MidpointRounding.AwayFromZero);
        return scaled != 0 ? scaled : Math.Sign(value);
    }

    internal static (List<PassiveTree.Node> ClusterNotables, List<PassiveTree.Node> TreeNotables, List<PassiveTree.Node> AllNotables)
        ResolveMegalomaniaNotables(Item item, ItemCatalog catalog, PassiveTree tree)
    {
        var clusterNotables = new List<PassiveTree.Node>();
        foreach (uint statId in ClusterJewelStats.Notables(item))
        {
            if (ClusterNotableIdsByStat.TryGetValue(statId, out string? pid) && tree.FindById(pid) is { } node)
                clusterNotables.Add(node);
        }

        var treeNotables = new List<PassiveTree.Node>();
        var seenGraph = new HashSet<ushort>();
        foreach (ushort gid in ItemAnoints.Read(item, catalog.Mods))
        {
            if (seenGraph.Add(gid) && tree.Find(gid) is { } node)
                treeNotables.Add(node);
        }

        var allNotables = new List<PassiveTree.Node>(clusterNotables.Count + treeNotables.Count);
        allNotables.AddRange(clusterNotables);
        allNotables.AddRange(treeNotables);
        return (clusterNotables, treeNotables, allNotables);
    }

    internal static (int FullTreeGranted, int EchoCount, List<(PassiveTree.Node Node, bool IsHalf)> ActiveMirrorNodes)
        EvaluateMegalomaniaMirror(Item item, int slot, IReadOnlySet<ushort> clusterAlloc, ItemCatalog catalog, PassiveTree tree)
    {
        var (_, treeNotables, allNotables) = ResolveMegalomaniaNotables(item, catalog, tree);
        var active = new List<(PassiveTree.Node Node, bool IsHalf)>();
        if (allNotables.Count == 0)
            return (0, 0, active);

        int smallAlloc = 0;
        if (ClusterJewelLayout.For(slot, item) is { } layout)
        {
            foreach (var (offset, kind) in layout.ByOffset.OrderBy(kv => kv.Key))
            {
                if (kind == ClusterJewelLayout.Kind.Small && clusterAlloc.Contains((ushort)(layout.Base + offset)))
                    smallAlloc++;
            }
        }
        else
        {
            smallAlloc = Math.Min(6 + treeNotables.Count, clusterAlloc.Count);
        }

        int fullTree = Math.Min(treeNotables.Count, smallAlloc);
        for (int i = 0; i < fullTree; i++)
            active.Add((treeNotables[i], false));

        int echoCount = Math.Min(6, Math.Max(0, smallAlloc - fullTree));
        for (int i = 0; i < echoCount; i++)
            active.Add((allNotables[i % allNotables.Count], true));

        return (fullTree, echoCount, active);
    }

    internal static bool IsNotableScalableAt(PassiveTree.Node n, double scale) =>
        n.Stats.Any(s => Math.Abs((int)Math.Round(s.Value * scale, MidpointRounding.AwayFromZero)) >= 1);

    internal static List<(uint ItemId, int SocketSlot, List<(PassiveTree.Node Minor, PassiveTree.Node Notable)> Transforms)>
        EvaluateFracturedMonolith(
            Player player,
            IReadOnlyList<(byte Row, InventoryItem Entry)> activeJewels,
            HashSet<ushort> allocated,
            PassiveTree tree,
            HashSet<ushort>? claimedMinors = null,
            double scale = 0.40)
    {
        var results = new List<(uint ItemId, int SocketSlot, List<(PassiveTree.Node Minor, PassiveTree.Node Notable)> Transforms)>();

        var scalableNotables = allocated
            .Select(id => tree.Find(id))
            .Where(n => n is { IsNotable: true } && IsNotableScalableAt(n, scale))
            .Select(n => (Node: n!, Pos: tree.Position(n!.GraphId)))
            .Where(x => x.Pos.HasValue)
            .ToList();

        foreach (var (_, jEntry) in activeJewels)
        {
            if (EmporiumNameOf(jEntry.Item) != Uniques.ShardFracturedMonolith) continue;
            var transforms = new List<(PassiveTree.Node Minor, PassiveTree.Node Notable)>();
            if (tree.JewelNodeForSlot(jEntry.X) is ushort sockNode && scalableNotables.Count > 0)
            {
                foreach (ushort inRad in tree.NodesInRadius(sockNode, RadiusJewelCatalogue.LargeRadius))
                {
                    if (!allocated.Contains(inRad)) continue;
                    if (claimedMinors is not null && claimedMinors.Contains(inRad)) continue;
                    if (tree.Find(inRad) is not { IsNotable: false, IsKeystone: false, IsJewelSocket: false,
                        IsAscendancy: false, IsStart: false, IsMastery: false, IsProxy: false, IsExpansion: false } minor) continue;
                    if (tree.Position(inRad) is not { } mPos) continue;

                    var nearest = scalableNotables.OrderBy(n =>
                    {
                        double dx = n.Pos!.Value.X - mPos.X;
                        double dy = n.Pos!.Value.Y - mPos.Y;
                        return dx * dx + dy * dy;
                    }).First().Node;

                    claimedMinors?.Add(inRad);
                    transforms.Add((minor, nearest));
                }
            }
            results.Add((jEntry.Id, jEntry.X, transforms));
            break; // Limited to 1
        }

        return results;
    }

    internal static List<(uint ItemId, int SocketSlot, List<(PassiveTree.Node Minor, PassiveTree.Node Notable)> Transforms)>
        EvaluateShatteredMonolith(
            Player player,
            IReadOnlyList<(byte Row, InventoryItem Entry)> activeJewels,
            HashSet<ushort> allocated,
            PassiveTree tree,
            HashSet<ushort>? claimedMinors = null,
            double scale = 0.25)
    {
        var results = new List<(uint ItemId, int SocketSlot, List<(PassiveTree.Node Minor, PassiveTree.Node Notable)> Transforms)>();

        var scalableNotables = allocated
            .Select(id => tree.Find(id))
            .Where(n => n is { IsNotable: true } && IsNotableScalableAt(n, scale))
            .Select(n => (Node: n!, Pos: tree.Position(n!.GraphId)))
            .Where(x => x.Pos.HasValue)
            .ToList();

        foreach (var (_, jEntry) in activeJewels)
        {
            if (EmporiumNameOf(jEntry.Item) != Uniques.ShardShatteredMonolith) continue;
            var transforms = new List<(PassiveTree.Node Minor, PassiveTree.Node Notable)>();
            if (tree.JewelNodeForSlot(jEntry.X) is ushort sockNode
                && tree.Position(sockNode) is { } sockPos
                && scalableNotables.Count > 0)
            {
                var socketNearest = scalableNotables.OrderBy(n =>
                {
                    double dx = n.Pos!.Value.X - sockPos.X;
                    double dy = n.Pos!.Value.Y - sockPos.Y;
                    return dx * dx + dy * dy;
                }).First().Node;

                foreach (ushort inRad in tree.NodesInRadius(sockNode, RadiusJewelCatalogue.LargeRadius))
                {
                    if (!allocated.Contains(inRad)) continue;
                    if (claimedMinors is not null && claimedMinors.Contains(inRad)) continue;
                    if (tree.Find(inRad) is not { IsNotable: false, IsKeystone: false, IsJewelSocket: false,
                        IsAscendancy: false, IsStart: false, IsMastery: false, IsProxy: false, IsExpansion: false } minor) continue;

                    claimedMinors?.Add(inRad);
                    transforms.Add((minor, socketNearest));
                }
            }
            results.Add((jEntry.Id, jEntry.X, transforms));
            break; // Limited to 1
        }

        return results;
    }

    static void SaveAncestralChiefData()
    {
        try
        {
            string dir = Path.Combine(ModContext?.Folder ?? ".", "data");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "ancestral-chief.json");
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(AncestralChiefNodes));
        }
        catch { }
    }

    static (bool Main, bool Off) SundererEquippedHands(Player player)
    {
        var inv = Game.ItemsOf(player);
        var mh = inv.Items(PlayerInventories.Weapon1).FirstOrDefault()?.Item;
        var oh = inv.Items(PlayerInventories.Offhand1).FirstOrDefault()?.Item;
        return (EmporiumNameOf(mh) == Uniques.SundererAtlas, EmporiumNameOf(oh) == Uniques.SundererAtlas);
    }

    static void EnsureTwoHandMeleeWeaponClassesEnabled()
    {
        try
        {
            if (!ClientTables.Has("ItemClasses")) return;
            var field = typeof(WeaponIdentity).GetField("OneHandMeleeRows", BindingFlags.NonPublic | BindingFlags.Static);
            if (field?.GetValue(null) is not HashSet<int> rows) return;
            var table = ClientTables.Table("ItemClasses");
            for (int i = 0; i < table.Count; i++)
            {
                if (table[i].Text("Id") is "Staff" or "Two Hand Sword" or "Two Hand Axe" or "Two Hand Mace" or "Warstaff")
                    rows.Add(i);
            }
        }
        catch
        {
        }
    }

    static async Task EnsureSundererImplicitAsync(Player player)
    {
        try
        {
            var inv = Game.ItemsOf(player);
            var catalog = Game.ItemsFor(player);
            if (catalog.Mods.ById("WeaponCountsAsAllOneHandedWeapons__1") is not { } vMod) return;
            bool changedAny = false;
            foreach (byte row in AllOwnedRows)
            {
                foreach (var entry in inv.Items(row).ToArray())
                {
                    if (EmporiumNameOf(entry.Item) != Uniques.SundererAtlas) continue;
                    if (entry.Item.Mods.Any(m => m.Hash == vMod.Hash)) continue;

                    var updatedMods = new List<ItemMod>(entry.Item.Mods.Count + 1);
                    updatedMods.Add(new ItemMod(ModSection.Implicit, vMod.Hash, [.. vMod.MaxValues()]));
                    updatedMods.AddRange(entry.Item.Mods);
                    var updatedItem = entry.Item with { Mods = updatedMods };

                    inv.Remove(row, entry.Id);
                    var placed = inv.Add(row, entry.X, entry.Y, updatedItem);
                    await Program.Send(
                        player,
                        InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), [entry.Id], [placed]),
                        "sunderer: migrate all-melee implicit");
                    changedAny = true;
                }
            }
            if (changedAny)
                player.Character.StatsChanged?.Invoke(StatInput.Items);
        }
        catch
        {
        }
    }

    static async Task EnsureOuroborosModFixAsync(Player player)
    {
        try
        {
            var inv = Game.ItemsOf(player);
            var catalog = Game.ItemsFor(player);
            if (catalog.Mods.ById("TrapDamageUberMaven_") is not { } oldMod) return;
            if (catalog.Mods.ById("TrapDamageUniqueBelt6") is not { } newMod) return;

            bool changedAny = false;
            foreach (byte row in AllOwnedRows)
            {
                foreach (var entry in inv.Items(row).ToArray())
                {
                    if (EmporiumNameOf(entry.Item) != Uniques.OuroborosCoil) continue;
                    if (!entry.Item.Mods.Any(m => m.Hash == oldMod.Hash)) continue;

                    bool alreadyHasNew = entry.Item.Mods.Any(m => m.Hash == newMod.Hash);
                    var updatedMods = new List<ItemMod>(entry.Item.Mods.Count);
                    foreach (var m in entry.Item.Mods)
                    {
                        if (m.Hash == oldMod.Hash)
                        {
                            if (!alreadyHasNew)
                            {
                                int roll = Math.Clamp(m.Values.Count > 0 ? m.Values[0] : 35, 30, 40);
                                updatedMods.Add(new ItemMod(m.Section, newMod.Hash, [roll]));
                                alreadyHasNew = true;
                            }
                            continue;
                        }
                        updatedMods.Add(m);
                    }

                    var updatedItem = entry.Item with { Mods = updatedMods };
                    inv.Remove(row, entry.Id);
                    var placed = inv.Add(row, entry.X, entry.Y, updatedItem);
                    await Program.Send(
                        player,
                        InstanceItems.InventoryChange(PlayerInventories.InventoryId(row), inv.NextRevision(row), [entry.Id], [placed]),
                        "ouroboros: replace socketed trap mod");
                    changedAny = true;
                }
            }
            if (changedAny)
                player.Character.StatsChanged?.Invoke(StatInput.Items);
        }
        catch
        {
        }
    }
}
